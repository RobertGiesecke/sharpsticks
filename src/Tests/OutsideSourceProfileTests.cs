using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Sources whose data comes from outside in a profile: what they may do there, previews, and what an editor gets.</summary>
public sealed class OutsideSourceProfileTests
{
	private const string Marked = "\"state\": { \"type\": \"test.gameState\", \"name\": \"In a menu\", \"settings\": { \"game\": \"NAME\" } }";
	private const string Button = """{ "kind": "button", "device": "stick", "button": 1 }""";

	/// <summary>Everything that can be made from the marked one.</summary>
	private const string Made =
		Marked + """
		, "inverted": { "type": "buttonState", "inverted": true, "settings": { "button": { "kind": "computed", "source": "state" }, "how": "held" } }
		, "toggle": { "type": "buttonState", "settings": { "button": { "kind": "computed", "source": "state" }, "how": "toggle" } }
		, "axis": { "type": "test.buttonAxis", "settings": { "left": { "kind": "computed", "source": "toggle" }, "right": { "kind": "button", "device": "stick", "button": 2 }, "rampMs": 100 } }
		, "zone": { "type": "axisZone", "settings": { "axis": { "kind": "computed", "source": "axis" }, "min": 0.5, "max": 1 } }
		, "pressing": { "type": "test.gameButton", "settings": { "game": "NAME" } }
		""";

	private static string Read(string id) => $$"""{ "kind": "computed", "source": "{{id}}" }""";

	private static string Profile(string computed, string routes = "", string layers = "", string layerControls = "", string game = "none") =>
		Json(routes, layers, layerControls).Replace("\"curves\": {", $"\"computed\": {{ {computed.Replace("NAME", game)} }}, \"curves\": {{");

	private static ProfileProblem[] Problems(string json) => [..ProfileValidator.Validate(Load(json), CustomTypes.All)];

	private static string[] Refused(string json) =>
	[
		..Problems(json).Where(static problem => problem.Code.StartsWith("choosing-only.", StringComparison.Ordinal))
			.Select(static problem => $"{problem.Severity} {problem.Code} @ {problem.Path}"),
	];

	private static string ButtonRouteOf(string source) => ButtonRoute.Replace(Button, source);

	// ---- May choose, may not press ----------------------------------------------------------------

	[Theory]
	[InlineData("state")]
	[InlineData("inverted")]
	[InlineData("toggle")]
	[InlineData("zone")]
	public void AMarkedSource_CantWorkARoute_AlsoThroughAState(string id)
	{
		Assert.Equal(["Error choosing-only.route @ routes[0].source"], Refused(Profile(Made, ButtonRouteOf(Read(id)))));
		Assert.Equal(["Error choosing-only.route @ routes[0].source"], Refused(Profile(Made,
			$$"""{ "kind": "macro", "id": "m", "layer": "main", "source": {{Read(id)}}, "onPress": [ { "kind": "pressKey", "key": "B" } ], "onRelease": [ { "kind": "releaseKey", "key": "B" } ] }""")));
	}

	[Fact]
	public void AnAxisThatIsMadeFromAMarkedSource_CantWorkARoute()
	{
		Assert.Equal(["Error choosing-only.route @ routes[0].source"],
			Refused(Profile(Made, AxisRoute().Replace("""{ "kind": "axis", "device": "stick", "axis": "x" }""", Read("axis")))));
	}

	private static string MessageOf(string profile) => Problems(profile).Single(static problem => problem.Code.StartsWith("choosing-only.", StringComparison.Ordinal)).Message;

	[Fact]
	public void TheMessage_NamesBoth()
	{
		Assert.Equal("'In a menu' can't press anything, so it can't be the input of a route.", MessageOf(Profile(Made, ButtonRouteOf(Read("state")))));
		Assert.Equal("'toggle' comes from 'In a menu', which can't press anything, so it can't be the input of a route.", MessageOf(Profile(Made, ButtonRouteOf(Read("toggle")))));
	}

	[Fact]
	public void TheMessage_HasTheReasonOfTheExtension_AndNamesTheModeWithSteps()
	{
		var made = Made.Replace("test.gameState", "test.gameRule");
		Assert.Equal("'In a menu' can't be the input of a route. The game doesn't allow that.", MessageOf(Profile(made, ButtonRouteOf(Read("state")))));
		Assert.Equal("'toggle' comes from 'In a menu', so it can't be the input of a route. The game doesn't allow that.", MessageOf(Profile(made, ButtonRouteOf(Read("toggle")))));

		const string mode = """{ "id": "a", "name": "Landing", "onActivated": [ { "kind": "pressKey", "key": "B" }, { "kind": "releaseKey", "key": "B" } ] }""";
		var hold = $$"""{ "kind": "hold", "id": "h", "layer": "a", "source": {{Read("state")}} }""";
		Assert.Equal("'In a menu' can't switch to 'Landing', which has steps that run when it starts or ends. The game doesn't allow that.", MessageOf(Profile(made, layers: mode, layerControls: hold)));
		Assert.Equal("'In a menu' can't press anything, so it can't switch to 'Landing', which has steps that run when it starts or ends.", MessageOf(Profile(Made, layers: mode, layerControls: hold)));
	}

	/// <summary>As in the editor while an extension is being built.</summary>
	[Fact]
	public void AStateFromASourceWithoutItsCode_IsNoProblem()
	{
		var buffer = new System.Buffers.ArrayBufferWriter<byte>();
		using (var writer = new Utf8JsonWriter(buffer))
		{
			CustomTypes.All.WriteSchemas(writer);
		}

		using var json = JsonDocument.Parse(buffer.WrittenMemory);
		Assert.Empty(ProfileValidator.Validate(Load(Profile(Made)), CustomKinds.ReadSchemas(json.RootElement)).Where(static problem => problem.Severity == ProblemSeverity.Error));
	}

	/// <summary>Trying it out presses nothing. The route for that is none of the profile's.</summary>
	[Theory]
	[InlineData("state")]
	[InlineData("toggle")]
	public void AMarkedSource_CanBeTriedOut(string id)
	{
		var profile = Load(Profile(Made));
		using var part = SimulatedPart.Open(ModifierSimulator.PrepareSource(profile, profile.Document.Computed![id]), CustomTypes.All);
		Assert.Equal(0, part.Step(new(), 4).Output);
	}

	[Fact]
	public void ASourceWithoutTheMark_MayDoEverything() => Assert.Empty(Refused(Profile(Made, ButtonRouteOf(Read("pressing")),
		"""{ "id": "a", "onActivated": [ { "kind": "pressKey", "key": "B" } ], "onDeactivated": [ { "kind": "releaseKey", "key": "B" } ] }""",
		$$"""{ "kind": "hold", "id": "h", "layer": "a", "source": {{Read("pressing")}} }""")));

	/// <summary>Whether a curve is used, and how far a blend has gone.</summary>
	[Fact]
	public void AMarkedSource_MayDecideHowAnAxisBends()
	{
		var whenPressed = $$""", "modifier": { "kind": "whenPressed", "buttons": [ {{Read("inverted")}} ], "pressed": { "kind": "curve", "max": 0.5 } } """;
		Assert.Empty(Problems(Profile(Made, AxisRoute(extra: whenPressed))));
	}

	[Theory]
	[InlineData("hold", "", "")]
	[InlineData("cycle", "", "")]
	[InlineData("hold", "onActivated", "Error choosing-only.mode @ layerControls[0].source")]
	[InlineData("cycle", "onActivated", "Error choosing-only.mode @ layerControls[0].source")]
	[InlineData("hold", "onDeactivated", "Error choosing-only.mode @ layerControls[0].source")]
	public void AMarkedSource_MaySwitchToAModeWithoutSteps(string kind, string steps, string expected)
	{
		var mode = steps.Length == 0 ? """{ "id": "a" }""" : $$"""{ "id": "a", "{{steps}}": [ { "kind": "pressKey", "key": "B" }, { "kind": "releaseKey", "key": "B" } ] }""";
		var switched = kind == "hold" ? "\"layer\": \"a\"" : "\"layers\": [ \"a\", \"main\" ]";
		Assert.Equal(expected.Length == 0 ? [] : [expected],
			Refused(Profile(Made, layers: mode, layerControls: $$"""{ "kind": "{{kind}}", "id": "h", {{switched}}, "source": {{Read("state")}} }""")));
	}

	/// <summary>The steps of what a mode is based on run with it, and so do those of a mode that it ends.</summary>
	[Fact]
	public void AMarkedSource_CantSwitch_WhenThatRunsTheStepsOfAnotherMode()
	{
		const string steps = """ "onDeactivated": [ { "kind": "pressKey", "key": "B" }, { "kind": "releaseKey", "key": "B" } ] """;
		Assert.Equal(["Error choosing-only.mode @ layerControls[0].source"], Refused(Profile(Made,
			layers: $$"""{ "id": "a", {{steps}} }, { "id": "b", "base": "a" }""",
			layerControls: $$"""{ "kind": "hold", "id": "h", "layer": "b", "source": {{Read("state")}} }""")));
		Assert.Equal(["Error choosing-only.mode @ layerControls[1].source"], Refused(Profile(Made,
			layers: $$"""{ "id": "a", {{steps}} }, { "id": "b" }""",
			layerControls: $$"""
			{ "kind": "cycle", "id": "c", "layers": [ "a", "main" ], "source": {{Button}} },
			{ "kind": "hold", "id": "h", "layer": "b", "source": {{Read("state")}} }
			""")));
	}

	// ---- The mark ---------------------------------------------------------------------------------

	[Fact]
	public void TheMark_IsInTheSchema_AndAnOlderPackageHasNone()
	{
		Assert.Equal([("test.gameRule", "The game doesn't allow that."), ("test.gameState", null)],
			CustomTypes.All.Where(static kind => kind.Schema.ChoosesOnly).Select(static kind => (kind.Schema.Type, kind.Schema.ChoosesOnlyReason)).Order());

		var buffer = new ArrayBufferWriter<byte>();
		using (var writer = new Utf8JsonWriter(buffer))
		{
			CustomTypes.All.WriteSchemas(writer);
		}

		var json = Encoding.UTF8.GetString(buffer.WrittenSpan);
		Assert.True(MarkIn(json));
		using (var written = JsonDocument.Parse(json))
		{
			Assert.Equal("The game doesn't allow that.", CustomKinds.ReadSchemas(written.RootElement).Find("test.gameRule")!.Schema.ChoosesOnlyReason);
		}

		var older = json.Replace("\"choosesOnly\":true,", string.Empty, StringComparison.Ordinal);
		Assert.NotEqual(json, older);
		Assert.False(MarkIn(older));

		static bool MarkIn(string json)
		{
			using var document = JsonDocument.Parse(json);
			return CustomKinds.ReadSchemas(document.RootElement).Find("test.gameState")!.Schema.ChoosesOnly;
		}
	}

	// ---- Previews ---------------------------------------------------------------------------------

	[Fact]
	public void APreview_OpensNothing_AndHasNoData()
	{
		var name = Guid.NewGuid().ToString();
		var game = FakeGame.Named(name);
		game.IsGearDown = true;
		var profile = Load(Profile(""));
		var prepared = ModifierSimulator.PrepareSource(profile,
			JsonSerializer.Deserialize($$"""{ "type": "test.gameButton", "settings": { "game": "{{name}}" } }""", ProfileJsonContext.Default.ComputedSourceDto)!);
		using var part = SimulatedPart.Open(prepared, CustomTypes.All);

		Assert.Equal(0, part.Step(new(), 4).Output);
		Assert.Equal((0, 0), (game.Opened, game.Reads));
	}

	// ---- What an editor gets ----------------------------------------------------------------------

	private static readonly TimeSpan _Patience = Patience.Limit;

	/// <summary>A running or a watched profile that reads a game, and its messages.</summary>
	internal sealed class Rig : IDisposable
	{
		private readonly FakeDeviceManager _Fakes = new();
		private readonly CancellationTokenSource _Stop = new();
		private readonly BlockingCollection<string> _Messages = [];
		private readonly Task _Loop;
		private readonly TelemetryReporter _Reporter;
		private readonly TelemetryWatch _Watch = new() { MaxHz = 60, Revision = 1, Controls = true };

		public FakeGame Game { get; }

		/// <summary>One that has the name of the game.</summary>
		public FakeStick OtherStick { get; }

		public Rig(string computed, string routes, bool isWatch)
		{
			var name = Guid.NewGuid().ToString();
			(Game, OtherStick) = (FakeGame.Named(name), FakeStick.Named(name));
			_Fakes.AddInputDevice("Stick", deviceId: 1).AddAxis(Axis.X).AddButtons(4).Build();
			_Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(4).Build();
			var profile = Load(Profile(computed, routes.Replace("NAME", name), game: name));
			(_Loop, _Reporter) = isWatch
				? Start(ProfileRuntime.Build(profile, _Fakes.InputDeviceFactory, WatchOutputDeviceFactory.Instance, CustomTypes.All))
				: Start(ProfileRuntime.Build(profile, _Fakes.InputDeviceFactory, _Fakes.OutputDeviceFactory, CustomTypes.All));
			_Reporter.Watch(_Watch);
		}

		private (Task, TelemetryReporter) Start<TOutputDevice>(ProfileRuntime<FakeJoystickDevice, TOutputDevice> runtime) where TOutputDevice : OutputDevice
		{
			var reporter = runtime.ReportAsText(_Messages.Add);
			return (Task.Factory.StartNew(() =>
			{
				using (runtime)
				using (reporter)
				{
					runtime.Run(_Stop.Token);
				}
			}, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default), reporter);
		}

		public void AskAgain() => _Reporter.Watch(_Watch with { Number = 7 });

		/// <summary>The next message with problems.</summary>
		public string Problems()
		{
			while (_Messages.TryTake(out var text, _Patience))
			{
				using var message = JsonDocument.Parse(text);
				if (message.RootElement.GetProperty("type").GetString() == "problems")
				{
					return message.RootElement.GetProperty("parts").GetRawText();
				}
			}

			throw new Xunit.Sdk.XunitException("No message with problems came.");
		}

		/// <summary>Waits until a computed source has this value, null without data.</summary>
		public void Until(string source, bool? expected)
		{
			while (_Messages.TryTake(out var text, _Patience))
			{
				using var message = JsonDocument.Parse(text);
				if (message.RootElement.TryGetProperty("computed", out var states) && states.EnumerateArray().Any(state => state.GetProperty("source").GetString() == source
					    && (state.GetProperty("available").GetBoolean() ? state.GetProperty("pressed").GetBoolean() : (bool?)null) == expected))
				{
					return;
				}
			}

			throw new Xunit.Sdk.XunitException($"{source} never was {expected}.");
		}

		/// <summary>Whether another message with problems comes in a time in which the profile is asked for them again.</summary>
		public bool IsToldAgain()
		{
			var until = System.Diagnostics.Stopwatch.StartNew();
			while (until.ElapsedMilliseconds < 1500)
			{
				if (_Messages.TryTake(out var text, 100) && text.Contains("\"problems\"", StringComparison.Ordinal))
				{
					return true;
				}
			}

			return false;
		}

		public void Dispose()
		{
			_Stop.Cancel();
			Assert.True(_Loop.Wait(_Patience));
			_Fakes.Dispose();
			Assert.Equal(0, Game.Open);
		}
	}

	private const string Sources =
		"""
		"gear": { "type": "test.gameButton", "settings": { "game": "NAME" } }
		, "also": { "type": "test.gameButton", "inverted": true, "settings": { "game": "NAME" } }
		, "state": { "type": "test.gameState", "settings": { "game": "NAME" } }
		""";

	/// <summary>Reading is harmless, and nothing goes out.</summary>
	[Fact]
	public void AWatchedProfile_ReadsTheSource_AlsoIfNothingUsesIt()
	{
		using var rig = new Rig(Sources, "", isWatch: true);
		rig.Until("gear", false);
		rig.Game.IsGearDown = true;
		rig.Until("gear", true);
		rig.Game.HasData = false;
		rig.Until("gear", null);
		// Nothing moves on a device, only the game does.
		rig.Game.HasData = true;
		rig.Until("gear", true);
	}

	/// <summary>It runs for the user, and something that nobody uses is not to cost anything or to go wrong there.</summary>
	[Fact]
	public void ARunningProfile_OpensOnlyWhatItUses()
	{
		using var rig = new Rig(Sources, ButtonRouteOf(Read("gear")), isWatch: false);
		rig.Problems();
		Assert.Equal(1, rig.Game.Opened);
	}

	[DeriveConfig("test.broken")]
	internal sealed record Broken : IComputedButtonSource
	{
		public void FillDevices(ICollection<int> deviceIds)
		{
		}

		public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context) where TInputDevice : JoystickDevice =>
			throw new InvalidOperationException("on purpose");
	}

	[Fact]
	public void AnUnusedSourceThatFails_DoesntKeepTheOthersFromBeingWatched()
	{
		using var rig = new Rig("\"broken\": { \"type\": \"test.broken\", \"settings\": {} }, " + Sources, "", isWatch: true);
		rig.Until("gear", false);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void WhatIsWrong_IsToldAtOnceAndWhenItChanges(bool isWatch)
	{
		using var rig = new Rig(Sources, ButtonRouteOf(Read("gear")), isWatch);
		Assert.Equal("{}", rig.Problems());

		// Nothing else happens, so it is only seen because it is asked for.
		rig.Game.Problem = "The game isn’t running.";
		var expected = isWatch
			? """{"Source also":"The game isn’t running.","Source gear":"The game isn’t running.","Source state":"The game isn’t running."}"""
			: """{"Source gear":"The game isn’t running."}""";
		Assert.Equal(expected, Text(rig.Problems()));
		Assert.False(rig.IsToldAgain());

		rig.AskAgain();
		Assert.Equal(expected, Text(rig.Problems()));
		rig.Game.Problem = null;
		Assert.Equal("{}", rig.Problems());

		static string Text(string json) => JsonSerializer.Serialize(JsonSerializer.Deserialize<SortedDictionary<string, string>>(json), new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
	}

	[Fact]
	public void AProfileWithoutSuchASource_SaysNothingAboutProblems()
	{
		using var rig = new Rig("", ButtonRoute, isWatch: true);
		Assert.False(rig.IsToldAgain());
	}
}

/// <summary>The same with the app's process around it.</summary>
public sealed class OutsideSourceApplyTests() : ProfileWatchTestBase(new Hosts())
{
	/// <summary>As if every program had the types of the tests.</summary>
	internal sealed class Hosts : IProfileHosts
	{
		private static readonly ProfileHost _Host = ProfileHost.Own with { Kinds = CustomTypes.All };

		public Task<ProfileHost> GetAsync(LoadedProfile profile) => Task.FromResult(_Host);
		public ProfileHost TryGet(LoadedProfile profile) => _Host;

		event Action<CustomBuildReport>? IProfileHosts.Changed
		{
			add { }
			remove { }
		}
	}

	/// <summary>So that an extension can share what it has open between the two.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Apply_OpensTheNewSourceBeforeTheOldOneCloses(bool isWatch)
	{
		var name = Guid.NewGuid().ToString();
		var game = FakeGame.Named(name);
		var gear = ButtonRoute.Replace("\"fire\"", "\"fromGame\"").Replace("""{ "kind": "button", "device": "stick", "button": 1 }""", """{ "kind": "computed", "source": "gear" }""");
		Edit(_Routes + "," + gear, WithGame, isApply: true);
		Assert.Empty(ProfileValidator.Validate(LoadedProfile.Load(Entry().Path), CustomTypes.All).Where(static problem => problem.Severity == ProblemSeverity.Error));
		var page = new Page(_Hub);
		if (!isWatch)
		{
			Assert.True(_Supervisor.SwitchToAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken));
			Assert.Empty(_Failures);
		}

		page.Subscribe("test", ["fromGame"]);
		Until(() => game.Opened == 1, "It was not opened.");
		page.Next("telemetry");

		Edit(_Halved + "," + gear, WithGame, isApply: !isWatch);
		if (!isWatch)
		{
			Assert.True(_Supervisor.ApplyAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken));
		}

		Until(() => game.Log.Count >= 3, "The old one was not closed.");
		Assert.Equal(["open 1", "open 2", "close 1"], game.Log);
		Assert.Empty(_Failures);

		string WithGame(string text) => text.Replace("\"curves\": {", $$"""
			"computed": { "gear": { "type": "test.gameButton", "settings": { "game": "{{name}}" } } }, "curves": {
			""");
	}

	[Fact]
	public void Apply_DoesNotWait_ForWhatAnExtensionCloses()
	{
		var (address, close) = (Guid.NewGuid().ToString(), new TaskCompletionSource());
		FakeServer.HoldClose(address, close.Task);
		var own = ButtonRoute.Replace("\"fire\"", "\"own\"").Replace("""{ "kind": "button", "device": "stick", "button": 1 }""", """{ "kind": "computed", "source": "server" }""");
		Edit(_Halved + "," + own, text => text.Replace("\"curves\": {", $$"""
			"computed": { "server": { "type": "test.serverOwn", "settings": { "address": "{{address}}" } } }, "curves": {
			"""), isApply: true);
		Assert.DoesNotContain(ProfileValidator.Validate(LoadedProfile.Load(Entry().Path), CustomTypes.All), static problem => problem.Severity == ProblemSeverity.Error);
		Assert.True(_Supervisor.SwitchToAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken));
		Assert.Empty(_Failures);
		var run = NextChild();
		run.Stick.SetAxisValue(Axis.X, 0.8);
		Until(() => Math.Abs(run.Output.GetAxisValue(Axis.X) - 0.4) < 1e-9, "The profile does not run.");
		Assert.Equal(["open 80"], FakeServer.Log(address));
		run.Plugged = static child => child.Stick.SetAxisValue(Axis.X, 0.8);

		Edit(_Routes, isApply: true);
		Assert.True(_Supervisor.ApplyAsync(Entry()).Wait(_Patience, TestContext.Current.CancellationToken));
		Until(() => Math.Abs(run.Output.GetAxisValue(Axis.X) - 0.8) < 1e-9, "The new state did not take over.");
		run.Stick.SetAxisValue(Axis.X, 0.2);
		Until(() => Math.Abs(run.Output.GetAxisValue(Axis.X) - 0.2) < 1e-9, "The new state stands still.");
		Assert.Equal(["open 80"], FakeServer.Log(address));

		// The process doesn't end before it is closed.
		var stopping = _Supervisor.StopAsync();
		Assert.False(run.WaitForExitAsync().Wait(50, TestContext.Current.CancellationToken));
		close.SetResult();
		stopping.Wait(_Patience, TestContext.Current.CancellationToken);
		Assert.Equal(["open 80", "close 80"], FakeServer.Log(address));
	}
}
