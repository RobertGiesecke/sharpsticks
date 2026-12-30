using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>From the routes of a profile to the messages an editor gets, on both ends of the pipes between.</summary>
public sealed class ProfileTelemetryTests
{
	private const string Layers = """{ "id": "landing", "name": "Landing" }""";

	private const string HoldLanding =
		"""{ "kind": "hold", "id": "hold", "layer": "landing", "source": { "kind": "button", "device": "stick", "button": 7 } }""";

	private static readonly System.TimeSpan _Patience = Patience.Limit;

	/// <summary>A profile on fake devices.</summary>
	private sealed class Rig : IDisposable
	{
		private readonly FakeDeviceManager _Fakes = new();

		/// <param name="json">The profile.</param>
		/// <param name="time">The fakes' clock, unless a test runs the real loop.</param>
		/// <param name="outputButtons">How many buttons the output has.</param>
		public Rig(string json, ITimeSource? time = null, int outputButtons = 16)
		{
			Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
			var output = _Fakes.AddOutputDevice();
			foreach (var axis in (ReadOnlySpan<Axis>)[Axis.X, Axis.Y, Axis.Z, Axis.Rx, Axis.Ry, Axis.Rz])
			{
				output.AddAxis(axis);
			}

			output.AddButtons(outputButtons).Build();
			var profile = Load(json);
			var compiled = ProfileCompiler.Compile(profile, DeviceMatching.AssignIds(profile.Devices, DeviceMatching.Windows));
			Runtime = Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
			{
				Name = compiled.Name,
				ConnectedDevices = _Fakes.InputDevices,
				OutputDeviceFactory = _Fakes.OutputDeviceFactory,
				InputSynthesizer = new FakeInputSynthesizer(),
				TimeSource = time ?? _Fakes.TimeSource,
				MainLayer = compiled.MainLayer,
				Layers = compiled.Layers,
				Routes = compiled.Routes,
			});
			Compiled = compiled;
			Profile = new(Runtime, null, compiled.Origins, ImmutableDictionary<int, string>.Empty.Add(0, "stick"))
			{
				OutputIds = profile.Document.Outputs!.ToImmutableDictionary(static output => output.Value.DeviceId, static output => output.Key),
			};
		}

		public CompiledProfile Compiled { get; }
		public FakeJoystickDevice Stick { get; }
		public IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> Runtime { get; }
		public ProfileRuntime<FakeJoystickDevice, FakeOutputDevice> Profile { get; }

		public void Step()
		{
			_Fakes.TimeSource.Advance(DefaultFrameTime);
			Runtime.ProcessFrame();
		}

		public void Dispose()
		{
			Profile.Dispose();
			_Fakes.Dispose();
		}
	}

	private sealed class Messages
	{
		private readonly BlockingCollection<string> _Lines = [];

		public void Add(string line) => _Lines.Add(line);

		public JsonElement Next()
		{
			Assert.True(_Lines.TryTake(out var line, _Patience), "No message came.");
			using var document = JsonDocument.Parse(line);
			return document.RootElement.Clone();
		}

		public JsonElement Next(string type)
		{
			while (true)
			{
				if (Next() is var message && message.GetProperty("type").GetString() == type)
				{
					return message;
				}
			}
		}

		public void AssertNone() => Assert.False(_Lines.TryTake(out var line, 100), line);
		public int Count => _Lines.Count;
	}

	private static string[] Ids(JsonElement telemetry) =>
		[..telemetry.GetProperty("routes").EnumerateArray().Select(static route => route.GetProperty("route").GetString()!)];

	private static TelemetryWatch Watch(params string[] routes) => new() { Routes = [..routes], MaxHz = 60, Revision = 3 };

	[Fact]
	public void Telemetry_HasTheFieldsOfTheDesign()
	{
		using var rig = new Rig(Json(AxisRoute(extra: """, "scale": 0.5 """)));
		var messages = new Messages();
		using var reporter = rig.Profile.ReportAsText(messages.Add);
		rig.Stick.SetAxisValue(Axis.X, 0.5);

		reporter.Watch(Watch("roll"));
		var message = StepUntilNext(rig, messages);

		Assert.Equal(["type", "revision", "t", "layer", "routes"], message.EnumerateObject().Select(static field => field.Name));
		Assert.Equal("telemetry", message.GetProperty("type").GetString());
		Assert.Equal(3, message.GetProperty("revision").GetInt32());
		Assert.Equal("main", message.GetProperty("layer").GetString());
		Assert.Equal(
			"""{"route":"roll","active":true,"available":true,"raw":16384,"rawMin":-32767,"rawMax":32767,"normalized":0.5,"scaled":0.25,"modified":0.25,"output":0.25,"blend":null}""",
			Assert.Single(message.GetProperty("routes").EnumerateArray()).GetRawText());
	}

	/// <summary>Each message costs the app the same, however short it is.</summary>
	[Fact]
	public void AnAxisThatMoves_IsOneMessage()
	{
		using var rig = new Rig(Json(AxisRoute()));
		var messages = new BlockingCollection<byte[]>();
		using var reporter = rig.Profile.ReportTo(message => messages.Add(message.ToArray()));
		reporter.Watch(Watch("roll") with { Controls = true });
		var layout = LiveLayout.Parse(0, Next()[LiveMessage.HeaderSize..])!;

		foreach (var position in (ReadOnlySpan<double>)[0.5, 0.75, -0.25])
		{
			rig.Stick.SetAxisValue(Axis.X, position);
			Assert.True(LiveRoutesReader.TryRead(layout, Next(), out var routes));
			Assert.True(routes.MoveNext());
			Assert.True(LiveControlsReader.TryRead(layout, routes.Rest, out var controls));
			Assert.True(controls.MoveNext());
			Assert.Equal(routes.Sample.Raw, (int)controls.Sample.Value);
		}

		byte[] Next()
		{
			var since = Stopwatch.StartNew();
			while (since.Elapsed < _Patience)
			{
				rig.Step();
				if (messages.TryTake(out var message, 5))
				{
					return message;
				}
			}

			throw new TimeoutException();
		}
	}

	/// <summary>What the lists of the editor show for a device that is pulled out: bars at rest, dots off, and no position that was read.</summary>
	[Fact]
	public void ALostDevice_IsReportedAsLetGo()
	{
		using var rig = new Rig(Json(string.Join(",", AxisRoute(extra: """, "scale": 0.5 """), ButtonRoute)));
		var messages = new Messages();
		using var reporter = rig.Profile.ReportAsText(messages.Add);
		rig.Stick.SetAxisValue(Axis.X, 0.5);
		rig.Stick.PressButton(1);
		reporter.Watch(Watch("roll", "fire"));
		var before = StepUntilNext(rig, messages).GetProperty("routes").EnumerateArray().ToDictionary(static route => route.GetProperty("route").GetString()!);
		Assert.Equal(0.5, before["roll"].GetProperty("normalized").GetDouble());
		Assert.Equal(1.0, before["fire"].GetProperty("output").GetDouble());

		rig.Runtime.SetDevice(rig.Stick.DeviceId, null);
		var after = StepUntilNext(rig, messages).GetProperty("routes").EnumerateArray().ToDictionary(static route => route.GetProperty("route").GetString()!.ToString(), static route => route.GetRawText());

		Assert.Equal(
			"""{"route":"roll","active":true,"available":true,"raw":null,"rawMin":null,"rawMax":null,"normalized":0,"scaled":0,"modified":0,"output":0,"blend":null}""",
			after["roll"]);
		Assert.Equal(
			"""{"route":"fire","active":true,"available":true,"raw":null,"rawMin":null,"rawMax":null,"normalized":0,"scaled":null,"modified":null,"output":0,"blend":null}""",
			after["fire"]);
	}

	/// <summary>The reporter's thread takes the request at some moment, so frames go on until it answers.</summary>
	private static JsonElement StepUntilNext(Rig rig, Messages messages)
	{
		var end = System.Diagnostics.Stopwatch.StartNew();
		while (messages.Count == 0 && end.Elapsed < _Patience)
		{
			rig.Step();
			Thread.Sleep(1);
		}

		return messages.Next();
	}

	[Fact]
	public void AMacro_SaysWhichButtonsItHoldsDown()
	{
		const string Macro =
			"""
			{ "kind": "macro", "id": "mac", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 2 },
			  "onPress": [ { "kind": "press", "output": "vjoy", "button": 5 }, { "kind": "press", "output": "vjoy", "button": 9 } ],
			  "onRelease": [ { "kind": "release", "output": "vjoy", "button": 9 } ] }
			""";
		using var rig = new Rig(Json(string.Join(",", ButtonRoute, Macro)));
		var messages = new Messages();
		using var reporter = rig.Profile.ReportAsText(messages.Add);

		reporter.Watch(Watch("mac"));
		var rest = StepUntilNext(rig, messages).GetProperty("routes")[0];
		Assert.Equal((JsonValueKind.Null, "[]"), (rest.GetProperty("output").ValueKind, rest.GetProperty("held").GetRawText()));

		rig.Stick.PressButton(2);
		var pressed = Held(rig, messages, 2);
		Assert.Equal("""[{"output":"vjoy","button":5},{"output":"vjoy","button":9}]""", pressed.GetProperty("held").GetRawText());

		// One stays down after the macro's button is up again.
		rig.Stick.ReleaseButton(2);
		var released = Held(rig, messages, 1);
		Assert.Equal(0, released.GetProperty("normalized").GetInt32());
		Assert.Equal("""[{"output":"vjoy","button":5}]""", released.GetProperty("held").GetRawText());

		// Only a macro has the list.
		reporter.Watch(Watch("fire"));
		Assert.False(StepUntilNext(rig, messages).GetProperty("routes")[0].TryGetProperty("held", out _));

		static JsonElement Held(Rig rig, Messages messages, int count)
		{
			while (true)
			{
				if (StepUntilNext(rig, messages).GetProperty("routes")[0] is var route && route.GetProperty("held").GetArrayLength() == count)
				{
					return route;
				}
			}
		}
	}

	[Fact]
	public void AMacro_SaysWhichKeysAndMouseButtonsItHoldsDown()
	{
		using var rig = new Rig(Json(string.Join(",", Macro("one", 2, """{ "kind": "pressKey", "key": "W" }, { "kind": "pressMouseButton", "button": "right" }, { "kind": "press", "output": "vjoy", "button": 5 }""",
			"""{ "kind": "releaseMouseButton", "button": "right" }"""), Macro("other", 3, """{ "kind": "pressKey", "key": "VolumeUp" }""", """{ "kind": "releaseKey", "key": "W" }"""))));
		var messages = new Messages();
		using var reporter = rig.Profile.ReportAsText(messages.Add);

		// Also what went down before anybody watched.
		rig.Stick.PressButton(2);
		rig.Step();
		reporter.Watch(Watch("one", "other"));
		var held = new Dictionary<string, string>();
		UntilHeld("""[{"output":"vjoy","button":5},{"key":"W"},{"mouseButton":"right"}]""", "[]");

		rig.Stick.PressButton(3);
		UntilHeld("""[{"output":"vjoy","button":5},{"key":"W"},{"mouseButton":"right"}]""", """[{"key":"VolumeUp"}]""");

		rig.Stick.ReleaseButton(2);
		UntilHeld("""[{"output":"vjoy","button":5},{"key":"W"}]""", """[{"key":"VolumeUp"}]""");

		// The other one lets go of a key of the first.
		rig.Stick.ReleaseButton(3);
		UntilHeld("""[{"output":"vjoy","button":5}]""", """[{"key":"VolumeUp"}]""");

		rig.Runtime.Pause();
		rig.Runtime.Resume();
		UntilHeld("[]", "[]");

		void UntilHeld(string one, string other)
		{
			while (held.GetValueOrDefault("one") != one || held.GetValueOrDefault("other") != other)
			{
				foreach (var route in StepUntilNext(rig, messages).GetProperty("routes").EnumerateArray())
				{
					held[route.GetProperty("route").GetString()!] = route.GetProperty("held").GetRawText();
				}
			}
		}

		static string Macro(string id, int button, string onPress, string onRelease) =>
			$$"""{ "kind": "macro", "id": "{{id}}", "layer": "main", "source": { "kind": "button", "device": "stick", "button": {{button}} }, "onPress": [ {{onPress}} ], "onRelease": [ {{onRelease}} ] }""";
	}

	[Fact]
	public void AMacro_SaysThatItHoldsAButton_AfterThe64th()
	{
		var others = Enumerable.Range(1, 69).Select(static number =>
			$$"""{ "kind": "button", "id": "b{{number}}", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 1 }, "target": { "kind": "outputButton", "output": "vjoy", "button": {{number}} } }""");
		const string Macro =
			"""
			{ "kind": "macro", "id": "mac", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 2 },
			  "onPress": [ { "kind": "press", "output": "vjoy", "button": 70 } ] }
			""";
		using var rig = new Rig(Json(string.Join(",", [..others, Macro])).Replace("\"buttonCount\": 16", "\"buttonCount\": 70", StringComparison.Ordinal), outputButtons: 70);
		Assert.Equal(70, ((ITraceableRuntime)rig.Runtime).OutputButtons.Length);
		var messages = new Messages();
		using var reporter = rig.Profile.ReportAsText(messages.Add);
		rig.Stick.PressButton(2);
		rig.Step();

		reporter.Watch(Watch("mac"));

		Assert.Equal("""[{"output":"vjoy","button":70}]""", StepUntilNext(rig, messages).GetProperty("routes")[0].GetProperty("held").GetRawText());
	}

	[Fact]
	public void OnlyChangedRoutes_AreSentAgain()
	{
		using var rig = new Rig(Json(string.Join(",", AxisRoute(), AxisRoute("pitch", source: "y", target: "y"), ButtonRoute)));
		var messages = new Messages();
		using var reporter = rig.Profile.ReportAsText(messages.Add);

		reporter.Watch(Watch("roll", "pitch", "fire", "not applied yet"));
		Assert.Equal(["roll", "pitch", "fire"], Ids(StepUntilNext(rig, messages)));
		for (var frame = 0; frame < 20; frame++)
		{
			rig.Step();
		}

		messages.AssertNone();

		rig.Stick.SetAxisValue(Axis.Y, 0.25);
		Assert.Equal(["pitch"], Ids(StepUntilNext(rig, messages)));

		rig.Stick.PressButton(1);
		var button = StepUntilNext(rig, messages).GetProperty("routes")[0];
		Assert.Equal("fire", button.GetProperty("route").GetString());
		Assert.Equal(1, button.GetProperty("output").GetInt32());

		// A page that connects later needs the routes at rest, too.
		reporter.Watch(Watch("roll", "pitch"));
		Assert.Equal(["roll", "pitch"], Ids(StepUntilNext(rig, messages)));
	}

	[Fact]
	public void ModeChange_IsReportedWithProfileIds()
	{
		using var rig = new Rig(Json(string.Join(",", AxisRoute(), AxisRoute("slow", "landing", "y")), Layers, HoldLanding));
		var messages = new Messages();
		using var reporter = rig.Profile.ReportAsText(messages.Add);
		reporter.Watch(Watch("roll", "slow"));
		StepUntilNext(rig, messages);

		rig.Stick.PressButton(7);
		var change = StepUntilNext(rig, messages);
		Assert.Equal("""{"type":"layer.changed","layer":"landing","previous":"main","cause":"hold"}""", change.GetRawText());

		var telemetry = StepUntilNext(rig, messages);
		Assert.Equal("landing", telemetry.GetProperty("layer").GetString());
		Assert.Equal([false, true], telemetry.GetProperty("routes").EnumerateArray().Select(static route => route.GetProperty("active").GetBoolean()));
	}

	[Fact]
	public void MaxHz_LimitsTheMessages()
	{
		using var rig = new Rig(Json(AxisRoute()));
		var messages = new Messages();
		using var reporter = rig.Profile.ReportAsText(messages.Add);
		reporter.Watch(Watch("roll") with { MaxHz = 10 });
		StepUntilNext(rig, messages);

		var frames = 0;
		for (var virtualTime = Zero; virtualTime < 2.Seconds; virtualTime += DefaultFrameTime, frames++)
		{
			rig.Stick.SetAxisValue(Axis.X, frames % 100 / 100.0);
			rig.Step();
			if (frames % 5 == 0)
			{
				Thread.Sleep(1);
			}
		}

		// Only the most is certain: the time is the test's own, and on a busy PC the reporter may not get to run in it.
		Assert.InRange(messages.Count, 0, 21);
		while (messages.Count > 0)
		{
			messages.Next();
		}

		rig.Stick.SetAxisValue(Axis.X, -0.5);
		StepUntilNext(rig, messages);
	}

	[Fact]
	public void EveryKindOfRoute_IsFoundByItsId()
	{
		const string Stick = "\"kind\": \"axis\", \"device\": \"stick\"";
		var routes = string.Join(",",
			AxisRoute(),
			$$"""{ "kind": "mergedAxis", "id": "merged", "layer": "main", "target": { "output": "vjoy", "axis": "y" }, "first": { "source": { {{Stick}}, "axis": "x" } }, "second": { "source": { {{Stick}}, "axis": "y" } } }""",
			$$"""{ "kind": "fineAxis", "id": "fine", "layer": "main", "source": { {{Stick}}, "axis": "y" }, "coarse": { "output": "vjoy", "axis": "z" }, "fine": { "output": "vjoy", "axis": "rx" }, "fineScale": 0.2, "switchAxes": [ { "kind": "axisValue", "source": { {{Stick}}, "axis": "z" } } ] }""",
			$$"""{ "kind": "absoluteRelative", "id": "relative", "layer": "main", "source": { {{Stick}}, "axis": "z" }, "increase": { "output": "vjoy", "axis": "ry" }, "decrease": { "output": "vjoy", "axis": "rz" } }""",
			$$"""{ "kind": "axisToMouse", "id": "mouse", "layer": "main", "source": { {{Stick}}, "axis": "x" }, "direction": "x" }""",
			$$"""{ "kind": "axisToMouse", "id": "mouseTwin", "layer": "main", "source": { {{Stick}}, "axis": "x" }, "direction": "x", "sensitivity": 5 }""",
			$$"""{ "kind": "axisToScroll", "id": "scroll", "layer": "main", "source": { {{Stick}}, "axis": "x" }, "axis": "vertical" }""",
			ButtonRoute,
			ButtonRoute.Replace("\"fire\"", "\"fireTwin\""),
			$$"""
			{ "kind": "zones", "id": "zones", "layer": "main", "source": { {{Stick}}, "axis": "y" }, "zones": [
			  { "id": "low", "min": -1, "max": -0.5, "target": { "kind": "outputButton", "output": "vjoy", "button": 3 } },
			  { "id": "high", "min": 0.5, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 4 } } ] }
			""",
			"""
			{ "kind": "macro", "id": "macro", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 2 },
			  "onPress": [ { "kind": "press", "output": "vjoy", "button": 5 } ], "onRelease": [ { "kind": "release", "output": "vjoy", "button": 5 } ] }
			""");
		using var rig = new Rig(Json(routes));

		var runtimeRoutes = ((ITraceableRuntime)rig.Runtime).Routes;
		var map = TelemetryRoutes.Map(rig.Compiled.Origins, runtimeRoutes);

		Assert.Equal(
			["fine", "fire", "fireTwin", "macro", "merged", "mouse", "mouseTwin", "relative", "roll", "scroll", "zones"],
			map.Keys.Order(StringComparer.Ordinal));
		Assert.Equal(2, map["zones"].Numbers.Length);
		Assert.Equal([("coarse", Axis.Z), ("fine", Axis.Rx)], Parts("fine"));
		Assert.Equal([("increase", Axis.Ry), ("decrease", Axis.Rz)], Parts("relative"));
		Assert.Equal([("target", Axis.Y)], Parts("merged"));
		Assert.All(map.Where(static route => route.Key is not ("fine" or "relative" or "merged")), static route => Assert.Empty(route.Value.Parts));
		Assert.All(map.Where(static route => route.Key != "zones"), static route => Assert.Single(route.Value.Numbers));
		Assert.Equal(Axis.Z, Assert.IsType<AxisRoute>(Only("fine")).OutputBinding.Axis);
		Assert.Equal(Axis.Ry, Assert.IsType<AxisRoute>(Only("relative")).OutputBinding.Axis);
		Assert.Equal(5, Assert.IsType<AxisToMouseRoute>(Only("mouseTwin")).Sensitivity);
		Assert.NotEqual(map["mouse"].Numbers[0], map["mouseTwin"].Numbers[0]);
		// Equal routes run as one, and both rows show it.
		Assert.Equal(map["fire"].Numbers[0], map["fireTwin"].Numbers[0]);
		Assert.IsType<ButtonMacroRoute>(Only("macro"));
		return;

		IRoute Only(string id) => runtimeRoutes[Assert.Single(map[id].Numbers)].Route;

		IEnumerable<(string, Axis)> Parts(string id) =>
			map[id].Parts.Select(part => (part.Target, Assert.IsType<AxisRoute>(runtimeRoutes[part.Number].Route).OutputBinding.Axis));
	}

	/// <summary>What goes into each step, what comes out of it, and the share of the precision curve in it.</summary>
	private static string[] Steps(JsonElement route) =>
	[
		..route.GetProperty("parts").EnumerateArray().Where(static part => part.GetProperty("target").GetString()!.StartsWith("step", StringComparison.Ordinal))
			.Select(static part => part.GetProperty("active").GetBoolean() ? $"{part.GetProperty("scaled").GetRawText()} > {part.GetProperty("modified").GetRawText()} ({part.GetProperty("output").GetRawText()})" : "none"),
	];

	/// <summary>A list that is shared and stands in another one has no step of its own: the steps are those that run.</summary>
	[Fact]
	public void SeveralModifiers_SayWhatEachOneDoes()
	{
		const string Curves =
			"""
			"half": { "kind": "curve", "max": 0.5 },
			"both": { "kind": "chain", "steps": [ { "kind": "curve", "max": 0.5 }, { "kind": "curve", "exponent": 2 } ] }
			""";
		const string Chain =
			"""
			, "modifier": { "kind": "chain", "steps": [
			  { "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.5 },
			    "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } } ] },
			  { "kind": "ref", "curve": "both" } ] }
			""";
		using var rig = new Rig(Json(string.Join(",",
			AxisRoute(extra: Chain),
			AxisRoute("one", target: "y", extra: """, "modifier": { "kind": "chain", "steps": [ { "kind": "ref", "curve": "half" } ] } """),
			AxisRoute("slow", "landing", "y", "z", """, "modifier": { "kind": "ref", "curve": "both" } """)), Layers, HoldLanding, Curves));
		var messages = new Messages();
		using var reporter = rig.Profile.ReportAsText(messages.Add);
		rig.Stick.SetAxisValue(Axis.X, 1.0);
		rig.Stick.SetAxisValue(Axis.Y, 0.5);
		rig.Stick.SetAxisValue(Axis.Z, 0.5);

		reporter.Watch(Watch("roll", "one", "slow"));
		var routes = StepUntilNext(rig, messages).GetProperty("routes").EnumerateArray().ToArray();
		Assert.Equal(["1 > 0.75 (0.5)", "0.75 > 0.375 (null)", "0.375 > 0.14062 (null)"], Steps(routes[0]));
		Assert.Equal(0.14062, routes[0].GetProperty("output").GetDouble());
		Assert.False(routes[1].TryGetProperty("parts", out _));
		// What a route did last says nothing once the mode doesn't use it.
		Assert.Equal(["none", "none"], Steps(routes[2]));

		rig.Stick.PressButton(7);
		JsonElement slow;
		do
		{
			slow = StepUntilNext(rig, messages);
		}
		while (slow.GetProperty("type").GetString() != "telemetry" || !slow.GetProperty("routes").EnumerateArray().Any(static route => route.GetProperty("route").GetString() == "slow"));
		Assert.Equal(["0.5 > 0.25 (null)", "0.25 > 0.0625 (null)"], Steps(slow.GetProperty("routes").EnumerateArray().Single(static route => route.GetProperty("route").GetString() == "slow")));
	}

	/// <summary>After its two outputs, once.</summary>
	[Fact]
	public void SeveralModifiersOfAFineAxis_SayWhatEachOneDoes()
	{
		const string Chain = """{ "kind": "chain", "steps": [ { "kind": "curve", "max": 0.5 }, { "kind": "curve", "max": 0.5 } ] }""";
		var fine = FineWithBlend[..FineWithBlend.IndexOf("\"modifier\"", StringComparison.Ordinal)] + $"\"modifier\": {Chain} }}";
		using var rig = new Rig(Json(fine));
		var messages = new Messages();
		using var reporter = rig.Profile.ReportAsText(messages.Add);
		rig.Stick.SetAxisValue(Axis.Y, 0.8);
		reporter.Watch(Watch("fine"));
		var route = StepUntilNext(rig, messages).GetProperty("routes")[0];
		Assert.Equal(["0.8 > 0.4 (null)", "0.4 > 0.2 (null)"], Steps(route));
		Assert.Equal(["coarse", "fine", "step0", "step1"], route.GetProperty("parts").EnumerateArray().Select(static part => part.GetProperty("target").GetString()));
	}

	private const string FineWithBlend =
		"""
		{ "kind": "fineAxis", "id": "fine", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "y" },
		  "coarse": { "output": "vjoy", "axis": "z" }, "fine": { "output": "vjoy", "axis": "rx" }, "fineScale": 0.4,
		  "modifier": { "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.5 },
		    "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } } ] } }
		""";

	[Fact]
	public void Parts_HaveEveryOutput_AndBlendIsSent()
	{
		using var rig = new Rig(Json(FineWithBlend));
		var messages = new Messages();
		using var reporter = rig.Profile.ReportAsText(messages.Add);
		rig.Stick.SetAxisValue(Axis.Y, 0.8);
		rig.Stick.SetAxisValue(Axis.Z, 0.5);

		reporter.Watch(Watch("fine"));
		var route = StepUntilNext(rig, messages).GetProperty("routes")[0].GetRawText();

		Assert.EndsWith(
			"""
			"scaled":0.8,"modified":0.6,"output":0.6,"blend":0.5,"parts":[{"target":"coarse","active":true,"scaled":0.8,"modified":0.6,"output":0.6},{"target":"fine","active":true,"scaled":0.8,"modified":0,"output":0}]}
			""".TrimEnd(), route);

		// Into the range of the fine output: now that one moves, and the coarse one rests.
		rig.Stick.SetAxisValue(Axis.Y, 0.4);
		var parts = StepUntilNext(rig, messages).GetProperty("routes")[0].GetProperty("parts");
		Assert.Equal([0, 0.75], parts.EnumerateArray().Select(static part => part.GetProperty("output").GetDouble()));
	}

	/// <summary>The top fields show the increase output, so only the part tells that this route has changed.</summary>
	[Fact]
	public void PartThatChangesAlone_IsSent()
	{
		using var rig = new Rig(Json(
			"""
			{ "kind": "absoluteRelative", "id": "relative", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "z" },
			  "increase": { "output": "vjoy", "axis": "ry" }, "decrease": { "output": "vjoy", "axis": "rz" }, "initialValue": 1 }
			"""));
		var messages = new Messages();
		using var reporter = rig.Profile.ReportAsText(messages.Add);
		reporter.Watch(Watch("relative"));

		(double Raw, double Increase, double Decrease)? last = null;
		var isSent = false;
		var end = System.Diagnostics.Stopwatch.StartNew();
		// On a busy PC, the reporter's thread can sleep through a whole movement, so there is always another one.
		for (var frame = 0; !isSent && end.Elapsed < _Patience; frame++)
		{
			if (frame % 200 == 0)
			{
				rig.Stick.SetAxisValue(Axis.Z, frame % 400 == 0 ? -1 : 1);
			}

			rig.Step();
			Thread.Sleep(1);
			while (messages.Count > 0)
			{
				var route = messages.Next().GetProperty("routes")[0];
				var parts = route.GetProperty("parts");
				Assert.Equal(["increase", "decrease"], parts.EnumerateArray().Select(static part => part.GetProperty("target").GetString()));
				var now = (route.GetProperty("raw").GetDouble(), parts[0].GetProperty("output").GetDouble(), Decrease: parts[1].GetProperty("output").GetDouble());
				isSent |= last is { } before && before != now && before == now with { Decrease = before.Decrease };
				last = now;
			}
		}

		Assert.True(isSent, $"The last values were {last}.");
	}

	[Fact]
	public void SameRouteInTwoModes_IsTwoRoutes()
	{
		using var rig = new Rig(Json(string.Join(",", AxisRoute(), AxisRoute("other", "landing")), Layers));

		var map = TelemetryRoutes.Map(rig.Compiled.Origins, ((ITraceableRuntime)rig.Runtime).Routes);

		Assert.NotEqual(map["roll"].Numbers[0], map["other"].Numbers[0]);
	}

	[Fact]
	public void Zones_ReportTogether()
	{
		const string Zones =
			"""
			{ "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "y" }, "zones": [
			  { "id": "low", "min": -1, "max": -0.5, "target": { "kind": "outputButton", "output": "vjoy", "button": 3 } },
			  { "id": "high", "min": 0.5, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 4 } } ] }
			""";
		using var rig = new Rig(Json(Zones));
		var messages = new Messages();
		using var reporter = rig.Profile.ReportAsText(messages.Add);
		reporter.Watch(Watch("zones"));
		Assert.Equal(0, StepUntilNext(rig, messages).GetProperty("routes")[0].GetProperty("output").GetInt32());

		rig.Stick.SetAxisValue(Axis.Y, 0.75);

		var sample = StepUntilNext(rig, messages).GetProperty("routes")[0];
		Assert.Equal(0.75, sample.GetProperty("normalized").GetDouble());
		Assert.Equal(1, sample.GetProperty("output").GetInt32());
	}

	/// <summary>The editor takes the press from here, so it comes with the value that starts it.</summary>
	[Fact]
	public void AZoneThatTaps_IsPressedWithTheFirstValueInIt_AndNotForAsLongAsTheAxisIsThere()
	{
		const string Zones =
			"""
			{ "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "y" }, "zones": [
			  { "id": "high", "min": 0.5, "max": 1, "mode": "pulse", "target": { "kind": "outputButton", "output": "vjoy", "button": 4 } } ] }
			""";
		using var rig = new Rig(Json(Zones));
		var messages = new Messages();
		using var reporter = rig.Profile.ReportAsText(messages.Add);
		reporter.Watch(Watch("zones"));
		StepUntilNext(rig, messages);

		rig.Stick.SetAxisValue(Axis.Y, 0.75);

		Assert.Equal((0.75, 1), Read());
		Assert.Equal((0.75, 0), Read());

		(double Normalized, int Output) Read() => StepUntilNext(rig, messages).GetProperty("routes")[0] is var sample ? (sample.GetProperty("normalized").GetDouble(), sample.GetProperty("output").GetInt32()) : default;
	}

	[Fact]
	public void WatchLine_SurvivesTheTrip()
	{
		var watch = new TelemetryWatch { Routes = ["r-1", "Knüppel \"links\"\n"], MaxHz = 30, Revision = 12, Number = uint.MaxValue, Profile = "f18", Branch = "Nächte" };

		var line = watch.ToLine();

		Assert.DoesNotContain('\n', line);
		Assert.True(line.All(char.IsAscii));
		var read = TelemetryWatch.FromLine(line)!;
		Assert.Equal(watch.Routes.AsEnumerable(), read.Routes);
		Assert.Equal((30, 12), (read.MaxHz, read.Revision));
		Assert.Equal((uint.MaxValue, "f18", "Nächte"), (read.Number, read.Profile, read.Branch));
		Assert.Null(TelemetryWatch.FromLine((watch with { Branch = null }).ToLine())!.Branch);
	}

	[Theory]
	[InlineData("stop")]
	[InlineData("")]
	[InlineData("[]")]
	[InlineData("""{ "type": "telemetry.watch" }""")]
	[InlineData("""{ "type": "telemetry.watch", "routes": [1], "maxHz": 60, "revision": 1 }""")]
	[InlineData("""{ "type": 4, "routes": [], "maxHz": 60, "revision": 1 }""")]
	public void OtherLines_AreNoWatch(string line) => Assert.Null(TelemetryWatch.FromLine(line));

	private static readonly ImmutableArray<string> _Roll = ["roll"];

	/// <summary>The hub doesn't look at what it passes on, so here it can be anything.</summary>
	private static void Subscribe(TelemetryHub hub, List<string> receiver, string profileId, ImmutableArray<string> routes, int maxHz) =>
		hub.Subscribe(receiver, profileId, routes, maxHz, static _ => { }, message => receiver.Add(Encoding.UTF8.GetString(message)));

	/// <summary>A page knows by the number which values are the answer to its question, also when another process answers.</summary>
	[Fact]
	public void Hub_NumbersItsQuestions_OverAllProfiles()
	{
		var hub = new TelemetryHub(static _ => 5);
		var asked = new List<TelemetryWatch>();
		void Ask(string line) => asked.Add(TelemetryWatch.FromLine(line)!);
		Subscribe(hub, [], "test", _Roll, 60);
		Subscribe(hub, [], WatchKey.Of("test", "night"), _Roll, 60);

		using (hub.Start("test", Ask))
		{
		}

		using var watcher = hub.Start("TEST", Ask);
		using var branch = hub.Start(WatchKey.Of("test", "night"), Ask);
		Subscribe(hub, [], "test", _Roll, 60);

		Assert.Equal([("test", null, 1u), ("TEST", null, 2u), ("test", "night", 3u), ("TEST", null, 4u)], asked.Select(static watch => (watch.Profile, watch.Branch, watch.Number)));
	}

	[Fact]
	public void Hub_AsksForTheUnion_AndSendsToAll()
	{
		var hub = new TelemetryHub(static _ => 5);
		var asked = new List<TelemetryWatch>();
		using var running = hub.Start("test", line => asked.Add(TelemetryWatch.FromLine(line)!));
		Assert.Empty(asked);
		List<string> first = [], second = [], other = [];

		Subscribe(hub, first, "test", _Roll, 30);
		Subscribe(hub, second, "TEST", ["pitch", "roll"], 60);
		Subscribe(hub, other, "another", ["yaw"], 60);
		running.Publish("message"u8);

		Assert.Equal(["roll", "pitch"], asked[^1].Routes.AsEnumerable());
		Assert.Equal((60, 5), (asked[^1].MaxHz, asked[^1].Revision));
		Assert.Equal(["message"], first);
		Assert.Equal(["message"], second);
		Assert.Empty(other);

		hub.Unsubscribe(second);
		Assert.Equal(["roll"], asked[^1].Routes.AsEnumerable());
		Subscribe(hub, first, "test", [], 60);
		Assert.Empty(asked[^1].Routes);
		running.Publish("too late"u8);
		Assert.Single(first);

		var count = asked.Count;
		hub.Unsubscribe(first);
		hub.Unsubscribe(other);
		Assert.Equal(count, asked.Count);
	}

	[Fact]
	public void Hub_KeepsSubscriptionsOverARestart()
	{
		var revision = 1;
		var hub = new TelemetryHub(_ => revision);
		var received = new List<string>();
		Subscribe(hub, received, "test", _Roll, 60);

		var asked = new List<TelemetryWatch>();
		var old = hub.Start("test", line => asked.Add(TelemetryWatch.FromLine(line)!));
		old.Dispose();
		old.Publish("from the old process"u8);
		revision = 2;
		using var running = hub.Start("test", line => asked.Add(TelemetryWatch.FromLine(line)!));
		running.Publish("from the new process"u8);

		Assert.Equal([1, 2], asked.Select(static watch => watch.Revision));
		Assert.All(asked, static watch => Assert.Equal(_Roll.AsEnumerable(), watch.Routes));
		Assert.Equal(["from the new process"], received);
	}

	/// <summary>Never takes anything, like a pipe that nobody reads.</summary>
	private sealed class StuckStream : MemoryStream
	{
		public readonly ManualResetEventSlim IsStuck = new();
		public override void Write(ReadOnlySpan<byte> buffer)
		{
			IsStuck.Set();
			Thread.Sleep(Timeout.Infinite);
		}
	}

	[Fact]
	public void FullPipe_StopsNeitherTheLoopNorTheEnd()
	{
		using var rig = new Rig(Json(AxisRoute()));
		var output = new StuckStream();
		var host = new SupervisedRunnerHost(new StringReader(Watch("roll").ToLine()), output);
		using var stop = new CancellationTokenSource();
		using (host.StopWhenAsked(stop))
		{
			host.OfferTelemetry(rig.Profile.ReportTo);
			var end = System.Diagnostics.Stopwatch.StartNew();
			while (!output.IsStuck.IsSet && end.Elapsed < _Patience)
			{
				rig.Step();
				Thread.Sleep(1);
			}

			Assert.True(output.IsStuck.IsSet);
			end.Restart();
			for (var frame = 0; frame < 1000; frame++)
			{
				rig.Stick.SetAxisValue(Axis.X, frame / 1000.0);
				rig.Step();
			}

			Assert.True(end.Elapsed < _Patience);
			host.Report(new(RunnerStatus.Stopped));
			Assert.True(end.Elapsed < _Patience);
		}
	}

	/// <summary>Never takes a line, like a process that hangs.</summary>
	private sealed class StuckWriter : StringWriter
	{
		public override void WriteLine(string? value) => Thread.Sleep(Timeout.Infinite);
	}

	[Fact]
	public void HangingProfile_BlocksNobody()
	{
		var input = new RunnerInput(new StuckWriter());

		var calls = Task.Run(() =>
		{
			input.Watch("a");
			input.Watch("b");
			input.Stop();
		}, TestContext.Current.CancellationToken);

		Assert.True(calls.Wait(_Patience, TestContext.Current.CancellationToken));
	}

	[Fact]
	public void WholeChain_FromTheStickToTheEditorAndBack()
	{
		using var toProfile = new AnonymousPipeServerStream(PipeDirection.Out);
		using var commands = new AnonymousPipeClientStream(PipeDirection.In, toProfile.ClientSafePipeHandle);
		using var fromProfile = new AnonymousPipeServerStream(PipeDirection.In);
		using var status = new AnonymousPipeClientStream(PipeDirection.Out, fromProfile.ClientSafePipeHandle);

		// The profile's process, as ProfileRunner does it.
		using var rig = new Rig(Json(string.Join(",", AxisRoute(), AxisRoute("slow", "landing", "y")), Layers, HoldLanding),
			StopwatchTimeSource.Instance);
		var host = new SupervisedRunnerHost(new StreamReader(commands), status);
		using var stop = new CancellationTokenSource();
		using var hostStop = host.StopWhenAsked(stop);
		var profile = Task.Factory.StartNew(() =>
		{
			host.OfferTelemetry(rig.Profile.ReportTo);
			host.Report(new(RunnerStatus.Running));
			rig.Profile.Run(stop.Token);
			host.Report(new(RunnerStatus.Stopped));
			status.Dispose();
		}, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);

		// The tray app, as ProfileSupervisor does it.
		var hub = new TelemetryHub(static _ => 7);
		var input = new RunnerInput(new StreamWriter(toProfile));
		var statuses = new BlockingCollection<RunnerStatus>();
		var tray = Task.Factory.StartNew(() =>
		{
			var frames = new RunnerFrameReader(fromProfile);
			TelemetryHub.RunningProfile? running = null;
			while (frames.TryRead(out var kind, out var content))
			{
				if (kind == RunnerFrameKind.Live)
				{
					running?.Publish(content);
					continue;
				}

				var message = RunnerMessage.FromContent(content)!;
				if (message.Status == RunnerStatus.Running)
				{
					running = hub.Start("test", input.Watch);
				}

				statuses.Add(message.Status);
			}

			running?.Dispose();
		}, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);

		// The editor's connection. Nothing moves, and the values still come.
		var messages = new Messages();
		var session = new EditorSession(new NoProfiles(), "secret")
		{
			Services = new() { Telemetry = hub },
			Push = messages.Add,
			PushLive = new LiveText(messages.Add).Add,
		};
		session.Handle(EditorHello.Text);
		using (var reply = JsonDocument.Parse(session.Handle(
			       """{ "type": "telemetry.subscribe", "id": 2, "profile": "test", "routes": ["roll", "slow"], "maxHz": 60 }""")))
		{
			Assert.Equal("reply", reply.RootElement.GetProperty("type").GetString());
		}

		var first = messages.Next();
		Assert.Equal(7, first.GetProperty("revision").GetInt32());
		Assert.Equal(["roll", "slow"], Ids(first));

		rig.Stick.SetAxisValue(Axis.X, 0.5);
		Assert.Equal(["roll"], Ids(messages.Next("telemetry")));

		rig.Stick.PressButton(7);
		Assert.Equal("landing", messages.Next("layer.changed").GetProperty("layer").GetString());
		Assert.Equal("landing", messages.Next("telemetry").GetProperty("layer").GetString());

		// A closed page is sent nothing more, and the profile goes on.
		session.Dispose();
		rig.Stick.SetAxisValue(Axis.Y, 0.5);
		messages.AssertNone();
		Assert.False(profile.IsCompleted);

		input.Stop();
		Assert.True(Task.WaitAll([profile, tray], (int)_Patience.TotalMilliseconds, TestContext.Current.CancellationToken));
		Assert.Equal([RunnerStatus.Running, RunnerStatus.Stopped], statuses.ToArray());
	}

	[Fact]
	public void ClosedPipe_StopsTheProfile()
	{
		var host = new SupervisedRunnerHost(new StringReader(string.Empty), new MemoryStream());
		using var stop = new CancellationTokenSource();

		using var _ = host.StopWhenAsked(stop);

		Assert.True(stop.Token.WaitHandle.WaitOne(_Patience));
	}

	/// <summary>A frame hangs, so the profile can't stop, and the app that would end its process may be gone itself.</summary>
	[Theory]
	[InlineData("")]
	[InlineData(RunnerMessage.StopCommand)]
	public void AProcessThatDoesNotStop_EndsAnyway(string said)
	{
		using var ends = new ManualResetEventSlim();
		using var stop = new CancellationTokenSource();
		var wasAsked = false;
		var host = new SupervisedRunnerHost(new StringReader(said), new MemoryStream())
		{
			EndAnywayAfter = TimeSpan.Zero,
			EndAnyway = () =>
			{
				wasAsked = stop.IsCancellationRequested;
				ends.Set();
			},
		};
		using var _ = host.StopWhenAsked(stop);
		Assert.True(ends.Wait(_Patience, TestContext.Current.CancellationToken));
		Assert.True(wasAsked);
	}

	private sealed class NoProfiles : IProfileStore
	{
		public ImmutableArray<StoredProfile> List() => [];
		public string? Read(string profileId) => null;
		public DeviceFileDocument ReadDeviceFile(string name) => throw new NotSupportedException();
		public int Revision(string profileId) => 1;
		public int Write(string profileId, string json) => throw new NotSupportedException();
		public void Create(string name, string json) => throw new NotSupportedException();
		public string? ReadDraft(string profileId, string branch) => null;
		public void WriteDraft(string profileId, string branch, string text) => throw new NotSupportedException();
		public void DeleteDraft(string profileId, string branch) => throw new NotSupportedException();
		public ImmutableArray<StoredVersion> Versions(string profileId) => [];
		public string? ReadVersion(string profileId, StoredVersion version) => null;
	}
}
