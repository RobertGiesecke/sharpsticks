using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>User code that misbehaves when a button is pressed.</summary>
[DeriveConfig("test.moody")]
public sealed record Moody : IAxisModifier
{
	public double Offset { get; init; }

	/// <summary>Refused by the code, not by its description.</summary>
	public bool Refuse { get; init; }

	public IButtonSource? Throw { get; init; }
	public IButtonSource? Hang { get; init; }
	public IButtonSource? Talk { get; init; }

	/// <summary>The real program redirects the console of its process. Here, each program is a thread, and others run at the same time.</summary>
	public static TextWriter Console
	{
		get => _Console.Value ?? TextWriter.Null;
		set => _Console.Value = value;
	}

	private static readonly AsyncLocal<TextWriter?> _Console = new();

	public void FillDevices(ICollection<int> deviceIds)
	{
		Throw?.FillDevices(deviceIds);
		Hang?.FillDevices(deviceIds);
		Talk?.FillDevices(deviceIds);
	}

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice
	{
		if (Refuse)
		{
			throw new InvalidOperationException("Not like this");
		}

		return new Runtime(Offset, Get(Throw), Get(Hang), Get(Talk));

		ButtonSourceSlot? Get(IButtonSource? source) => source is null ? null : context.RegisterButtonSource(source);
	}

	/// <summary>Adds a hundredth for each step it has done.</summary>
	private sealed record Runtime(double Offset, ButtonSourceSlot? Fails, ButtonSourceSlot? Hangs, ButtonSourceSlot? Talks)
		: StatefulRuntimeInputModifier<double, int>, IRuntimeAxisModifier
	{
		protected override double Apply(double input, InputFrame frame, ref int steps, ApplyMode applyMode)
		{
			if (Talks is { } talks && frame.IsButtonPressed(talks))
			{
				Console.WriteLine($"step {steps}");
				Console.Write("no end");
			}

			if (Fails is { } fails && frame.IsButtonPressed(fails))
			{
				throw new InvalidOperationException("Too much");
			}

			if (Hangs is { } hangs && frame.IsButtonPressed(hangs))
			{
				Thread.Sleep(Timeout.Infinite);
			}

			steps++;
			return input + Offset + steps / 100.0;
		}
	}
}

/// <summary>Modifiers that the editor keeps open.</summary>
public sealed class CustomBuildInstanceTests : CustomBuildTestBase
{
	private const string Buttons =
		""" "throw": { "kind": "button", "device": "stick", "button": 1 }, "hang": { "kind": "button", "device": "stick", "button": 2 }, "talk": { "kind": "button", "device": "stick", "button": 3 } """;

	private static string MoodyModifier(string values = Buttons) => $$"""{ "kind": "custom", "type": "test.moody", "values": { {{values}} } }""";

	private static long Open(EditorSession session, string modifier)
	{
		var reply = Ask(session, $$"""{ "type": "modifier.open", "id": 20, "profile": "test", "modifier": {{modifier}} }""");
		Assert.True(reply.GetProperty("type").GetString() == "reply", reply.GetRawText());
		return reply.GetProperty("instance").GetInt64();
	}

	private static JsonElement Step(EditorSession session, long instance, string inputs = "") =>
		Ask(session, $$"""{ "type": "modifier.step", "id": 21, "instance": {{instance}}, "elapsedMs": 4, "inputs": { {{inputs}} } }""");

	private static double Output(JsonElement reply)
	{
		Assert.True(reply.GetProperty("type").GetString() == "reply", reply.GetRawText());
		return Math.Round(reply.GetProperty("output").GetDouble(), 6);
	}

	private static double[] Sweep(EditorSession session, long instance) =>
	[
		..Ask(session, $$"""{ "type": "modifier.sweep", "id": 22, "instance": {{instance}}, "sweep": { "from": 0, "to": 1, "points": 2 } }""")
			.GetProperty("outputs").EnumerateArray().Select(static value => Math.Round(value.GetDouble(), 6)),
	];

	private static JsonElement Next(BlockingCollection<string> events, string type)
	{
		while (events.TryTake(out var text, _Patience))
		{
			if (Parse(text) is var message && message.GetProperty("type").GetString() == type)
			{
				return message;
			}
		}

		throw new TimeoutException($"There was no {type}.");
	}

	[Fact]
	public void AnOpenModifier_KeepsItsStateBetweenRequests()
	{
		CreateGlobal();
		using var session = Session();
		var instance = Open(session, MoodyModifier());

		Assert.Equal(0.01, Output(Step(session, instance)));
		Assert.Equal(0.52, Output(Step(session, instance, """ "value": 0.5 """)));
		// What the next step would give, as often as it is asked.
		Assert.Equal([0.03, 1.03], Sweep(session, instance));
		Assert.Equal([0.03, 1.03], Sweep(session, instance));
		Assert.Equal(0.53, Output(Step(session, instance)));

		var set = Ask(session, $$"""{ "type": "modifier.set", "id": 23, "instance": {{instance}}, "profile": "test", "modifier": {{MoodyModifier(""" "offset": 0.1 """)}} }""");
		Assert.Equal(("kept", false), (set.GetProperty("state").GetString(), set.GetProperty("failed").GetBoolean()));
		Assert.Equal(0.64, Output(Step(session, instance)));

		// Settings with errors change nothing.
		var refused = Ask(session, $$"""{ "type": "modifier.set", "id": 23, "instance": {{instance}}, "profile": "test", "modifier": {{MoodyModifier(""" "offset": "x" """)}} }""");
		Assert.Equal("value.type", Code(refused));
		Assert.Equal(0.65, Output(Step(session, instance)));

		// A built-in one takes its place, and then a custom one again.
		set = Ask(session, $$"""{ "type": "modifier.set", "id": 23, "instance": {{instance}}, "profile": "test", "modifier": { "kind": "curve", "max": 0.5 } }""");
		Assert.Equal("lost", set.GetProperty("state").GetString());
		Assert.Equal(0.5, Output(Step(session, instance, """ "value": 1 """)));
		set = Ask(session, $$"""{ "type": "modifier.set", "id": 23, "instance": {{instance}}, "profile": "test", "modifier": {{MoodyModifier()}} }""");
		Assert.Equal("lost", set.GetProperty("state").GetString());
		Assert.Equal(0.01, Output(Step(session, instance)));
		Assert.Equal("input.unknown", Code(Step(session, instance, """ "settings": { "offset": 1 } """)));

		// By its place in the profile.
		var document = Json(AxisRoute(extra: $", \"modifier\": {MoodyModifier()}"));
		var byPath = Ask(session, $$"""{ "type": "modifier.open", "id": 20, "profile": "test", "document": {{document}}, "modifier": "routes[0].modifier" }""");
		Assert.NotEqual(instance, byPath.GetProperty("instance").GetInt64());
	}

	private static JsonElement Good(JsonElement reply)
	{
		Assert.True(reply.GetProperty("type").GetString() == "reply", reply.GetRawText());
		return reply;
	}

	[Fact]
	public void AComputedInput_IsKeptToo()
	{
		CreateGlobal();
		var events = new BlockingCollection<string>();
		using var session = Session(events);
		const string source = """{ "type": "test.buttonAxis", "settings": { "left": { "kind": "button", "device": "stick", "button": 1 }, "right": { "kind": "button", "device": "stick", "button": 2 }, "rampMs": 100 } }""";
		var document = Json(AxisRoute()).Replace("\"curves\": {", $"\"computed\": {{ \"my.axis\": {source} }}, \"curves\": {{");
		var opened = Good(Ask(session, $$"""{ "type": "source.open", "id": 40, "profile": "test", "document": {{document}}, "source": "computed.my.axis" }"""));
		var instance = opened.GetProperty("instance").GetInt64();
		Assert.Equal((true, false), (opened.GetProperty("continuous").GetBoolean(), opened.GetProperty("failed").GetBoolean()));

		Assert.Equal(0.25, Output(Move(""" "right": true """)));
		Assert.Equal(0.5, Output(Move("")));
		Assert.False(Move("").TryGetProperty("blend", out _));
		Assert.Equal("input.unknown", Code(Move(""" "up": true """)));

		// The number belongs to a computed input, and not to a modifier.
		Assert.Equal("modifier.unknown", Code(Step(session, instance)));
		Assert.Equal("source.unknown", Code(Ask(session, $$"""{ "type": "source.step", "id": 41, "instance": {{instance + 1}} }""")));

		// One of the library takes its place.
		var set = Good(Ask(session, $$"""
			{ "type": "source.set", "id": 42, "instance": {{instance}}, "profile": "test",
			  "source": { "type": "buttonState", "settings": { "button": { "kind": "button", "device": "stick", "button": 1 }, "how": "held" } } }
			"""));
		Assert.Equal("lost", set.GetProperty("state").GetString());
		Assert.Equal(1, Output(Move(""" "button": true """)));
		Good(Ask(session, $$"""{ "type": "source.close", "id": 43, "instance": {{instance}} }"""));
		Assert.Equal("source.unknown", Code(Move("")));

		JsonElement Move(string settings) =>
			Ask(session, $$"""{ "type": "source.step", "id": 41, "instance": {{instance}}, "elapsedMs": 25, "inputs": { "settings": { {{settings}} } } }""");
	}

	[Fact]
	public void AMacroStep_IsKeptToo_AndCanFail()
	{
		CreateGlobal();
		var events = new BlockingCollection<string>();
		using var session = Session(events);
		var burst = Open("""{ "kind": "custom", "type": "test.burst", "values": { "button": { "kind": "outputButton", "output": "vjoy", "button": 3 }, "along": "A" } }""");
		var step = Run(burst, true);
		Assert.Equal((true, JsonValueKind.Null), (step.GetProperty("running").GetBoolean(), step.GetProperty("waitMs").ValueKind));
		Assert.Equal("""[{"kind":"pressKey","key":"A"},{"kind":"releaseKey","key":"A"},{"kind":"press","output":"vjoy","button":3}]""", Text(step.GetProperty("sent")));
		Assert.Equal("[]", Text(Run(burst, false).GetProperty("sent")));

		var once = Open("""{ "kind": "custom", "type": "test.onlyOnce", "values": { } }""");
		Assert.False(Run(once, true).GetProperty("running").GetBoolean());
		Assert.Equal("modifier.failed", Code(Run(once, true)));
		var failed = Run(once, true);
		Assert.Equal(("modifier.failed", "The step was stopped by an error: Not again"), (Code(failed), failed.GetProperty("message").GetString()));
		var told = Next(events, "modifier.failed");
		Assert.Equal((once, "test.onlyOnce", "Not again"),
			(told.GetProperty("instance").GetInt64(), told.GetProperty("modifier").GetString(), told.GetProperty("message").GetString()));
		Assert.True(Run(burst, false).GetProperty("running").GetBoolean());

		// Loading the code again makes both again.
		var reloaded = Good(Ask(session, """{ "type": "custom.reload", "id": 30, "profile": "test" }"""));
		Assert.Equal([burst, once], reloaded.GetProperty("instances").EnumerateArray().Select(static entry => entry.GetProperty("instance").GetInt64()).Order());
		Assert.False(Run(burst, false).GetProperty("running").GetBoolean());
		Good(Run(once, true));

		long Open(string action) =>
			Good(Ask(session, $$"""{ "type": "action.open", "id": 50, "profile": "test", "action": {{action}} }""")).GetProperty("instance").GetInt64();

		JsonElement Run(long instance, bool isStart) =>
			Ask(session, $$"""{ "type": "action.step", "id": 51, "instance": {{instance}}, "elapsedMs": 4, "run": {{(isStart ? "true" : "false")}} }""");

		static string Text(JsonElement json) => JsonSerializer.Serialize(json);
	}

	[Fact]
	public void AnInstance_BelongsToItsPage()
	{
		CreateGlobal();
		using var session = Session();
		var other = Session();
		var instance = Open(session, MoodyModifier());
		Assert.Equal("modifier.unknown", Code(Step(other, instance)));

		var others = Open(other, MoodyModifier());
		Step(other, others);
		Assert.Equal(0.01, Output(Step(session, instance)));

		// It goes with its page.
		other.Dispose();
		Assert.Equal(0.02, Output(Step(session, instance)));
		Ask(session, $$"""{ "type": "modifier.close", "id": 24, "instance": {{instance}} }""");
		Assert.Equal("modifier.unknown", Code(Step(session, instance)));

		for (var count = 0; count < 64; count++)
		{
			Open(session, """{ "kind": "curve" }""");
		}

		Assert.Equal("modifier.many", Code(Ask(session, """{ "type": "modifier.open", "id": 20, "profile": "test", "modifier": { "kind": "curve" } }""")));
	}

	[Fact]
	public void AnException_StopsOnlyThatInstance()
	{
		CreateGlobal();
		var events = new BlockingCollection<string>();
		using var session = Session(events);
		var bad = Open(session, MoodyModifier());
		var good = Open(session, MoodyModifier());
		Step(session, good);

		Assert.Equal("modifier.failed", Code(Step(session, bad, """ "settings": { "throw": true } """)));
		var failed = Next(events, "modifier.failed");
		Assert.Equal((bad, "test.moody", "modifier.failed", "System.InvalidOperationException", "Too much"),
			(failed.GetProperty("instance").GetInt64(), failed.GetProperty("modifier").GetString(), failed.GetProperty("code").GetString(),
				failed.GetProperty("exception").GetString(), failed.GetProperty("message").GetString()));
		// This class isn't in the folder of the user's code.
		Assert.Equal(JsonValueKind.Null, failed.GetProperty("file").ValueKind);
		Assert.Equal("modifier.failed", Code(Step(session, bad)));
		Assert.Equal(0.02, Output(Step(session, good)));

		// Other settings make it again, with every input at rest.
		var set = Ask(session, $$"""{ "type": "modifier.set", "id": 23, "instance": {{bad}}, "profile": "test", "modifier": {{MoodyModifier()}} }""");
		Assert.Equal(("lost", false), (set.GetProperty("state").GetString(), set.GetProperty("failed").GetBoolean()));
		Assert.Equal(0.01, Output(Step(session, bad)));

		// One that throws while it is made is there too, and can be repaired.
		var opened = Ask(session, $$"""{ "type": "modifier.open", "id": 20, "profile": "test", "modifier": {{MoodyModifier(""" "refuse": true """)}} }""");
		if (opened.GetProperty("type").GetString() == "reply")
		{
			Assert.True(opened.GetProperty("failed").GetBoolean());
			Assert.Equal("Not like this", Next(events, "modifier.failed").GetProperty("message").GetString());
		}
		else
		{
			// The compiler has made a problem of it, which names the setting.
			Assert.Contains("Not like this", opened.GetProperty("message").GetString());
		}
	}

	/// <summary>Each page counts what it opens and what it asks from 1 on, and the program answers both.</summary>
	[Fact]
	public async Task TwoPagesWithTheSameNumbers_GetTheirOwnAnswers()
	{
		CreateGlobal();
		using var first = Session();
		using var second = Session();
		var instance = Open(first, MoodyModifier(""" "offset": 0.1 """));
		var proxies = _Proxies;
		Assert.Equal(instance, Open(second, MoodyModifier(""" "offset": 0.5 """)));
		Assert.Equal(proxies, _Proxies);

		await Task.WhenAll(StepAll(first, 0.1), StepAll(second, 0.5)).WaitAsync(_Patience);

		Task StepAll(EditorSession session, double offset) => Task.Run(() =>
		{
			for (var step = 1; step <= 200; step++)
			{
				Assert.Equal(Math.Round(offset + step / 100.0, 6), Output(Step(session, instance, """ "value": 0 """)));
			}
		});
	}

	/// <summary>Whoever connects can send any bytes.</summary>
	[Fact]
	public void SomethingElse_IsNotPassedOn()
	{
		CreateGlobal();
		using var session = Session();
		var instance = Open(session, MoodyModifier());
		var step = PartMessage.Step(new(PartMessageKind.Step, SimulatedKind.Modifier, (uint)instance, 5), new(), 4, []);

		Assert.False(session.HandlePart([]));
		Assert.False(session.HandlePart(step.AsSpan(0, PartHeader.Size - 1)));
		Assert.False(session.HandlePart([(byte)PartMessageKind.Stepped, ..step[1..]]));
		Assert.False(session.HandlePart([2, ..step[1..]]));
		Assert.True(session.HandlePart(step));
		using var stranger = new EditorSession(new ProfileStore(new ProfileCatalog(ProfileFolder), static () => null), "secret", null) { Parts = new PartText() };
		Assert.False(stranger.HandlePart(step));
	}

	[Fact]
	public void TheFirstPlaceInTheUsersCode_IsNamed()
	{
		CreateGlobal();
		var root = Path.GetFullPath(CustomRoot);
		ImmutableArray<HostFrame> frames =
		[
			new() { File = Path.Combine(Path.GetTempPath(), "library", "RouteContext.cs"), Line = 5 },
			new() { File = Path.Combine(root, "globals", "Extensions", "obj", "Generated.cs"), Line = 6 },
			new() { File = Path.Combine(root, "globals", "Extensions", "MouseAssist.cs"), Line = 52 },
			new() { File = Path.Combine(root, "globals", "Extensions", "Smooth.cs"), Line = 7 },
		];
		_StartProxy = () => new FakeProxy { Frames = frames };
		var events = new BlockingCollection<string>();
		using var session = Session(events);
		var instance = Open(session, MoodyModifier());

		Step(session, instance);

		var failed = Next(events, "modifier.failed");
		Assert.Equal(("globals/Extensions/MouseAssist.cs", 52), (failed.GetProperty("file").GetString(), failed.GetProperty("line").GetInt32()));
	}

	[Fact]
	public async Task ACrash_StopsAllInstances()
	{
		CreateGlobal();
		InProcessProxy? running = null;
		_StartProxy = () => running = new(static () => CustomTypes.All);
		var events = new BlockingCollection<string>();
		using var session = Session(events);
		var first = Open(session, MoodyModifier());
		var second = Open(session, MoodyModifier());
		var here = Open(session, """{ "kind": "curve" }""");
		var proxies = _Proxies;

		running!.Kill();

		Assert.Equal(["custom.crashed", "custom.crashed"], new[] { Next(events, "modifier.failed"), Next(events, "modifier.failed") }.Select(Code));
		Assert.Equal("custom.crashed", Code(Step(session, first)));
		Assert.Equal("custom.crashed", Code(Step(session, second)));
		Assert.Equal(0, Output(Step(session, here)));
		// Nobody has started it again so far, but it can be used at once.
		Assert.Equal(proxies, _Proxies);
		Assert.Empty(await _Builds.ValidateAsync(_Profile, CancellationToken.None).WaitAsync(_Patience));
		Assert.Equal(0.01, Output(Step(session, Open(session, MoodyModifier()))));
	}

	[Fact]
	public async Task AReload_MakesTheInstancesAgain()
	{
		var file = Path.Combine(CreateGlobal(), "Extensions", "Chord.cs");
		var events = new BlockingCollection<string>();
		using var session = Session(events);
		var otherEvents = new BlockingCollection<string>();
		using var other = Session(otherEvents);
		Ask(session, KindsGet);
		Ask(other, KindsGet);
		await _Builds.BuildAsync(_Profile, CancellationToken.None).WaitAsync(_Patience);
		var instance = Open(session, MoodyModifier());
		var others = Open(other, MoodyModifier());
		var here = Open(session, """{ "kind": "curve" }""");
		Step(session, instance);
		Step(other, others);

		// A saved file is built, and nothing else happens.
		File.AppendAllText(file, "// changed");
		JsonElement built;
		do
		{
			built = NextBuild(events);
		} while (!built.GetProperty("stale").GetBoolean());

		Assert.Equal(("ok", "ready"), (built.GetProperty("state").GetString(), built.GetProperty("newer").GetString()));
		Assert.NotEqual(built.GetProperty("loaded").GetProperty("id").GetString(), built.GetProperty("built").GetProperty("id").GetString());
		Assert.Equal(0.02, Output(Step(session, instance)));

		var reloaded = Ask(session, """{ "type": "custom.reload", "id": 30, "profile": "test" }""");
		Assert.False(reloaded.GetProperty("stale").GetBoolean());
		Assert.Equal(built.GetProperty("built").GetProperty("id").GetString(), reloaded.GetProperty("loaded").GetProperty("id").GetString());
		var entry = Assert.Single(reloaded.GetProperty("instances").EnumerateArray());
		Assert.Equal((instance, "lost", false), (entry.GetProperty("instance").GetInt64(), entry.GetProperty("state").GetString(), entry.GetProperty("failed").GetBoolean()));
		Assert.Equal(0.01, Output(Step(session, instance)));
		Assert.Equal(0.01, Output(Step(other, others)));
		Assert.Equal(0, Output(Step(session, here)));
		JsonElement heard;
		do
		{
			heard = NextBuild(otherEvents);
		} while (heard.GetProperty("loaded") is not { ValueKind: JsonValueKind.Object } version || version.GetProperty("id").GetString() != built.GetProperty("built").GetProperty("id").GetString());

		// Code that doesn't build isn't loaded, and what was made stays as it is.
		_Sdk.Error = $"{file}(3,4): error CS1002: ; expected [x.csproj]";
		File.AppendAllText(file, "broken");
		Assert.Equal(CustomBuildReport.FailedCode, Code(Ask(session, """{ "type": "custom.reload", "id": 30, "profile": "test" }""")));
		Assert.Equal(0.02, Output(Step(session, instance)));
	}

	/// <summary>Two windows show two branches of a profile that follow the same version.</summary>
	[Fact]
	public async Task AReload_LeavesTheOtherBranchAlone()
	{
		var folder = _Custom.Create(OwnId).Folder;
		var profile = With(Follows("1.0.0-debug.1"));
		await Built(profile);
		var prepared = ModifierSimulator.Prepare(profile, ((AxisRouteDto)profile.Document.Routes!.Value[0]).Modifier!);
		var here = await OpenedAsync("here");
		var other = await OpenedAsync("other");
		var none = await OpenedAsync(null);
		Edit(folder);
		await Newest();

		var state = await _Builds.ReloadAsync(profile, CancellationToken.None, "here").WaitAsync(_Patience);

		Assert.Equal("1.0.0-debug.2", Loaded(state));
		Assert.Equal((1, 0, 1), (here.Reloads, other.Reloads, none.Reloads));
		// It still works, with the code that its branch has.
		await other.StepAsync(new() { Value = 0.2 }, 4, CancellationToken.None).WaitAsync(_Patience);
		await _Builds.ReloadAsync(profile, CancellationToken.None, "other").WaitAsync(_Patience);
		Assert.Equal((1, 1, 1), (here.Reloads, other.Reloads, none.Reloads));

		Task<IOpenModifier> OpenedAsync(string? branch) =>
			_Builds.OpenAsync(prepared, ModifierListener.None with { Branch = branch }, CancellationToken.None).WaitAsync(_Patience);
	}

	[Fact]
	public async Task ANewProgramThatDoesNotStart_ChangesNothing()
	{
		CreateGlobal();
		using var session = Session();
		await _Builds.BuildAsync(_Profile, CancellationToken.None).WaitAsync(_Patience);
		var instance = Open(session, MoodyModifier());
		Step(session, instance);
		_StartProxy = static () => throw new InvalidOperationException("No memory");

		Assert.Equal("custom.crashed", Code(Ask(session, """{ "type": "custom.reload", "id": 30, "profile": "test" }""")));
		Assert.Equal(0.02, Output(Step(session, instance)));
	}

	[Fact]
	public void WhatTheCodeWrites_ReachesItsPage()
	{
		CreateGlobal();
		var events = new BlockingCollection<string>();
		using var session = Session(events);
		var otherEvents = new BlockingCollection<string>();
		using var other = Session(otherEvents);
		var instance = Open(session, MoodyModifier());

		Step(session, instance, """ "settings": { "talk": true } """);

		var output = Next(events, "custom.output");
		Assert.Equal(("test", 0), (output.GetProperty("profile").GetString(), output.GetProperty("dropped").GetInt32()));
		var lines = output.GetProperty("lines").EnumerateArray().ToArray();
		Assert.Equal(["step 0", "no end"], lines.Select(static line => line.GetProperty("text").GetString()));
		Assert.Equal((instance, "test.moody"), (lines[0].GetProperty("instance").GetInt64(), lines[0].GetProperty("modifier").GetString()));
		Thread.Sleep(400);
		Assert.DoesNotContain(otherEvents, static text => text.Contains("custom.output"));
	}

	[Fact]
	public async Task AProgram_StaysWhileSomethingIsOpenInIt()
	{
		var clock = new ManualTimers();
		var isNeeded = true;
		var started = 0;
		using var proxy = new HostProxy(() =>
		{
			started++;
			return new InProcessProxy(static () => CustomTypes.All);
		}) { IdleTimeout = FromMinutes(2), IsNeeded = () => isNeeded, Clock = clock };
		var question = new HostRequest { Type = HostRequest.Kinds };
		await proxy.AskAsync(question, CancellationToken.None);
		clock.Pass(FromMinutes(2));
		clock.Pass(FromMinutes(2));
		await proxy.AskAsync(question, CancellationToken.None);
		Assert.Equal(1, started);

		isNeeded = false;
		clock.Pass(FromMinutes(2));
		await proxy.AskAsync(question, CancellationToken.None);
		Assert.Equal(2, started);
	}

	[Fact]
	public async Task CodeThatHangs_EndsTheProgram()
	{
		var clock = new ManualTimers();
		var crashes = new BlockingCollection<ProfileProblem>();
		using var proxy = new HostProxy(static () => new InProcessProxy(static () => CustomTypes.All))
		{
			AnswerTimeout = FromSeconds(2), Clock = clock, Crashed = crashes.Add,
		};
		var prepared = ModifierSimulator.Prepare(_Profile, JsonSerializer.Deserialize(MoodyModifier(), ProfileJsonContext.Default.ModifierDto)!);
		await proxy.AskAsync(new() { Type = HostRequest.Open, Instance = 1, Document = HostRequest.ToElement(prepared) }, CancellationToken.None);

		var hangs = new SimulatedInputs { Settings = ImmutableSortedDictionary<string, double>.Empty.Add("hang", 1) };
		var hanging = Step();
		await PassUntilOver(clock, hanging);

		Assert.Equal("custom.timeout", (await Fails(hanging)).Problems[0].Code);
		// Whoever has something open in it is told by this.
		Assert.True(crashes.TryTake(out var crash));
		Assert.Equal("custom.timeout", crash.Code);

		// A question that comes later gets the same reason. A new program would say that its code failed.
		Assert.Equal("custom.timeout", (await Fails(Step())).Problems[0].Code);

		Task<SimulatedStep> Step() => new Passed(proxy, 1, prepared).StepAsync(hangs, 4, CancellationToken.None);
	}

	/// <summary>Something open in a program, without the builds around it.</summary>
	private sealed class Passed(HostProxy proxy, long instance, LoadedProfile prepared) : IOpenModifier
	{
		public bool IsContinuous => false;
		public ModifierFailure? Failure => null;
		public int Reloads => 0;
		public ImmutableArray<string> Inputs => SimulatedPart.InputsOf(prepared);

		public void Pass(ReadOnlySpan<byte> question, IPartAsker asker)
		{
			try
			{
				proxy.Pass(instance, question, asker);
			}
			catch (ProfileException exception)
			{
				asker.Refused(0, exception);
			}
		}

		public Task<SimulatedState> SetAsync(LoadedProfile other, CancellationToken cancellation) => throw new NotSupportedException();
		public void Close() => throw new NotSupportedException();
	}

	/// <summary>The time is over, and the answer comes before anybody does something about it.</summary>
	[Fact]
	public async Task AnAnswerAtTheLastMoment_KeepsTheProgram()
	{
		var started = 0;
		var clock = new ManualTimers();
		using var isLate = new ManualResetEventSlim();
		InProcessProxy? program = null;
		using var proxy = new HostProxy(() =>
		{
			started++;
			return program = new(() =>
			{
				isLate.Wait(_Patience);
				return CustomTypes.All;
			});
		}) { AnswerTimeout = FromSeconds(1), Clock = clock };
		var prepared = ModifierSimulator.Prepare(_Profile, JsonSerializer.Deserialize(MoodyModifier(), ProfileJsonContext.Default.ModifierDto)!);

		var opened = proxy.AskAsync(new() { Type = HostRequest.Open, Instance = 1, Document = HostRequest.ToElement(prepared) }, CancellationToken.None);
		// The program has said that it is ready. So the next one to look at the clock is the one who waits for the answer.
		NextLine();
		NextLine();
		clock.OnLook = () =>
		{
			clock.OnLook = null;
			isLate.Set();
			NextLine();
		};
		clock.Pass(FromSeconds(1));
		await opened.WaitAsync(_Patience);
		Assert.True(isLate.IsSet);
		var step = await new Passed(proxy, 1, prepared).StepAsync(new(), 4, CancellationToken.None).WaitAsync(_Patience);
		Assert.Equal((0.01, 1), (step.Output, started));

		void NextLine() => Assert.True(program!.Asked.Wait(_Patience));
	}

	[Fact]
	public void APlaceInTheCode_IsOpened()
	{
		var started = new List<string>();
		var custom = new CustomCode(CustomRoot, Version, static () => [new() { Id = "vscode", Name = "VS Code", Path = "code-path" }],
			(_, folder) => started.Add(folder), (_, arguments) => started.AddRange(arguments));
		var folder = custom.Create(GlobalId).Folder;
		var file = Path.GetFullPath(Path.Combine(folder, "Extensions", "MouseAssist.cs"));

		custom.Open(folder, "vscode", new() { File = "globals.extensions/Extensions/MouseAssist.cs", Line = 52 });
		Assert.Equal([folder, "-g", $"{file}:52"], started);

		// Only what is in this solution.
		File.WriteAllText(Path.Combine(CustomRoot, "other.cs"), string.Empty);
		foreach (var other in new[] { "globals.extensions/../other.cs", "globals.extensions/Extensions/Missing.cs", Path.GetFullPath(Path.Combine(CustomRoot, "other.cs")) })
		{
			Assert.Equal("custom.file", Assert.Throws<ProfileException>(() => custom.Open(folder, "vscode", new() { File = other })).Problems[0].Code);
		}

		Assert.Equal(3, started.Count);
	}

	[Fact]
	public async Task ACancelledQuestion_DoesNotHoldUpTheNextOne()
	{
		using var proxy = new HostProxy(static () => new InProcessProxy(static () => CustomTypes.All));
		var prepared = ModifierSimulator.Prepare(_Profile, JsonSerializer.Deserialize(MoodyModifier(), ProfileJsonContext.Default.ModifierDto)!);
		await proxy.AskAsync(new() { Type = HostRequest.Open, Instance = 1, Document = HostRequest.ToElement(prepared) }, CancellationToken.None);
		using var cancellation = new CancellationTokenSource();
		var given = proxy.AskAsync(new() { Type = HostRequest.Set, Instance = 1, Document = HostRequest.ToElement(prepared) }, cancellation.Token);
		cancellation.Cancel();
		try
		{
			await given;
		}
		catch (OperationCanceledException)
		{
			// Or it was quicker.
		}

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => proxy.AskAsync(new() { Type = HostRequest.Kinds }, cancellation.Token));
		Assert.NotNull((await proxy.AskAsync(new() { Type = HostRequest.Kinds }, CancellationToken.None).WaitAsync(_Patience)).Kinds);
	}

	/// <summary>Native code of the user can write to the pipe without asking anybody.</summary>
	[Fact]
	public async Task TextBetweenTheAnswers_IsShown()
	{
		var said = new BlockingCollection<string>();
		FakeProxy? program = null;
		using var proxy = new HostProxy(() => program = new()) { Told = message => said.Add(message.Text!) };
		var question = new HostRequest { Type = HostRequest.Validate };
		await proxy.AskAsync(question, CancellationToken.None).WaitAsync(_Patience);

		program!.Say("one\r\nzwei ü\nno end"u8);
		await proxy.AskAsync(question, CancellationToken.None).WaitAsync(_Patience);

		Assert.Equal(["one", "zwei ü", "no end"], Enumerable.Range(0, 3).Select(_ => said.TryTake(out var line, _Patience) ? line : null));
	}
}
