using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Live values of states, used or not, with the loop running as it does in a profile.</summary>
public sealed class StateTelemetryTests : IDisposable
{
	private const string Throttle =
		"""
		"devices": {
		    "throttle": { "name": "Throttle", "identities": {
		        "windows": { "productName": "Throttle", "productGuid": "00000002-0000-0000-0000-504944564944" },
		        "linux": { "productName": "Throttle", "productGuid": "00000002-0000-0000-0000-504944564944" } } },
		    "pedals": { "name": "Pedals", "identities": {
		        "windows": { "productName": "Pedals", "productGuid": "00000003-0000-0000-0000-504944564944" },
		        "linux": { "productName": "Pedals", "productGuid": "00000003-0000-0000-0000-504944564944" } } },
		""";

	private const string States =
		"""
		"idle": { "type": "axisZone", "settings": { "axis": { "kind": "axis", "device": "stick", "axis": "x" }, "min": 0.5, "max": 1 } },
		"a-held": { "type": "buttonState", "settings": { "button": { "kind": "button", "device": "stick", "button": 2 }, "how": "held" } },
		"b-toggled": { "type": "buttonState", "settings": { "button": { "kind": "button", "device": "stick", "button": 3 }, "how": "toggle" } },
		"c-program": { "type": "program", "settings": { "program": "Other.exe", "when": "running" } },
		"d-nested": { "type": "buttonState", "inverted": true, "settings": { "button": { "kind": "computed", "source": "idle" }, "how": "held" } },
		"e-otherDevice": { "type": "axisZone", "settings": { "axis": { "kind": "axis", "device": "throttle", "axis": "x" }, "min": 0.5, "max": 1 } },
		"f-otherHeld": { "type": "buttonState", "settings": { "button": { "kind": "button", "device": "throttle", "button": 1 }, "how": "held" } },
		"g-key": { "type": "buttonState", "settings": { "button": { "kind": "key", "key": "G" }, "how": "toggle" } },
		"h-missing": { "type": "axisZone", "settings": { "axis": { "kind": "axis", "device": "pedals", "axis": "x" }, "min": 0.5, "max": 1 } },
		"i-mouse": { "type": "axisZone", "settings": { "axis": { "kind": "mouseAxis", "axis": "x" }, "min": 0.5, "max": 1 } },
		"outside": { "type": "axisZone", "inverted": true, "settings": { "axis": { "kind": "axis", "device": "stick", "axis": "x" }, "min": -0.3, "max": 0.3 } }
		""";

	private static readonly string _Profile = Json(
			"""
			{ "kind": "button", "id": "one", "layer": "main", "source": { "kind": "computed", "source": "idle" },
			  "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } },
			{ "kind": "button", "id": "two", "layer": "main", "source": { "kind": "process", "program": "Game.exe", "condition": "focused" },
			  "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } }
			""")
		.Replace("\"devices\": {", Throttle).Replace("\"curves\": {", $"\"computed\": {{ {States} }}, \"curves\": {{");

	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeJoystickDevice _Stick;
	private readonly FakeJoystickDevice _Throttle;
	private readonly FakeOutputDevice _Output;
	private readonly BlockingCollection<string> _Messages = [];
	private readonly Dictionary<string, bool?> _States = [];
	private readonly Dictionary<string, bool> _Programs = [];
	private readonly CancellationTokenSource _Stop = new();
	private Task _Loop = Task.CompletedTask;

	public StateTelemetryTests()
	{
		// Ids as DeviceMatching gives them: the aliases in order. The pedals are not connected.
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 1).AddAxis(Axis.X).AddButtons(4).Build();
		_Throttle = _Fakes.AddInputDevice("Throttle", deviceId: 2).AddAxis(Axis.X).AddButtons(2).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(4).Build();
	}

	public void Dispose()
	{
		_Stop.Cancel();
		_Loop.Wait(Patience.Limit);
		_Fakes.Dispose();
	}

	private void Start(bool isWatch, int sendMilliseconds = 0)
	{
		if (isWatch)
		{
			Run(ProfileRuntime.Build(Load(_Profile), _Fakes.InputDeviceFactory, WatchOutputDeviceFactory.Instance));
		}
		else
		{
			Run(ProfileRuntime.Build(Load(_Profile), _Fakes.InputDeviceFactory, _Fakes.OutputDeviceFactory));
		}

		void Run<TOutputDevice>(ProfileRuntime<FakeJoystickDevice, TOutputDevice> runtime) where TOutputDevice : OutputDevice
		{
			var reporter = runtime.ReportTo(line =>
			{
				Thread.Sleep(sendMilliseconds);
				_Messages.Add(Encoding.UTF8.GetString(line));
			});
			_Loop = Task.Factory.StartNew(() =>
			{
				using (runtime)
				using (reporter)
				{
					runtime.Run(_Stop.Token);
				}
			}, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
			reporter.Watch(new() { MaxHz = 240, Revision = 1, Controls = true });
		}
	}

	/// <summary>Reads messages until the states are as expected.</summary>
	private void Until(Func<bool> isDone, string what)
	{
		var clock = Stopwatch.StartNew();
		while (!isDone())
		{
			Assert.True(clock.Elapsed < Patience.Limit, $"{what}: {string.Join(", ", _States)}, {string.Join(", ", _Programs)}");
			if (_Messages.TryTake(out var line, 100))
			{
				Read(line);
			}
		}
	}

	private void Read(string line)
	{
		using var message = JsonDocument.Parse(line);
		if (message.RootElement.TryGetProperty("computed", out var states))
		{
			foreach (var state in states.EnumerateArray())
			{
				_States[state.GetProperty("source").GetString()!] =
					state.GetProperty("available").GetBoolean() ? state.GetProperty("pressed").GetBoolean() : null;
			}
		}

		if (message.RootElement.TryGetProperty("programs", out var programs))
		{
			foreach (var program in programs.EnumerateArray())
			{
				_Programs[$"{program.GetProperty("program").GetString()} {program.GetProperty("condition").GetString()}"] = program.GetProperty("active").GetBoolean();
			}
		}
	}

	private bool Is(string id, bool expected) => _States.GetValueOrDefault(id) == expected;

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void EveryState_HasItsValue_UsedOrNot(bool isWatch)
	{
		Start(isWatch);
		Until(() => _States.Count > 0 && _Programs.Count > 0, "first message");
		// A run opens nothing for a state that nothing uses. The button of the throttle is read for the list of controls anyway.
		string[] always = ["a-held", "b-toggled", "c-program", "d-nested", "f-otherHeld", "idle", "outside"];
		string[] expected = isWatch ? [..always, "e-otherDevice", "g-key", "i-mouse"] : always;
		Assert.Equal(expected.Order(), _States.Keys.Order());
		Assert.Equal(["Game.exe focused", "Other.exe running"], _Programs.Keys.Order());
		Assert.Equal(isWatch ? 1 : 0, _Fakes.HostInput.KeyboardOpenCount);
		Assert.Equal(isWatch ? 1 : 0, _Fakes.HostInput.MouseOpenCount);
		Assert.True(Is("idle", false) && Is("d-nested", true));

		_Stick.SetAxisValue(Axis.X, 0.75);
		Until(() => Is("idle", true) && Is("d-nested", false), "zone");

		_Stick.PressButton(2);
		_Stick.PressButton(3);
		Until(() => Is("a-held", true) && Is("b-toggled", true), "buttons down");
		_Stick.ReleaseButton(2);
		_Stick.ReleaseButton(3);
		Until(() => Is("a-held", false), "buttons up");
		Assert.True(Is("b-toggled", true));

		_Fakes.HostInput.SetProcess("Other.exe", running: true);
		Until(() => Is("c-program", true) && _Programs["Other.exe running"], "program that only a state names");
		_Fakes.HostInput.SetProcess("Game.exe", running: true, focused: true);
		Until(() => _Programs["Game.exe focused"], "program of a route");

		_Throttle.PressButton(1);
		Until(() => Is("f-otherHeld", true), "button of a device that no route reads");
		if (isWatch)
		{
			_Throttle.SetAxisValue(Axis.X, 1);
			Until(() => Is("e-otherDevice", true), "axis of a device that no route reads");
			_Fakes.HostInput.Keyboard.Press(NamedKey.G);
			Until(() => Is("g-key", true), "key");
		}
		else
		{
			Assert.True(SpinWait.SpinUntil(() => _Output.GetButtonState(1) && _Output.GetButtonState(2), Patience.Limit));
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void AnInvertedZone_IsTrueOutsideOfItsEdges_AndNotAtRest(bool isWatch)
	{
		Start(isWatch);
		Until(() => Is("outside", false), "at rest");
		foreach (var position in (ReadOnlySpan<double>)[0.75, -0.75])
		{
			_Stick.SetAxisValue(Axis.X, position);
			Until(() => Is("outside", true), "outside");
			_Stick.SetAxisValue(Axis.X, 0.0);
			Until(() => Is("outside", false), "back at rest");
		}
	}

	[Fact]
	public void TheStatesOfALostDevice_HaveNoValue_ButAToggleKeepsItsOwn()
	{
		Start(isWatch: false);
		// What is held from the start is no press for the toggle.
		Until(() => Is("b-toggled", false), "first message");
		_Stick.PressButton(3);
		_Stick.SetAxisValue(Axis.X, 0.75);
		Until(() => Is("idle", true) && Is("outside", true) && Is("d-nested", false) && Is("b-toggled", true), "before");

		// Without a value a state is off: neither the inverted one nor the one on top of another comes on.
		_Stick.FailWith = "gone";
		// Wakes the loop, which reads it then.
		_Stick.SetAxisValue(Axis.X, 0.75);
		Until(() => _States is { } now && now["idle"] is null && now["outside"] is null && now["d-nested"] is null, "lost");
		Assert.True(Is("b-toggled", true));
	}

	[Fact]
	public void ADeviceThatNoRouteReads_IsStillAsked_WhenSendingTakesLongerThanThePeriod()
	{
		// 240 messages a second are one every 4 ms. Nothing else moves, so no frame helps.
		Start(isWatch: false, sendMilliseconds: 20);
		Until(() => Is("f-otherHeld", false), "first message");
		for (var press = 0; press < 3; press++)
		{
			_Throttle.PressButton(1);
			Until(() => Is("f-otherHeld", true), "down");
			_Throttle.ReleaseButton(1);
			Until(() => Is("f-otherHeld", false), "up");
		}
	}

	[Fact]
	public void WhatNeedsTheUsersCode_OrADeviceWithoutAnId_IsLeftOut()
	{
		var json = _Profile.Replace("\"i-mouse\": {",
			"""
			"j-custom": { "type": "test.bothHeld", "settings": {
			  "first": { "kind": "button", "device": "stick", "button": 1 }, "second": { "kind": "button", "device": "stick", "button": 2 } } },
			"k-onCustom": { "type": "buttonState", "settings": { "button": { "kind": "computed", "source": "j-custom" }, "how": "toggle" } },
			"i-mouse": {
			""");
		// Without the pedals.
		var compiled = ProfileCompiler.Compile(Load(json), new Dictionary<string, int> { ["stick"] = 0, ["throttle"] = 1 }, CustomTypes.All);
		Assert.Equal(["a-held", "b-toggled", "c-program", "d-nested", "e-otherDevice", "f-otherHeld", "g-key", "i-mouse", "idle", "outside"],
			compiled.ComputedSources.Select(static source => source.Id));
		Assert.Equal(["stick"], compiled.UsedDevices);
	}
}
