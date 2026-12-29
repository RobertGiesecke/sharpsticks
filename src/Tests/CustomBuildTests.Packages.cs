using System.Collections.Concurrent;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

// The packages that the app makes of the user's code, and the versions that profiles and branches use.
public sealed partial class CustomBuildTests
{
	private const string OwnId = "Hunternet.Extensions";
	private ExtensionFile Record => new(Path.Combine(_Home, ExtensionFile.Name));

	private static PackageDto Follows(string version = PackageDto.NothingBuilt, string id = OwnId) => new() { Id = id, Version = version, Follow = true };
	private static PackageDto Pinned(string version, string id = OwnId) => new() { Id = id, Version = version };

	private static LoadedProfile With(params ImmutableArray<PackageDto> packages) =>
		LoadedProfile.FromDocument(ProfileJson.Parse(Json(CustomRoute())) with { Packages = packages });

	private Task<CustomBuildState> Built(LoadedProfile profile) => _Builds.BuildAsync(profile, CancellationToken.None).WaitAsync(_Patience);
	private Task<CustomBuildState> Reloaded(LoadedProfile profile) => _Builds.ReloadAsync(profile, CancellationToken.None).WaitAsync(_Patience);
	private Task<string> Newest(string id = OwnId) => ((IExtensionPackages)_Builds).BuildAsync(id, CancellationToken.None).WaitAsync(_Patience);
	private static string Loaded(CustomBuildState state) => string.Join(", ", state.Loaded!.Packages.Select(static package => package.Version));
	private string[] DebugFiles => [..Directory.EnumerateFiles(DebugFolder).Select(static file => Path.GetFileName(file)).Order(StringComparer.Ordinal)];

	/// <summary>Changes the code so that something else comes out of the build.</summary>
	private static void Edit(string folder) => File.AppendAllText(Path.Combine(folder, "Extensions", "Chord.cs"), $"// {Guid.NewGuid()}\n");

	private static void SetVersion(string folder, string version)
	{
		var project = CustomCode.ProjectOf(folder);
		File.WriteAllText(project, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(project), "<Version>.*</Version>", $"<Version>{version}</Version>"));
	}

	// ---- Versions ---------------------------------------------------------------------------------

	[Theory]
	[InlineData("1.0.0", 7, "1.0.0-debug.7")]
	[InlineData("1.0", 7, "1.0.0-debug.7")]
	[InlineData("2.1.0.0", 12, "2.1.0-debug.12")]
	[InlineData("1.0.0-beta", 7, "1.0.0-beta.debug.7")]
	[InlineData("1.0.0+abc", 1, "1.0.0-debug.1")]
	public void DebugVersions_CountUp(string version, int number, string expected)
	{
		Assert.Equal(expected, PackageVersion.Debug(version, number));
		Assert.Equal(number, PackageVersion.NumberOf(expected));
		Assert.Equal(expected, Assert.Single(PackageVersion.DebugAnywhere().Matches($"\"version\": \"{expected}\", \"x\": 1")).Value);
	}

	[Fact]
	public void Versions_AreInTheOrderOfNuGet()
	{
		string[] inOrder =
		[
			"0.9.0", "1.0.0-alpha", "1.0.0-beta", "1.0.0-beta.debug.3", "1.0.0-debug.2", "1.0.0-debug.10", "1.0.0-debug.100", "1.0.0", "1.0.1-debug.1", "1.10.0",
		];
		Assert.Equal(inOrder, inOrder.Reverse().Order(PackageVersion.Comparer));
		Assert.Null(PackageVersion.NumberOf("0.1.0-debug23"));
		Assert.Null(PackageVersion.NumberOf("1.0.0"));
		Assert.Equal(0, PackageVersion.Comparer.Compare("1.0", "1.0.0"));
	}

	[Fact]
	public async Task ANumber_IsNeverUsedTwice()
	{
		var folder = _Custom.Create(OwnId).Folder;
		Assert.Equal("1.0.0-debug.1", await Newest());
		Edit(folder);
		Assert.Equal("1.0.0-debug.2", await Newest());
		Assert.Equal("1.0.0-debug.2", await Newest());

		// The folder of the app was emptied.
		Directory.Delete(DebugFolder, recursive: true);
		Assert.Equal("1.0.0-debug.3", await Newest());

		// The number goes on with another version, so it alone orders the builds.
		SetVersion(folder, "1.1.0");
		Assert.Equal("1.1.0-debug.4", await Newest());

		// The code was moved away and comes back under the same id.
		Directory.Move(folder, folder + ".old");
		var again = _Custom.Create(OwnId + "2");
		SetId(again.Folder, OwnId);
		Assert.Equal("1.0.0-debug.5", await Newest());

		// A build that can't be packed uses one up at most.
		Assert.Equal(5, Record.Read().Source(OwnId.ToUpperInvariant()).LastNumber);

		// Somebody has deleted the record. What NuGet has seen still counts.
		Directory.CreateDirectory(Path.Combine(_Home, "nuget", OwnId.ToLowerInvariant(), "1.0.0-debug.41"));
		File.Delete(Path.Combine(_Home, ExtensionFile.Name));
		_Custom.Trust(OwnId, again.Folder);
		Assert.Equal("1.0.0-debug.42", await Newest());

		static void SetId(string folder, string id)
		{
			var project = CustomCode.ProjectOf(folder);
			File.WriteAllText(project, File.ReadAllText(project).Replace($"<PackageId>{id}2<", $"<PackageId>{id}<"));
		}
	}

	[Fact]
	public async Task TheSameOutput_IsNotPackedAgain()
	{
		var folder = _Custom.Create(OwnId).Folder;
		await Newest();
		File.AppendAllText(Path.Combine(folder, "Extensions", "Chord.cs"), "/// Only a comment.\n");

		Assert.Equal("1.0.0-debug.1", await Newest());

		Assert.Equal((2, 1), (_Sdk.Builds, _Sdk.Packs));
		Assert.Equal([$"{OwnId}.1.0.0-debug.1.nupkg"], DebugFiles);
		// The next start of the app knows that too.
		using var again = NewBuilds();
		await ((IExtensionPackages)again).BuildAsync(OwnId, CancellationToken.None).WaitAsync(_Patience);
		Assert.Equal(2, _Sdk.Builds);
	}

	[Fact]
	public async Task AFileOfAnotherFolder_BelongsToTheCode()
	{
		var folder = _Custom.Create(OwnId).Folder;
		var shared = Path.Combine(_Home, "shared.cs");
		File.WriteAllText(shared, "// one");
		var project = CustomCode.ProjectOf(folder);
		File.WriteAllText(project, File.ReadAllText(project).Replace("</Project>", $"<ItemGroup><Compile Include=\"{shared}\" /></ItemGroup></Project>"));
		await Newest();
		await Newest();
		Assert.Equal(1, _Sdk.Builds);

		File.WriteAllText(shared, "// two");
		await Newest();
		Assert.Equal(2, _Sdk.Builds);
	}

	// ---- What a profile uses ----------------------------------------------------------------------

	[Fact]
	public async Task AProfile_FollowsTheNewestOnlyWithAReload()
	{
		var folder = _Custom.Create(OwnId).Folder;
		var first = await Built(With(Follows()));
		Assert.Equal("1.0.0-debug.1", Loaded(first));
		// Nothing was named yet, so the profile has to learn what it runs with.
		Assert.Equal([Follows("1.0.0-debug.1")], first.Moved);
		var profile = With(Follows("1.0.0-debug.1"));
		Assert.Empty((await Built(profile)).Moved);

		Edit(folder);
		_Builds.Get(profile);
		var stale = NextReport(static state => state.IsStale).State;
		Assert.Equal(("1.0.0-debug.1", "1.0.0-debug.2"), (Loaded(stale), stale.Built!.Packages[0].Version));
		Assert.Empty(stale.Moved);

		var reloaded = await Reloaded(profile);
		Assert.Equal("1.0.0-debug.2", Loaded(reloaded));
		Assert.Null(reloaded.Newer);
		Assert.Equal([Follows("1.0.0-debug.2")], reloaded.Moved);

		// Nobody has stored that, so it is as before, also after a new start of the app.
		using var again = NewBuilds();
		Assert.Equal("1.0.0-debug.1", Loaded(await again.BuildAsync(profile, CancellationToken.None).WaitAsync(_Patience)));

		// A version that is gone can't be used, so the newest one is.
		File.Delete(Path.Combine(DebugFolder, $"{OwnId}.1.0.0-debug.1.nupkg"));
		Assert.Equal([Follows("1.0.0-debug.2")], (await Built(profile)).Moved);
	}

	[Fact]
	public async Task APinnedVersion_Stays()
	{
		var folder = _Custom.Create(OwnId).Folder;
		await Newest();
		Edit(folder);
		await Newest();
		var builds = _Sdk.Builds;

		Edit(folder);
		var pinned = With(Pinned("1.0.0-debug.1"));
		var state = await Built(pinned);
		Assert.Equal(("1.0.0-debug.1", (CustomBuildStatus?)null), (Loaded(state), state.Newer));
		Assert.Equal("1.0.0-debug.1", Loaded(await Reloaded(pinned)));
		// Nobody has asked for the newest.
		Assert.Equal(builds, _Sdk.Builds);

		var gone = await Fails(Built(With(Pinned("1.0.0-debug.77"))));
		Assert.Equal("package.missing", gone.Problems[0].Code);
	}

	[Fact]
	public async Task TwoPackages_AreOneProgram()
	{
		var folder = _Custom.Create(OwnId).Folder;
		CreateGlobal();
		Assert.Equal("1.0.0-debug.1, 1.0.0-debug.1", Loaded(await Built(With(Follows()))));
		Edit(folder);
		await Newest();
		var state = await Built(With(Follows("1.0.0-debug.1")));
		Assert.Equal("1.0.0-debug.1, 1.0.0-debug.1", Loaded(state));

		// An entry of the profile wins over the one for all.
		Edit(Path.Combine(CustomRoot, "globals.extensions"));
		await Newest(GlobalId);
		await Reloaded(With(Follows("1.0.0-debug.2")));
		Assert.Equal("1.0.0-debug.2", _Builds.Global[0].Version);
		Assert.Equal("1.0.0-debug.1, 1.0.0-debug.2", Loaded(await Built(With(Pinned("1.0.0-debug.1", GlobalId), Follows("1.0.0-debug.2")))));
	}

	[Fact]
	public async Task CodeFromElsewhere_AsksOnce()
	{
		_Custom.Create(OwnId);
		// The record is what the app knows of this PC. Without it, the folder could be from anybody.
		File.Delete(Path.Combine(_Home, ExtensionFile.Name));

		await Fails(Built(With(Follows())));
		var asked = Assert.Single(_Builds.Get(With(Follows())).PackagesToAgree);
		Assert.Equal((OwnId, CustomBuildState.SourceVersion), (asked.Id, asked.Version));
		Assert.Empty(_Sdk.Commands);

		_Builds.Agree([asked]);
		var folder = Path.Combine(CustomRoot, OwnId.ToLowerInvariant());
		Assert.Equal(CustomBuildStatus.Ok, (await Built(With(Follows()))).Status);
		Edit(folder);
		Assert.Equal("1.0.0-debug.2", await Newest());
	}

	[Fact]
	public async Task ARelease_IsPackedOnce()
	{
		var folder = _Custom.Create(OwnId).Folder;
		Assert.Equal("1.0.0", await _Builds.PackAsync(OwnId, CancellationToken.None).WaitAsync(_Patience));
		Assert.True(File.Exists(Path.Combine(PackageFolder, $"{OwnId}.1.0.0.nupkg")));
		// The user has made it, so nobody asks.
		Assert.Equal("1.0.0", Loaded(await Built(With(Pinned("1.0.0")))));

		Assert.Equal("package.exists", (await Fails(_Builds.PackAsync(OwnId, CancellationToken.None))).Problems[0].Code);
		SetVersion(folder, "1.1.0");
		// Deleted, but NuGet has it and would use that.
		Directory.CreateDirectory(Path.Combine(_Home, "nuget", OwnId.ToLowerInvariant(), "1.1.0"));
		Assert.Equal("package.exists", (await Fails(_Builds.PackAsync(OwnId, CancellationToken.None))).Problems[0].Code);
		SetVersion(folder, "1.2.0");
		Assert.Equal("1.2.0", await _Builds.PackAsync(OwnId, CancellationToken.None).WaitAsync(_Patience));
		Assert.Equal(["1.2.0", "1.2.0-debug.3", "1.1.0-debug.2", "1.0.0", "1.0.0-debug.1"], _Builds.Local().Select(static package => package.Version));
	}

	[Fact]
	public async Task OldVersions_GoUnlessSomethingNamesThem()
	{
		var folder = _Custom.Create(OwnId).Folder;
		for (var number = 1; number <= 7; number++)
		{
			await Newest();
			Edit(folder);
		}

		foreach (var file in Directory.EnumerateFiles(DebugFolder).Where(static file => !file.Contains("debug.6")))
		{
			File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddDays(-3));
		}

		// A profile, a kept version in a hidden folder, the list for all, and the code of another extension. The sixth is new.
		Write(Path.Combine(ProfileFolder, "a.json"), "1.0.0-debug.1");
		Write(Path.Combine(ProfileFolder, "versions", "a", "20260101-000000-000.json"), "1.0.0-debug.2");
		File.SetAttributes(Path.Combine(ProfileFolder, "versions"), FileAttributes.Hidden | FileAttributes.Directory);
		_Builds.Follow(this, With(Pinned("1.0.0-debug.3")));
		Write(Path.Combine(_Custom.Create("Other.Extensions").Folder, "Directory.Packages.props"), "1.0.0-debug.4");
		Directory.CreateDirectory(Path.Combine(_Home, "nuget", OwnId.ToLowerInvariant(), "1.0.0-debug.5"));

		Assert.Equal("1.0.0-debug.8", await Newest());

		// The seventh isn't named either, but it was the newest until now.
		Assert.Equal([1, 2, 3, 4, 6, 8], DebugFiles.Select(static file => PackageVersion.NumberOf(file[..^".nupkg".Length])));
		Assert.Empty(Directory.GetDirectories(Path.Combine(_Home, "nuget", OwnId.ToLowerInvariant())));

		// A kept version of any profile could have run with one that all profiles had, and nothing says so yet.
		_Builds.ChangeGlobal(static _ => [Follows("1.0.0-debug.8")]);
		_Builds.ChangeGlobal(static _ => []);
		File.Delete(Path.Combine(ProfileFolder, "a.json"));
		File.SetLastWriteTimeUtc(Path.Combine(DebugFolder, $"{OwnId}.1.0.0-debug.6.nupkg"), DateTime.UtcNow.AddDays(-3));
		Edit(folder);
		Assert.Equal("1.0.0-debug.9", await Newest());
		Assert.Equal(7, DebugFiles.Length);

		// Since then, all versions say it. Those that were packed before still could be needed.
		_Builds.NewestWithoutRecord = static () => DateTimeOffset.UtcNow.AddDays(-4);
		File.SetLastWriteTimeUtc(Path.Combine(DebugFolder, $"{OwnId}.1.0.0-debug.1.nupkg"), DateTime.UtcNow.AddDays(-5));
		Edit(folder);
		Assert.Equal("1.0.0-debug.10", await Newest());
		// The sixth and the seventh are gone. The eighth is too new.
		Assert.Equal([1, 10, 2, 3, 4, 8, 9], DebugFiles.Select(static file => PackageVersion.NumberOf(file[..^".nupkg".Length])));

		// No version without a record is left.
		_Builds.NewestWithoutRecord = static () => null;
		Edit(folder);
		Assert.Equal("1.0.0-debug.11", await Newest());
		Assert.Equal([10, 11, 2, 3, 4, 8, 9], DebugFiles.Select(static file => PackageVersion.NumberOf(file[..^".nupkg".Length])));

		static void Write(string path, string version)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path, $"\"{version}\"");
		}
	}

	// ---- The editor -------------------------------------------------------------------------------

	private static JsonElement Extension(EditorSession session, string type, string more, string profile = "test") =>
		Ask(session, $$"""{ "type": "extensions.{{type}}", "id": 40, "profile": "{{profile}}", {{more}} }""");

	private static JsonElement Done(JsonElement reply)
	{
		Assert.True(reply.GetProperty("type").GetString() == "reply", reply.GetRawText());
		return reply;
	}

	private static JsonElement[] Rows(EditorSession session, string profile = "test") =>
		[..Done(Extension(session, "list", """ "more": 0 """, profile)).GetProperty("extensions").EnumerateArray()];

	/// <summary>Such as "Hunternet.Extensions profile follow 1.0.0-debug.1".</summary>
	private static string Row(EditorSession session, string profile = "test") => string.Join("; ", Rows(session, profile).Select(static row =>
		$"{row.GetProperty("package").GetString()} {row.GetProperty("scope").GetString()} {(row.GetProperty("follow").GetBoolean() ? "follow" : "pinned")} {row.GetProperty("version").GetString() ?? "nothing"}"));

	private const string OwnScope = $""" "scope": "profile", "package": "{OwnId}" """;

	private static async Task Until(Func<bool> isDone)
	{
		for (var tries = 0; tries < 1000 && !isDone(); tries++)
		{
			await Task.Delay(10, TestContext.Current.CancellationToken);
		}

		Assert.True(isDone());
	}

	[Fact]
	public async Task TheProfile_NamesWhatItHasLoaded()
	{
		var events = new BlockingCollection<string>();
		using var session = Session(events);
		var store = new ProfileStore(new(ProfileFolder), static () => null);

		var created = Done(Extension(session, "create", OwnScope));
		var folder = created.GetProperty("folder").GetString()!;
		Assert.Equal(Path.Combine(CustomRoot, "hunternet.extensions"), folder);
		Assert.Equal($"{OwnId} profile follow nothing", Row(session));
		Assert.Contains("\"follow\": true", store.Read("test"));

		Ask(session, KindsGet);
		WaitFor(events, "ok");
		await Until(() => store.Read("test")!.Contains("\"version\": \"1.0.0-debug.1\""));
		Assert.Equal($"{OwnId} profile follow 1.0.0-debug.1", Row(session));

		Edit(folder);
		JsonElement built;
		do
		{
			built = NextBuild(events);
		} while (built.GetProperty("newer").GetString() != "ready");

		Assert.Equal("1.0.0-debug.2", built.GetProperty("built").GetProperty("packages")[0].GetProperty("version").GetString());
		Assert.Contains("1.0.0-debug.1", store.Read("test"));
		var row = Rows(session)[0];
		Assert.Equal(("1.0.0-debug.1", "1.0.0-debug.2", "source", "ok", "1.0.0"),
			(row.GetProperty("version").GetString(), row.GetProperty("newest").GetString(), row.GetProperty("origin").GetString(), row.GetProperty("state").GetString(),
				row.GetProperty("projectVersion").GetString()));
		Assert.Equal(["1.0.0-debug.2 debug", "1.0.0-debug.1 debug"],
			row.GetProperty("versions").EnumerateArray().Select(static version => $"{version.GetProperty("version").GetString()} {version.GetProperty("kind").GetString()}"));

		var reloaded = Done(Ask(session, """{ "type": "custom.reload", "id": 30, "profile": "test" }"""));
		Assert.Equal("1.0.0-debug.2", reloaded.GetProperty("loaded").GetProperty("packages")[0].GetProperty("version").GetString());
		Assert.Contains("1.0.0-debug.2", store.Read("test"));
		Assert.Equal($"{OwnId} profile follow 1.0.0-debug.2", Row(session));
	}

	[Fact]
	public async Task ABranch_HasItsOwnVersions()
	{
		var mainEvents = new BlockingCollection<string>();
		using var main = Session(mainEvents);
		var folder = Done(Extension(main, "create", OwnScope)).GetProperty("folder").GetString()!;
		var store = new ProfileStore(new(ProfileFolder), static () => null);
		Ask(main, KindsGet);
		await Until(() => store.Read("test")!.Contains("1.0.0-debug.1"));

		// The first branch stays with what works.
		var pinned = Done(Extension(main, "pin", OwnScope));
		Assert.Equal(("1.0.0-debug.1", false), (pinned.GetProperty("version").GetString(), pinned.GetProperty("follow").GetBoolean()));
		var other = store.CreateBranch("test", BranchList.MainId, "Try", store.Read("test")!);
		var events = new BlockingCollection<string>();
		using var session = new EditorSession(store, "secret")
		{
			Services = new() { Custom = _Custom, Builds = _Builds }, Push = events.Add,
		};
		session.Handle("""{ "type": "hello", "id": 1, "protocol": 1, "token": "secret" }""");
		Done(Ask(session, $$"""{ "type": "profile.open", "id": 2, "profile": "test", "branch": "{{other}}" }"""));
		Done(Extension(session, "follow", OwnScope));
		Assert.Equal("ok", Ask(session, KindsGet).GetProperty("state").GetString());

		Edit(folder);
		while (NextBuild(events).GetProperty("newer").GetString() != "ready")
		{
		}

		Done(Ask(session, """{ "type": "custom.reload", "id": 30, "profile": "test" }"""));
		Assert.Equal($"{OwnId} profile follow 1.0.0-debug.2", Row(session));
		Assert.Equal($"{OwnId} profile pinned 1.0.0-debug.1", Row(main));
		Assert.Equal("1.0.0-debug.1", Ask(main, KindsGet).GetProperty("loaded").GetProperty("packages")[0].GetProperty("version").GetString());
		// What runs is the first branch, with its version.
		Assert.Contains("1.0.0-debug.1", store.Read("test"));

		// The other window shows the other branch now, and gets its code.
		Done(Ask(main, $$"""{ "type": "profile.open", "id": 2, "profile": "test", "branch": "{{other}}" }"""));
		Assert.Equal("1.0.0-debug.2", Ask(main, KindsGet).GetProperty("loaded").GetProperty("packages")[0].GetProperty("version").GetString());

		Assert.Equal("1.0.0-debug.1", Done(Extension(session, "pin", OwnScope + """, "version": "1.0.0-debug.1" """)).GetProperty("version").GetString());
		Assert.Equal("package.missing", Code(Extension(session, "pin", OwnScope + """, "version": "1.0.0-debug.9" """)));
	}

	[Fact]
	public async Task AnExtension_ChangesItsScope()
	{
		using var session = Session();
		var store = new ProfileStore(new(ProfileFolder), static () => null);
		store.Create("Other", Json(CustomRoute().Replace("\"globals.steps\"", $"\"globals.steps\", \"package\": \"{OwnId}\"")).Replace("\"id\": \"test\"", "\"id\": \"other\""));
		Done(Extension(session, "create", OwnScope));
		var version = Loaded(await Built(With(Follows())));
		Assert.Equal(string.Empty, Row(session, "other"));

		Done(Extension(session, "scope", $""" "scope": "global", "package": "{OwnId}" """));
		Assert.Equal($"{OwnId} global follow {version}", Row(session));
		Assert.Equal($"{OwnId} global follow {version}", Row(session, "other"));
		Assert.DoesNotContain("packages", store.Read("test"));

		// The other profile uses it, so it can't go, and gets an entry of its own if this one takes it back.
		var refused = Extension(session, "remove", $""" "scope": "global", "package": "{OwnId}" """);
		Assert.Equal("extension.used", Code(refused));
		var use = Assert.Single(refused.GetProperty("uses").EnumerateArray());
		Assert.Equal(("other", "routes[0].modifier"), (use.GetProperty("profile").GetString(), use.GetProperty("paths")[0].GetString()));

		Done(Extension(session, "scope", OwnScope));
		Assert.Empty(_Builds.Global);
		Assert.StartsWith($"{OwnId} profile follow", Row(session));
		Assert.StartsWith($"{OwnId} profile follow", Row(session, "other"));
		Assert.Equal("extension.used", Code(Extension(session, "remove", OwnScope, "other")));

		Done(Extension(session, "remove", OwnScope));
		Assert.Empty(Rows(session));
		Assert.Equal("extension.unknown", Code(Extension(session, "remove", OwnScope)));
		// The code is still there, and can be added again.
		Assert.Equal(OwnId, Assert.Single(Done(Extension(session, "list", """ "more": 0 """)).GetProperty("available").EnumerateArray()).GetProperty("package").GetString());
		Assert.True(Done(Extension(session, "add", OwnScope)).GetProperty("follow").GetBoolean());
	}

	/// <summary>What a kept version ran with is used again after it was restored, until a reload.</summary>
	[Fact]
	public async Task ARestoredState_RunsWithTheVersionsItHad()
	{
		var types = CustomTypes.All;
		_StartProxy = () => new InProcessProxy(() => types.InPackage(GlobalId));
		var folder = CreateGlobal();
		var events = new BlockingCollection<string>();
		using var session = Session(events);
		var store = new ProfileStore(new(ProfileFolder), static () => null);
		var kept = Json(CustomRoute().Replace("\"globals.steps\"", $"\"globals.steps\", \"package\": \"{GlobalId}\""));
		store.Write("test", kept);
		Assert.Equal("1.0.0-debug.1", Loaded(await Built(Load(kept))));
		var globals = _Builds.GlobalsOf(kept);
		Assert.Equal([new() { Id = GlobalId, Version = "1.0.0-debug.1", Global = true }], globals!.Value);
		Assert.Null(_Builds.GlobalsOf("{ broken"));
		_Builds.ChangeGlobal(static _ => []);
		Assert.Empty(_Builds.GlobalsOf(kept)!.Value);
		Assert.Null(_Builds.GlobalsOf(Json(AxisRoute())));
		_Builds.ChangeGlobal(static _ => [Follows("1.0.0-debug.1", GlobalId)]);

		// As long as nothing has changed, the restored text is the kept one.
		var document = ProfileJson.Parse(kept);
		Assert.Null(session.Restored("test", document, globals).Packages);
		Edit(folder);
		Assert.Equal("1.0.0-debug.2", Loaded(await Reloaded(Load(kept))));
		var restored = session.Restored("test", document, globals);
		Assert.Equal(globals.Value, restored.Packages!.Value);

		var profile = LoadedProfile.FromDocument(restored);
		var state = await Built(profile);
		Assert.Equal(("1.0.0-debug.1", 0, 0), (Loaded(state), state.Moved.Length, state.Replaced.Length));
		Assert.Equal("1.0.0-debug.2", _Builds.Global[0].Version);
		// Keeping that state again names the same version.
		Assert.Equal(globals.Value, _Builds.GlobalsOf(ProfileJson.Write(restored))!.Value);

		store.Write("test", ProfileJson.Write(restored));
		Assert.Equal($"{GlobalId} global follow 1.0.0-debug.1", Row(session));
		Assert.True(Rows(session)[0].GetProperty("restored").GetBoolean());
		Assert.Equal("extension.unknown", Code(Extension(session, "remove", $""" "scope": "profile", "package": "{GlobalId}" """)));
		await Until(() => _Builds.Get(profile).IsStale);
		Assert.Equal("1.0.0-debug.2", Done(Ask(session, """{ "type": "custom.reload", "id": 30, "profile": "test" }""")).GetProperty("loaded").GetProperty("packages")[0].GetProperty("version").GetString());
		Assert.Null(session.Restored("test", ProfileJson.Parse((store.ReadDraft("test", BranchList.MainId) is { } draft ? JsonDocument.Parse(draft).RootElement.GetProperty("document").GetRawText() : store.Read("test"))!), null).Packages);

		// One that is gone is replaced, and the user is told.
		File.Delete(Path.Combine(DebugFolder, $"{GlobalId}.1.0.0-debug.1.nupkg"));
		state = await Built(profile);
		Assert.Equal(("1.0.0-debug.2", "1.0.0-debug.1"), (Loaded(state), state.Replaced[0].Version));
	}

	/// <summary>Listing what is on this PC neither builds nor runs anything, whether the user has allowed it or not.</summary>
	[Fact]
	public void WhatIsNotUsed_IsListedWithoutRunningIt()
	{
		_StartProxy = static () => throw new InvalidOperationException("It was run.");
		_Custom.Create(OwnId);
		Directory.CreateDirectory(Path.GetDirectoryName(DebugFolder)!);
		File.WriteAllText(Path.Combine(Path.GetDirectoryName(DebugFolder)!, "Contoso.Smooth.1.0.0.nupkg"), string.Empty);
		using var session = Session();

		Assert.Equal(["Contoso.Smooth file False unknown", $"{OwnId} source True notBuilt"], Available());
		_Builds.Agree([Pinned("1.0.0", "Contoso.Smooth")]);
		Assert.Equal("Contoso.Smooth file True unknown", Available()[0]);
		Assert.Empty(_Sdk.Commands);

		string[] Available() =>
		[
			..Done(Extension(session, "list", """ "more": 0 """)).GetProperty("available").EnumerateArray().Select(static row =>
				$"{row.GetProperty("package").GetString()} {row.GetProperty("origin").GetString()} {row.GetProperty("allowed").GetBoolean()} {row.GetProperty("offersState").GetString()}"),
		];
	}

	/// <summary>From the start of a version's life to the page that restores it.</summary>
	[Fact]
	public async Task AKeptVersion_ComesWithThePackagesItRanWith()
	{
		var types = CustomTypes.All;
		_StartProxy = () => new InProcessProxy(() => types.InPackage(GlobalId));
		var folder = CreateGlobal();
		using var session = Session();
		var store = new ProfileStore(new(ProfileFolder), static () => null) { GlobalsOf = _Builds.GlobalsOf };
		var text = Json(CustomRoute().Replace("\"globals.steps\"", $"\"globals.steps\", \"package\": \"{GlobalId}\""));
		store.Write("test", text);
		await Built(Load(text));
		var kept = store.KeepVersion("test", BranchList.MainId, text, "Good one").Version;

		Assert.False(Restored().TryGetProperty("packages", out _));
		Edit(folder);
		await Reloaded(Load(text));

		var package = Assert.Single(Restored().GetProperty("packages").EnumerateArray());
		Assert.Equal((GlobalId, "1.0.0-debug.1", true), (package.GetProperty("id").GetString(), package.GetProperty("version").GetString(), package.GetProperty("global").GetBoolean()));

		JsonElement Restored() => Done(Ask(session, $$"""{ "type": "versions.get", "id": 50, "profile": "test", "version": "{{kept}}" }""")).GetProperty("document");
	}

	[Fact]
	public async Task AKeptStateFromBeforePackages_GetsThem()
	{
		var types = CustomTypes.All;
		_StartProxy = () => new InProcessProxy(() => types.InPackage(OwnId));
		_Custom.Create(OwnId);
		using var session = Session();
		var store = new ProfileStore(new(ProfileFolder), static () => null);
		var now = With(Follows());
		await Built(now);
		store.Write("test", ProfileJson.Write(now.Document));

		var restored = session.Restored("test", ProfileJson.Parse(Json(CustomRoute())), null);

		Assert.Equal(OwnId, Assert.Single(restored.Packages!.Value).Id);
		Assert.Contains($"\"package\": \"{OwnId}\"", ProfileJson.Write(restored));
		Assert.Empty(await _Builds.ValidateAsync(LoadedProfile.FromDocument(restored), CancellationToken.None).WaitAsync(_Patience));
	}

	[Fact]
	public void AnId_IsChecked()
	{
		using var session = Session();
		Assert.Equal("TestProfile.Extensions", Extension(session, "check", """ "name": "Test profile" """).GetProperty("suggested").GetString());
		Assert.Equal(JsonValueKind.Null, Extension(session, "check", """ "package": "Mine.Extensions" """).GetProperty("problem").ValueKind);
		Assert.Contains("SharpSticks", Extension(session, "check", """ "package": "SharpSticks.Mine" """).GetProperty("problem").GetString());
		Assert.Equal("package.id", Code(Extension(session, "create", """ "scope": "profile", "package": "../evil" """)));
		Assert.Equal("custom.program", Code(Extension(session, "create", OwnScope + """, "with": "C:\\evil.exe" """)));
		Assert.False(Directory.Exists(CustomRoot) && Directory.EnumerateDirectories(CustomRoot).Any());
		Assert.Equal("feed.unavailable", Code(Extension(session, "search", """ "text": "x" """)));
	}

	[Fact]
	public async Task APackageFile_IsCopiedAndAskedAbout()
	{
		using var session = Session();
		var file = Path.Combine(_Home, "download.nupkg");
		Pack(file, "Contoso.Smooth", "1.2.0");

		var added = Done(Extension(session, "addFile", $$""" "scope": "profile", "path": {{JsonSerializer.Serialize(file)}} """));
		Assert.Equal(("Contoso.Smooth", "1.2.0"), (added.GetProperty("package").GetString(), added.GetProperty("version").GetString()));
		Assert.True(File.Exists(Path.Combine(PackageFolder, "Contoso.Smooth.1.2.0.nupkg")));
		var row = Rows(session)[0];
		Assert.Equal(("agree", "file"), (row.GetProperty("state").GetString(), row.GetProperty("origin").GetString()));
		Assert.Equal("Contoso.Smooth", Ask(session, KindsGet).GetProperty("packagesToAgree")[0].GetProperty("id").GetString());

		Pack(file, "../../evil", "1.0.0");
		Assert.Equal("package.file", Code(Extension(session, "addFile", $$""" "scope": "profile", "path": {{JsonSerializer.Serialize(file)}} """)));
		Assert.Equal("package.file", Code(Extension(session, "addFile", """ "scope": "profile", "path": "\\\\server\\share\\a.nupkg" """)));
		Pack(file, "Contoso.Smooth", "1.2.0", "other content");
		Assert.Equal("package.exists", Code(Extension(session, "addFile", $$""" "scope": "profile", "path": {{JsonSerializer.Serialize(file)}} """)));
		Assert.Equal(CustomBuildReport.FailedCode, (await Fails(Built(With(Pinned("1.2.0", "Contoso.Smooth"))))).Problems[0].Code);

		static void Pack(string path, string id, string version, string about = "")
		{
			File.Delete(path);
			using var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create);
			using var writer = new StreamWriter(zip.CreateEntry("a.nuspec").Open());
			writer.Write($"<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>{id}</id><version>{version}</version><description>{about}</description></metadata></package>");
		}
	}

	[Fact]
	public void OldCode_GetsAnId()
	{
		// As the app wrote it before: a folder with the name of the profile, and no package id.
		var created = _Custom.Create("Hunternet2.Extensions");
		var folder = Path.Combine(CustomRoot, "hunternet-2");
		Directory.Move(created.Folder, folder);
		File.Delete(Path.Combine(_Home, ExtensionFile.Name));
		File.WriteAllText(Path.Combine(folder, CustomCode.OwnerFile), "test");
		var project = CustomCode.ProjectOf(folder);
		File.WriteAllText(project, File.ReadAllText(project).Replace("<PackageId>Hunternet2.Extensions</PackageId>", string.Empty).Replace("<Version>1.0.0</Version>", string.Empty));
		var before = File.ReadAllText(project);
		var types = CustomTypes.All;
		_StartProxy = () => new InProcessProxy(() => types.InPackage("Hunternet2.Extensions", "1.0.0-debug.1"));

		using var session = Session();
		var store = new ProfileStore(new(ProfileFolder), static () => null);
		store.Write("test", Json(CustomRoute()));
		var question = Assert.Single(Done(Extension(session, "list", """ "more": 0 """)).GetProperty("migrate").EnumerateArray());
		Assert.Equal(("hunternet-2", "Hunternet2.Extensions", "profile"),
			(question.GetProperty("folder").GetString(), question.GetProperty("package").GetString(), question.GetProperty("scope").GetString()));

		// Code that doesn't build stays as it was, so the question comes again.
		_Sdk.Error = "x.cs(1,1): error CS1002: ; expected";
		const string request = """ "folder": "hunternet-2", "package": "Hunternet2.Extensions" """;
		Assert.Equal(CustomBuildReport.FailedCode, Code(Extension(session, "migrate", request)));
		Assert.Equal(before, File.ReadAllText(project));
		Assert.Single(Extension(session, "list", """ "more": 0 """).GetProperty("migrate").EnumerateArray());

		_Sdk.Error = null;
		File.AppendAllText(Path.Combine(folder, "Extensions", "Chord.cs"), "// fixed\n");
		var migrated = Done(Extension(session, "migrate", request));
		Assert.True(migrated.GetProperty("follow").GetBoolean());
		Assert.False(File.Exists(Path.Combine(folder, CustomCode.OwnerFile)));
		Assert.Contains("<PackageId>Hunternet2.Extensions</PackageId>", File.ReadAllText(project));
		// Its types are custom code, so the edit is a draft until the app has checked it.
		var stored = store.ReadDraft("test", BranchList.MainId)!;
		Assert.Contains("\"package\": \"Hunternet2.Extensions\"", stored);
		Assert.Contains("\"type\": \"globals.steps\"", stored);
		var row = Rows(session)[0];
		Assert.Equal((1, 0), (row.GetProperty("uses").GetArrayLength(), Extension(session, "list", """ "more": 0 """).GetProperty("migrate").GetArrayLength()));
		Assert.Contains("globals.steps", row.GetProperty("offers").EnumerateArray().Select(static type => type.GetProperty("type").GetString()));
	}
}
