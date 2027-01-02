using SharpSticks.App;
using SharpSticks.InputSynthesis.Calls;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What is new in macros, in a profile: as a script and back, and the programs that only this PC can allow.</summary>
public sealed class MacroProfileTests : IDisposable
{
	private const string Tool = """{ "kind": "startProgram", "program": "C:\\Tools\\tool.exe", "arguments": "-x 1", "workingFolder": "C:\\Tools" }""";

	private readonly FakeDeviceManager _Fakes;
	private readonly FakeJoystickDevice _Stick;
	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks macros").FullName;
	private readonly FakeMacroHost _Host = new();

	public MacroProfileTests()
	{
		_Fakes = new() { MacroHost = _Host };
		_Stick = _Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddButtons(8).Build();
		_Fakes.AddOutputDevice().AddAxis(Axis.X).AddAxis(Axis.Y).AddAxis(Axis.Z).AddAxis(Axis.Rx).AddAxis(Axis.Ry).AddAxis(Axis.Rz).AddButtons(16).Build();
	}

	public void Dispose()
	{
		_Fakes.Dispose();
		Directory.Delete(_Home, recursive: true);
	}

	private static string Macro(string press, string more = "", string id = "m", int button = 1) =>
		$$"""{ "kind": "macro", "id": "{{id}}", "layer": "main", "source": { "kind": "button", "device": "stick", "button": {{button}} }, "onPress": [{{press}}]{{more}} }""";

	private static ImmutableArray<MacroActionDto> Through(string json, out MacroRouteDto route)
	{
		var script = ProfileScript.Export(Load(json), CustomKinds.Empty, "1.2.3");
		Assert.DoesNotContain("TODO", script.Text);
		var run = CompiledScript.Run(script.Text);
		var made = ProfileExporter.Export(new() { Name = run.Name, Routes = run.Routes, Layers = run.Layers, MainLayer = run.MainLayer, Defaults = run.Defaults }).Document;
		route = made.Routes!.Value.OfType<MacroRouteDto>().Single();
		return route.OnPress!.Value;
	}

	[Fact]
	public void EveryStep_ComesBackFromTheScript()
	{
		string json = Json(Macro(
			$$"""
			{ "kind": "waitHeld" }, { "kind": "waitForPress", "startOverAfterMs": 800 }, { "kind": "waitForRelease" }, { "kind": "moveAxis", "output": "vjoy", "axis": "y", "to": 0.5, "overMs": 300 },
			{ "kind": "playSound", "file": "gear down.wav", "volume": 0.4, "waitForEnd": true }, { "kind": "say", "text": "Gear \"down\"", "voice": "Anna", "speed": 1.5, "waitForEnd": true }, {{Tool}}, { "kind": "stopProfile" }
			""", """, "repeat": { "how": "times", "times": 3, "pauseMs": 40 }, "othersWait": true"""));
		var before = Load(json).Document.Routes!.Value.OfType<MacroRouteDto>().Single();
		var steps = Through(json, out var route);

		Assert.Equal((before.Repeat, before.OthersWait), (route.Repeat, route.OthersWait));
		Assert.Equal(before.OnPress!.Value.Where(static step => step is not MoveAxisDto), steps.Where(static step => step is not MoveAxisDto));
		Assert.Equal((Axis.Y, 0.5, 300.0), steps.OfType<MoveAxisDto>().Select(static move => (move.Axis, move.To, move.OverMs!.Value)).Single());
	}

	[Theory]
	[InlineData("whileHeld")]
	[InlineData("untilPressedAgain")]
	public void TheOtherWaysToRepeat_ComeBackToo(string how)
	{
		var json = Json(Macro("""{ "kind": "waitHeld", "settings": "slow" }, { "kind": "waitHeld" }""", $$""", "repeat": { "how": "{{how}}", "settings": "slow" }""")).Replace("\"curves\"", """ "namedSettings": { "slow": { "type": "macroTimes", "name": "Slow", "values": { "pauseMs": 900, "heldMs": 70 } } }, "curves" """);
		var steps = Through(json, out var route);
		Assert.Equal(how, route.Repeat!.How.ToString(), ignoreCase: true);
		Assert.NotNull(route.Repeat.Settings);
		Assert.Null(route.Repeat.PauseMs);
		// A step can hold its key for as long as named settings say.
		Assert.Equal([route.Repeat.Settings, null], steps.OfType<WaitHeldDto>().Select(static wait => wait.Settings));
		Assert.Equal(["slow", "slow", null], SharedSettingUses.Of(Load(json).Document, CustomKinds.Empty).Select(static use => use.Named).OrderDescending());
	}

	[Theory]
	[InlineData("waitForPress", "macro.next-press")]
	[InlineData("waitForRelease", "macro.release-wait")]
	public void AWaitForTheButton_IsOnlyForThePress(string kind, string code)
	{
		var json = Json(Macro("", $$""", "onRelease": [{ "kind": "{{kind}}" }]"""));
		var problem = Assert.Single(ProfileValidator.Validate(Load(json)), found => found.Code == code);
		Assert.Equal("routes[0].onRelease[0]", problem.Path);
	}

	[Fact]
	public void AStepThatHolds_NeedsSettingsOfMacros()
	{
		var json = Json(Macro("""{ "kind": "waitHeld", "settings": "nobodys" }"""));
		Assert.Contains(ProfileValidator.Validate(Load(json)), static problem => problem is { Code: "settings.unknown", Path: "routes[0].onPress[0].settings" });
	}

	private ProfileRuntime<FakeJoystickDevice, FakeOutputDevice> Build(string press, IProgramPermissions permissions, Action? stop = null, Action<string>? startProfile = null) => ProfileRuntime.Build(Load(Json(Macro(press))), _Fakes.InputDeviceFactory,
		_Fakes.OutputDeviceFactory, options: new() { Permissions = permissions, Stop = stop, StartProfile = startProfile });

	private void Press(ProfileRuntime<FakeJoystickDevice, FakeOutputDevice> runtime)
	{
		_Stick.PressButton(1);
		runtime.ProcessFrame();
		_Stick.ReleaseButton(1);
		runtime.ProcessFrame();
	}

	private static async Task UntilAsync(Func<bool> isDone)
	{
		for (var tries = 0; !isDone(); tries++)
		{
			Assert.True(tries < 1000, "It never was.");
			await Task.Delay(5);
		}
	}

	[Fact]
	public async Task AProgram_StartsOnlyOnceItIsAllowed_AndOnlyWithThisCommand()
	{
		var permissions = new ProgramPermissionStore(Path.Combine(_Home, "allowed.json"));
		var command = Assert.Single(ProgramPermission.In(Load(Json(Macro(Tool))).Document));
		using var runtime = Build(Tool, permissions);
		runtime.ProcessFrame();
		Press(runtime);
		await Task.Delay(50);
		Assert.Empty(_Host.Started);

		// What is close to it, and the same for another profile, is something else.
		permissions.Set(command with { Arguments = "-x 2", IsAllowed = true });
		permissions.Set(command with { Profile = "other", IsAllowed = true });
		permissions.Set(command with { IsAllowed = false });
		Press(runtime);
		await Task.Delay(50);
		Assert.Empty(_Host.Started);

		permissions.Set(command with { IsAllowed = true });
		Press(runtime);
		await UntilAsync(() => _Host.Started.Count == 1);
		Assert.Equal(("C:\\Tools\\tool.exe", "-x 1", "C:\\Tools"), _Host.Started.OfType<StartProgramCall>().Select(static call => (call.Program, call.Arguments, call.Folder)).Single());
	}

	[Fact]
	public async Task PermissionsThatCannotBeRead_AllowNothing()
	{
		var path = Path.Combine(_Home, "allowed.json");
		File.WriteAllText(path, "{ broken");
		using var runtime = Build(Tool, new ProgramPermissionFile(path));
		runtime.ProcessFrame();
		Press(runtime);
		await Task.Delay(50);
		Assert.Empty(_Host.Started);
	}

	[Fact]
	public async Task StoppingAndStarting_IsUpToWhoRunsTheProfile()
	{
		var (stops, started) = (0, (string?)null);
		using var runtime = Build("""{ "kind": "startProfile", "profile": "landing" }, { "kind": "stopProfile" }""", new ProgramPermissionFile(Path.Combine(_Home, "allowed.json")), () => stops++, id => started = id);
		runtime.ProcessFrame();
		Press(runtime);
		await UntilAsync(() => stops == 1 && started is not null);
		Assert.Equal("landing", started);
		Assert.Empty(_Host.Started);
	}

	/// <summary>"Say its name when it starts" is a step without a text, so the name has to come from the mode, also when that has none of its own.</summary>
	[Theory]
	[InlineData(""" "name": "Landing", """, "Landing")]
	[InlineData("", "gear")]
	public void AMode_SaysItsName_WhenItStarts(string name, string said)
	{
		var json = Json(Macro("""{ "kind": "waitHeld" }"""), $$"""{ "id": "gear", {{name}} "onActivated": [{ "kind": "say" }] }""",
			"""{ "kind": "cycle", "id": "to-gear", "source": { "kind": "button", "device": "stick", "button": 1 }, "layers": ["gear"] }""");
		using var runtime = ProfileRuntime.Build(Load(json), _Fakes.InputDeviceFactory, _Fakes.OutputDeviceFactory);
		runtime.ProcessFrame();
		Assert.Empty(_Host.Started);
		Press(runtime);
		Assert.Equal(said, Assert.Single(_Host.Started.OfType<SpeakCall>()).Text);
	}

	[Fact]
	public void ATerminal_ShowsTheWholeCommand_AndTakesOnlyAYes()
	{
		var permissions = new ProgramPermissionStore(Path.Combine(_Home, "allowed.json"));
		var profile = Load(Json(Macro(Tool))).Document;
		var output = new StringWriter();
		Assert.False(ProgramRequests.Ask(permissions, ProgramRequests.Open(permissions, profile), false, new StringReader("\n"), output));
		Assert.Contains("C:\\Tools\\tool.exe -x 1", output.ToString(), StringComparison.Ordinal);
		Assert.Single(ProgramRequests.Open(permissions, profile));
		Assert.True(ProgramRequests.Ask(permissions, ProgramRequests.Open(permissions, profile), false, new StringReader("y\n"), output));
		Assert.Empty(ProgramRequests.Open(permissions, profile));
	}

	private static readonly byte[] _Wav = [.."RIFF"u8, 1, 2, 3, 4, .."WAVE"u8, 5, 6, 7, 8];

	[Fact]
	public void ASound_KeepsItsName_AndAnotherOneGetsANumber()
	{
		var sounds = new SoundFiles(_Home);
		Assert.Equal("Gear down.wav", sounds.Save(@"C:\somewhere\Gear down.mp3", _Wav).Name);
		Assert.Equal("Gear down.wav", sounds.Save("Gear down.wav", _Wav).Name);
		Assert.Equal("Gear down 2.wav", sounds.Save("Gear down.wav", [.._Wav, 9]).Name);
		Assert.Equal("sound NUL.wav", sounds.Save("NUL.wav", [.._Wav, 9, 9]).Name);
		Assert.Null(sounds.Save("x.wav", "MZ not a sound at all"u8).Name);
		Assert.Null(sounds.Save("x.wav", new byte[ProfileSounds.MaxBytes + 1]).Name);
		Assert.Null(sounds.Find("../profiles.json"));
		Assert.Equal(["Gear down 2.wav", "Gear down.wav", "sound NUL.wav"], sounds.List().Order(StringComparer.Ordinal));
	}

	[Fact]
	public void TheFileOfAProfile_TakesItsSoundsAlong()
	{
		var text = Json(Macro("""{ "kind": "playSound", "file": "a.wav" }, { "kind": "playSound", "file": "b.wav" }"""));
		var file = ProfileExport.Write(text, new Dictionary<string, byte[]>(), new Dictionary<string, byte[]> { ["a.wav"] = _Wav, ["stranger.wav"] = _Wav });
		var read = ProfileExport.Read(file);
		Assert.Equal(["a.wav"], read.Sounds.Keys);
		Assert.Equal(_Wav, read.Sounds["a.wav"]);

		// Another sound has each name here already.
		var renamed = ProfileSounds.Rename(read.Text, new Dictionary<string, string> { ["a.wav"] = "b.wav", ["b.wav"] = "a.wav" });
		Assert.Equal(["b.wav", "a.wav"], ProfileSounds.Of(ProfileJson.Parse(renamed)));
	}
}
