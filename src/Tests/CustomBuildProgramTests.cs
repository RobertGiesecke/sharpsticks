using System.IO.Compression;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>The programs with a version of a profile in them.</summary>
public sealed class CustomBuildProgramTests : CustomBuildTestBase
{
	/// <summary>A profile with custom code in a store whose versions get programs.</summary>
	private ProfileStore StoreWithPrograms()
	{
		CreateGlobal();
		var store = new ProfileStore(new(ProfileFolder), static () => null) { GlobalsOf = _Builds.GlobalsOf };
		_Builds.MakeProgramsFor(store);
		store.Create("Test", Text("First"));
		return store;
	}

	private static string Text(string name) => Json(CustomRoute()).Replace("Test profile", name);

	private static LoadedProfile Named(string name) => Load(Text(name));

	/// <summary>Waits until the programs of the profile are as many, and nothing is being made.</summary>
	private ShelvedProgram[] Programs(int count)
	{
		Assert.True(SpinWait.SpinUntil(() => !_Builds.IsMakingProgram("test") && _Builds.Programs("test").Length == count, _Patience),
			$"There are {_Builds.Programs("test").Length} programs, not {count}.");
		return [.._Builds.Programs("test")];
	}

	private int Published => _Sdk.Commands.Count(static command => command.Arguments[0] == "publish");

	[Fact]
	public async Task AnAppliedVersion_GetsItsProgram()
	{
		var store = StoreWithPrograms();
		var hosts = (IProfileHosts)_Builds;
		store.Write("test", Text("A"));
		var program = Assert.Single(Programs(1));
		Assert.Equal(store.Branches("test").Branches[0].Applied, Assert.Single(program.About.Versions));
		Assert.False(program.About.IsNative);
		Assert.Equal(GlobalId, Assert.Single(program.About.Packages).Id);
		var command = _Sdk.Commands.Single(static command => command.Arguments[0] == "publish");
		Assert.True(command.IsBackground);

		// The source as it was packed.
		using (var source = ZipFile.OpenRead(Assert.Single(Directory.GetFiles(Path.Combine(program.Folder, ProgramShelf.SourceFolder)))))
		{
			Assert.Contains("Extensions/Chord.cs", source.Entries.Select(static entry => entry.FullName));
			Assert.Contains("Tests/ChordTests.cs", source.Entries.Select(static entry => entry.FullName));
		}

		// Only this state of the profile runs in it, and only without a watcher, which has to follow the file.
		var host = await hosts.GetAsync(Named("A"));
		Assert.Equal((new HostProgram(program.Path), program.Key), (host.Program, host.VersionKey));
		Assert.NotNull(host.Kinds.Find("globals.steps"));
		Assert.Null((await hosts.GetAsync(Named("B"))).VersionKey);
		Assert.Null(hosts.TryGet(Named("A"))!.VersionKey);
		// When it starts belongs to the app, and changes without a new version.
		var started = LoadedProfile.FromDocument(Named("A").Document with { Activation = new() { Programs = ["game.exe"] } });
		Assert.Equal(program.Key, (await hosts.GetAsync(started)).VersionKey);

		// The same state again needs no second one.
		store.Write("test", Text("B"));
		Programs(2);
		store.Write("test", Text("A"));
		Assert.True(SpinWait.SpinUntil(() => _Builds.Programs("test").Any(static program => program.About.Versions.Length == 2), _Patience));
		Assert.Equal((2, 2), (_Builds.Programs("test").Length, Published));
	}

	/// <summary>The program of a version looks beside itself, also when nobody has the folder of the profiles there.</summary>
	[Fact]
	public async Task TheSoundsOfItsMacros_AreBesideAProgram()
	{
		var store = StoreWithPrograms();
		var sounds = Directory.CreateDirectory(Path.Combine(ProfileFolder, ProfileSounds.Folder)).FullName;
		File.WriteAllText(Path.Combine(sounds, "gear.wav"), "gear");
		File.WriteAllText(Path.Combine(sounds, "other.wav"), "other");
		var text = Json(CustomRoute() + """
			, { "kind": "macro", "id": "m", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 1 }, "onPress": [{ "kind": "playSound", "file": "gear.wav" }, { "kind": "playSound", "file": "late.wav" }] }
			""");
		store.Write("test", text);
		var copies = Path.Combine(Assert.Single(Programs(1)).Folder, ProgramShelf.ProgramFolder, ProfileSounds.Folder);
		Assert.Equal(["gear.wav"], Directory.GetFiles(copies).Select(static path => Path.GetFileName(path)));
		Assert.Equal("gear", File.ReadAllText(Path.Combine(copies, "gear.wav")));

		// What was missing comes when it is there, and what the version has stays.
		File.WriteAllText(Path.Combine(sounds, "late.wav"), "late");
		File.WriteAllText(Path.Combine(sounds, "gear.wav"), "another one");
		Assert.NotNull((await ((IProfileHosts)_Builds).GetAsync(store.ReadState(text))).VersionKey);
		Assert.Equal("late", File.ReadAllText(Path.Combine(copies, "late.wav")));
		Assert.Equal("gear", File.ReadAllText(Path.Combine(copies, "gear.wav")));
	}

	/// <summary>Somebody tries something out. Only what stays is worth the work, unless the user asks for it.</summary>
	[Fact]
	public async Task OfSeveralAppliesInARow_OnlyTheLastGetsAProgram()
	{
		CreateGlobal();
		_ProgramDelay = TimeSpan.FromMilliseconds(400);
		var builds = NewBuilds();
		for (var number = 1; number <= 5; number++)
		{
			builds.Applied(Named($"Try {number}"), $"{number}");
		}

		await builds.MakeProgramAsync(Named("Try 2"), "2", true, CancellationToken.None).WaitAsync(_Patience);
		Assert.True(SpinWait.SpinUntil(() => !builds.IsMakingProgram("test") && builds.Programs("test").Length == 2, _Patience));
		await Task.Delay(200, TestContext.Current.CancellationToken);
		Assert.Equal(["2", "5"], builds.Programs("test").SelectMany(static program => program.About.Versions).Order());
		Assert.Equal(2, Published);
	}

	/// <summary>It had waited long enough, but another program was being made.</summary>
	[Fact]
	public async Task WhoIsNotWantedAnymore_WhenItIsItsTurn_IsNotMade()
	{
		CreateGlobal();
		await Assert.ThrowsAsync<OperationCanceledException>(() => _Builds.MakeProgramAsync(_Profile, "1", false, CancellationToken.None, static () => false).WaitAsync(_Patience));
		Assert.Equal(0, Published);
		Assert.False(_Builds.IsMakingProgram("test"));
	}

	[Fact]
	public async Task OtherCode_IsAnotherProgram()
	{
		var folder = CreateGlobal();
		var first = await _Builds.MakeProgramAsync(_Profile, "1", false, CancellationToken.None).WaitAsync(_Patience);
		File.AppendAllText(Path.Combine(folder, "Extensions", "Chord.cs"), "// changed");
		// Not loaded yet, so nothing uses it.
		Assert.Equal(first.Key, (await _Builds.MakeProgramAsync(_Profile, "2", false, CancellationToken.None).WaitAsync(_Patience)).Key);
		await _Builds.ReloadAsync(_Profile, CancellationToken.None).WaitAsync(_Patience);
		var second = await _Builds.MakeProgramAsync(_Profile, "3", false, CancellationToken.None).WaitAsync(_Patience);
		Assert.NotEqual(first.Key, second.Key);
		Assert.EndsWith(".zip", Assert.Single(Directory.GetFiles(Path.Combine(second.Folder, ProgramShelf.SourceFolder))));
	}

	[Fact]
	public async Task WithTheCppTools_ItIsNative()
	{
		_HasNativeTools = true;
		CreateGlobal();
		Assert.True((await _Builds.MakeProgramAsync(_Profile, "1", false, CancellationToken.None).WaitAsync(_Patience)).About.IsNative);

		// A package that can't be compiled like that still gets a program.
		_Sdk.NativeError = "error : link failed";
		var other = await _Builds.MakeProgramAsync(Named("Other"), "2", false, CancellationToken.None).WaitAsync(_Patience);
		Assert.False(other.About.IsNative);
		Assert.Contains("link failed", Assert.Single(_Said));
		Assert.Equal(3, Published);
	}

	/// <summary>Such a profile runs in the app itself, so it only gets a program that the user wants.</summary>
	[Fact]
	public async Task WithoutCustomCode_OnlyOnRequest()
	{
		var plain = Load(Json(AxisRoute()));
		_Builds.Applied(plain, "1");
		Assert.Equal("program.tools", (await Fails(_Builds.MakeProgramAsync(plain, "1", true, CancellationToken.None))).Problems[0].Code);
		Assert.Equal(0, Published);

		_HasNativeTools = true;
		var program = await _Builds.MakeProgramAsync(plain, "1", true, CancellationToken.None).WaitAsync(_Patience);
		Assert.True(program.About is { IsNative: true, IsAsked: true });
		Assert.True(File.Exists(program.Path));
		// The app goes on running it itself.
		Assert.Same(ProfileHost.Own, await ((IProfileHosts)_Builds).GetAsync(plain));
	}

	[Fact]
	public async Task AProgramThatDoesNotStart_IsNotUsedAgain()
	{
		CreateGlobal();
		var hosts = (IProfileHosts)_Builds;
		await _Builds.MakeProgramAsync(_Profile, "1", false, CancellationToken.None).WaitAsync(_Patience);
		var host = await hosts.GetAsync(_Profile);
		Assert.NotNull(host.VersionKey);

		hosts.NoteRun("test", host, ProgramRun.Starting);
		Assert.True(_Builds.IsRunningIn("test", host.VersionKey));
		Assert.False(_Builds.RemoveProgram("test", host.VersionKey));
		hosts.NoteRun("test", host, ProgramRun.Works);
		hosts.NoteRun("test", host, ProgramRun.Ended);
		Assert.NotNull(_Builds.Programs("test")[0].About.WorkedAt);
		Assert.NotNull((await hosts.GetAsync(_Profile)).VersionKey);

		hosts.NoteRun("test", host, ProgramRun.Broken);
		Assert.Null((await hosts.GetAsync(_Profile)).VersionKey);
		Assert.NotNull((await hosts.GetAsync(_Profile)).Program);
		// The next Apply of it tries again.
		await _Builds.MakeProgramAsync(_Profile, "2", false, CancellationToken.None).WaitAsync(_Patience);
		Assert.NotNull((await hosts.GetAsync(_Profile)).VersionKey);
		Assert.True(_Builds.RemoveProgram("test", host.VersionKey));
		Assert.Empty(_Builds.Programs("test"));
	}

	/// <summary>What the supervisor tells, with a process that says something and one that doesn't.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task TheSupervisor_SaysHowTheProgramDoes(bool works)
	{
		CreateGlobal();
		Directory.CreateDirectory(ProfileFolder);
		var path = Path.Combine(ProfileFolder, "test.sharpsticks.json");
		File.WriteAllText(path, Json(CustomRoute()));
		var program = await _Builds.MakeProgramAsync(LoadedProfile.Load(path), "1", false, CancellationToken.None).WaitAsync(_Patience);
		RunnerCommand? started = null;
		await using var supervisor = new ProfileSupervisor(command =>
		{
			started = command;
			return works ? new Runner() : new Silent();
		}, null, _Builds);

		await supervisor.SwitchToAsync(new(path, "Test", IsReadable: true)).WaitAsync(_Patience);

		Assert.Equal(new HostProgram(program.Path), started!.Host);
		if (works)
		{
			Assert.True(SpinWait.SpinUntil(() => _Builds.Programs("test")[0].About.WorkedAt is not null, _Patience));
			await supervisor.StopAsync().WaitAsync(_Patience);
			Assert.False(_Builds.IsRunningIn("test", program.Key));
		}

		Assert.True(SpinWait.SpinUntil(() => _Builds.Programs("test")[0].About.IsBroken == !works, _Patience));
	}

	/// <summary>An Apply doesn't let go of the outputs, also when the profile runs in the program of the version before.</summary>
	[Fact]
	public async Task ARunningProgram_GoesOnWithTheNextState()
	{
		CreateGlobal();
		Directory.CreateDirectory(ProfileFolder);
		var entry = new ProfileEntry(Path.Combine(ProfileFolder, "test.sharpsticks.json"), "Test", IsReadable: true);
		File.WriteAllText(entry.Path, Text("A"));
		var program = await _Builds.MakeProgramAsync(LoadedProfile.Load(entry.Path), "1", false, CancellationToken.None).WaitAsync(_Patience);
		List<RunnerCommand> started = [];
		await using var supervisor = new ProfileSupervisor(command =>
		{
			started.Add(command);
			return new Runner();
		}, null, _Builds);
		await supervisor.SwitchToAsync(entry).WaitAsync(_Patience);
		var running = supervisor.Current;

		// B has no program of its own yet, and then it has one.
		File.WriteAllText(entry.Path, Text("B"));
		Assert.True(supervisor.CanTakeOver(entry));
		await supervisor.SwitchToAsync(entry).WaitAsync(_Patience);
		await _Builds.MakeProgramAsync(LoadedProfile.Load(entry.Path), "2", false, CancellationToken.None).WaitAsync(_Patience);
		await supervisor.SwitchToAsync(entry).WaitAsync(_Patience);

		Assert.Equal(new HostProgram(program.Path), Assert.Single(started).Host);
		Assert.Same(running, supervisor.Current);
		Assert.True(_Builds.IsRunningIn("test", program.Key));
	}

	[Fact]
	public void Programs_GoWithTheirVersions()
	{
		var store = StoreWithPrograms();
		store.Settings.Change(static settings => settings with { KeptPrograms = 2 });
		foreach (var name in (ReadOnlySpan<string>)["A", "B", "C"])
		{
			store.Write("test", Text(name));
			Assert.True(SpinWait.SpinUntil(() => !_Builds.IsMakingProgram("test") && _Builds.Programs("test") is [{ About.Versions: [var newest, ..] }, ..]
			                                     && newest == store.Branches("test").Branches[0].Applied, _Patience));
		}

		Assert.Equal(2, Programs(2).Length);
		// As if the files of all versions were gone.
		store.Settings.Change(static settings => settings with { KeptPrograms = 30 });
		Directory.Delete(Path.Combine(ProfileFolder, "versions", "test"), recursive: true);
		_Builds.CleanUpPrograms("test");
		Assert.Empty(_Builds.Programs("test"));
	}

	[Fact]
	public void TheEditor_ListsMakesAndDeletesPrograms()
	{
		var store = StoreWithPrograms();
		List<string> shown = [];
		var pushed = new System.Collections.Concurrent.ConcurrentQueue<string>();
		using var session = new EditorSession(store, "secret")
		{
			Services = new() { VersionPrograms = new VersionPrograms(_Builds, store, shown.Add) }, Push = pushed.Enqueue,
		};
		session.Handle(EditorHello.Text);
		Assert.Equal("profile.unknown", Code("""{ "type": "versionPrograms.list", "profile": "nobody" }"""));
		var list = Ask("""{ "type": "versionPrograms.list" }""");
		Assert.Equal((30, true, false), (list["keep"]!.GetValue<int>(), list["sdk"]!.GetValue<bool>(), list["native"]!.GetValue<bool>()));
		var profile = Assert.Single(list["profiles"]!.AsArray())!;
		Assert.Equal(("test", false, 0), (profile["profile"]!.GetValue<string>(), profile["making"]!.GetValue<bool>(), profile["programs"]!.AsArray().Count));

		store.Write("test", Text("A"));
		Programs(1);
		Assert.True(SpinWait.SpinUntil(() => pushed.Any(static message => message.Contains("versionPrograms.changed")), _Patience));
		store.Write("test", Text("B"));
		Programs(2);

		// The one of A is wanted, so a limit of one leaves both.
		var versions = store.Versions("test").Select(static version => version.Version).Order(StringComparer.Ordinal).ToArray();
		var ofA = _Builds.Programs("test")[^1];
		var made = Ask($$"""{ "type": "versionPrograms.make", "profile": "test", "version": "{{ofA.About.Versions[0]}}" }""")["program"]!;
		Assert.Equal((ofA.Key, true), (made["program"]!.GetValue<string>(), made["asked"]!.GetValue<bool>()));
		Assert.Contains(ofA.About.Versions[0], versions);
		Assert.Equal(1, Ask("""{ "type": "versionPrograms.keep", "keep": 1 }""")["keep"]!.GetValue<int>());
		Assert.Equal(1, store.Settings.Current.KeptPrograms);
		var programs = Ask("""{ "type": "versionPrograms.list", "profile": "test" }""")["profiles"]![0]!["programs"]!.AsArray();
		Assert.Equal(2, programs.Count);
		Assert.All(programs, static program => Assert.True(program!["size"]!.GetValue<long>() > 0));

		Ask($$"""{ "type": "versionPrograms.show", "profile": "test", "program": "{{ofA.Key}}" }""");
		Assert.Equal([Path.GetDirectoryName(ofA.Path)!], shown);
		Ask($$"""{ "type": "versionPrograms.delete", "profile": "test", "program": "{{ofA.Key}}" }""");
		Assert.Equal("program.used", Code($$"""{ "type": "versionPrograms.delete", "profile": "test", "program": "{{ofA.Key}}" }"""));
		Assert.Equal("program.unknown", Code("""{ "type": "versionPrograms.show", "profile": "test", "program": "../.." }"""));
		Assert.Equal("version.unknown", Code("""{ "type": "versionPrograms.make", "profile": "test", "version": "../../x" }"""));
		Assert.Equal("request.invalid", Code("""{ "type": "versionPrograms.keep", "keep": 0 }"""));
		Assert.Single(_Builds.Programs("test"));

		System.Text.Json.Nodes.JsonNode Ask(string request) => System.Text.Json.Nodes.JsonNode.Parse(session.Handle(request))!;
		string Code(string request) => Ask(request)["code"]!.GetValue<string>();
	}

	/// <summary>Ends at once without a word.</summary>
	private sealed class Silent : IRunnerProcess
	{
		public TextWriter Input { get; } = new StringWriter();
		public TextReader Output { get; } = new StringReader(string.Empty);
		Stream IRunnerProcess.Frames => Stream.Null;
		public TextReader Errors { get; } = new StringReader(string.Empty);
		public Task WaitForExitAsync() => Task.CompletedTask;

		public void Kill()
		{
		}

		public void Dispose()
		{
		}
	}
}
