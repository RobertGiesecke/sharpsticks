using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Files in the profile folder that can't be opened: the page hears of them and why, and nobody writes to them.</summary>
public sealed class UnreadableProfileTests : IDisposable
{
	private const string Newer = """{ "formatVersion": 99, "id": "p-zoom", "name": "Zoom", "warp": true }""";
	private const string Damaged = """
		{
		  "formatVersion": 1,
		  "id": "p-zoom"
		  "name": "Zoom"
		}
		""";

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks unreadable").FullName;
	private readonly ManualTimers _Clock = new();
	private readonly ProfileStore _Store;
	private readonly List<string> _Shown = [];
	private readonly List<JsonElement> _Events = [];
	private readonly EditorSession _Session;

	public UnreadableProfileTests()
	{
		_Store = new(new(_Folder), static () => null) { Clock = _Clock };
		_Session = new(_Store, "secret") { Services = new() { ShowFile = _Shown.Add }, Push = text => _Events.Add(JsonElement.Parse(text)) };
		_Session.Handle(EditorHello.Text);
	}

	public void Dispose()
	{
		_Session.Dispose();
		Directory.Delete(_Folder, recursive: true);
	}

	private string PathOf(string file) => Path.Combine(_Folder, file);
	private string Put(string file, string text)
	{
		File.WriteAllText(PathOf(file), text);
		return PathOf(file);
	}

	private JsonElement Ask(string type, params (string Name, JsonNode? Value)[] values)
	{
		var request = new JsonObject { ["type"] = type, ["id"] = 2 };
		foreach (var (name, value) in values)
		{
			request[name] = value;
		}

		return JsonElement.Parse(_Session.Handle(request.ToJsonString()));
	}

	private static string? Code(JsonElement reply) => reply.TryGetProperty("code", out var code) ? code.GetString() : null;

	private static UnreadableProfile Of(string json) => ProfileCatalog.Entry("Zoom.json", json)!.Unreadable!;

	private static string With(string more) => $$"""
		{
		  "formatVersion": 1, "id": "p-zoom", "name": "Zoom", "layers": [ { "id": "main" } ],
		  {{more}}
		}
		""";

	/// <summary>Only a file that says so itself comes from a newer version: by its format, or with a kind that is unknown here and nothing else that is wrong.</summary>
	[Theory]
	[InlineData(""" "routes": [ { "kind": "warp", "id": "r", "x": 1 } ] """)]
	[InlineData(""" "routes": [ { "id": "r", "x": 1, "kind": "warp" }, { "kind": "drive", "id": "s" } ] """)]
	[InlineData(""" "routes": [ { "kind": "axis", "id": "r", "source": { "kind": "brain" } } ] """)]
	[InlineData(""" "computed": { "a": { "type": "x" } }, "routes": [ { "kind": "warp" } ] """, false)]
	[InlineData(""" "routes": [ { "kind": "warp" } ], "warp": 1 """, false)]
	[InlineData(""" "routes": [ { "kind": "warp" }, { "id": "r" } ] """, false)]
	[InlineData(""" "routes": [ { "kind": "axis", "warp": 1 } ] """, false)]
	[InlineData(""" "routes": [ { "id": "r" } ] """, false)]
	[InlineData(""" "routes": [ { "kind": 7 } ] """, false)]
	public void AKindThatIsUnknown_IsFromANewerVersion_IfNothingElseIsWrong(string more, bool isNewer = true)
	{
		var file = Of(With(more));

		Assert.Equal(isNewer ? UnreadableKind.Newer : UnreadableKind.Damaged, file.Kind);
		Assert.Equal(("p-zoom", "Zoom"), (file.ProfileId, file.Name));
	}

	[Fact]
	public void AHigherFormat_IsFromANewerVersion()
	{
		var file = Of(Newer);

		Assert.Equal((UnreadableKind.Newer, "Zoom", "p-zoom"), (file.Kind, file.Name, file.ProfileId));
		Assert.Contains("format 99", file.Reason);
	}

	/// <summary>The reason is a sentence with the line, which counts from 1. What the reader of the file says goes with it, without the places behind its sentence.</summary>
	[Theory]
	[InlineData(Damaged, "There is a mistake in line 4 or just before it.", "'\"' is invalid after a value. Expected either ',', '}', or ']'.", "p-zoom")]
	[InlineData("", "The file is empty.", null, null)]
	[InlineData(" \n", "The file is empty.", null, null)]
	[InlineData("[]", "This is not a SharpSticks profile: \"formatVersion\" is missing.", null, null)]
	[InlineData("{ \"formatVersion\": 1,\n \"name\": \"Zoom\" }", "“id” is missing.", "missing required properties including: 'id'", "Zoom.json")]
	[InlineData("{ \"formatVersion\": 1, \"id\": \"p-zoom\",\n \"routes\": [\n  null ] }", "Line 3: There is null instead of a value at routes[0].", "null", "p-zoom")]
	[InlineData("{ \"formatVersion\": 1, \"id\": \"p-zoom\",\n \"layers\": [\n  { \"id\": \"main\" },\n  { \"id\": \"b\",\n \"warp\": 1 } ] }", "Line 5: There is something at layers[1].warp that this version doesn’t understand.", "could not be mapped", "p-zoom")]
	[InlineData("{ \"formatVersion\": 1, \"id\": \"p-zoom\", \"curves\": { \"m\": {\n \"kind\": \"curve\",\n \"exponent\": \"high\" } } }", "The value of “exponent” in line 3 can’t be used.", "could not be converted", "p-zoom")]
	[InlineData("{ \"formatVersion\": 1, \"id\": \"p-zoom\", \"layers\": [ {\n \"id\": null } ] }", "The value of “id” in line 2 can’t be used.", "null", "p-zoom")]
	public void WhatIsDamaged_SaysWhereAndWhy(string json, string reason, string? detail, string? id)
	{
		var file = Of(json);

		Assert.Equal((UnreadableKind.Damaged, reason), (file.Kind, file.Reason));
		if (detail is null)
		{
			Assert.Null(file.Detail);
		}
		else
		{
			Assert.Contains(detail, file.Detail);
			Assert.DoesNotContain("LineNumber", file.Detail);
		}

		// What is in front of the damage is still known, and the rest goes by the file.
		Assert.Equal(id ?? "Zoom.json", file.Id);
		Assert.Equal("Zoom", file.Name);
	}

	[Fact]
	public void ThePage_GetsThem_WithEveryList()
	{
		_Store.Create("Good", Json(ButtonRoute));
		var path = Put("Zoom 2.json", Damaged);
		Put("newer.json", Newer.Replace("p-zoom", "p-newer"));
		Put("library.json", """{ "formatVersion": 1, "fileKind": "devices", "devices": {} }""");

		var reply = Ask("profiles.get");

		Assert.Equal(["test"], reply.GetProperty("profiles").EnumerateArray().Select(static profile => profile.GetProperty("profile").GetString()));
		var files = reply.GetProperty("unreadable").EnumerateArray().ToDictionary(static file => file.GetProperty("file").GetString()!);
		Assert.Equal(["Zoom 2.json", "newer.json"], files.Keys.Order(StringComparer.Ordinal));
		var damaged = files["Zoom 2.json"];
		Assert.Equal(("p-zoom", "Zoom 2", path, "damaged", "There is a mistake in line 4 or just before it."),
			(damaged.GetProperty("profile").GetString(), damaged.GetProperty("name").GetString(), damaged.GetProperty("path").GetString(), damaged.GetProperty("why").GetString(), damaged.GetProperty("reason").GetString()));
		Assert.Equal("newer", files["newer.json"].GetProperty("why").GetString());
	}

	/// <summary>It is the device library, or was meant to be one, and no profile.</summary>
	[Fact]
	public void ADeviceFile_IsNotAmongThem()
	{
		Put("My devices.devices.json", "{ half of");
		Assert.Empty(_Store.Unreadable());
		Assert.Equal("My devices.devices.json", _Store.LibraryFile());
	}

	/// <summary>Nobody gets the path without the key.</summary>
	[Fact]
	public void WithoutAHello_NobodyHearsOfThem()
	{
		Put("Zoom.json", Damaged);
		using var stranger = new EditorSession(_Store, "secret") { Services = new() { ShowFile = _Shown.Add } };

		foreach (var type in (string[])["profiles.get", "profile.showFile", "profile.renew"])
		{
			var reply = stranger.Handle($$"""{ "type": "{{type}}", "id": 1, "profile": "p-zoom" }""");
			Assert.Equal("hello.missing", Code(JsonElement.Parse(reply)));
			Assert.DoesNotContain("Zoom", reply);
		}

		Assert.Empty(_Shown);
	}

	/// <summary>Nothing that is done with a profile finds one of them, and their files stay as they are.</summary>
	[Fact]
	public void NobodyWritesToThem()
	{
		var path = Put("Zoom.json", Newer);

		foreach (var type in (string[])["profile.get", "profile.apply", "draft.save", "branch.create", "version.save", "profile.run"])
		{
			Assert.NotNull(Code(Ask(type, ("profile", "p-zoom"), ("branch", "main"), ("name", "x"), ("baseRevision", 1), ("serial", 1), ("document", JsonNode.Parse(Json(ButtonRoute))))));
		}

		Assert.Equal("profile.unknown", Code(Ask("profile.create", ("name", "Copy"), ("copyOf", "p-zoom"))));
		Assert.NotNull(Code(Ask("profile.newId", ("file", "Zoom.json"))));
		Assert.Throws<ProfileException>(() => _Store.Write("p-zoom", Json(ButtonRoute)));
		Assert.Throws<ProfileException>(() => _Store.Save("p-zoom", Json(ButtonRoute)));
		Assert.Equal(Newer, File.ReadAllText(path));
		Assert.Equal([path], Directory.GetFiles(_Folder, "*.json"));
	}

	/// <summary>Neither the file nor the name of an import is taken twice.</summary>
	[Fact]
	public void ANewProfile_NeverGetsTheirFile()
	{
		var path = Put(ProfileFileName.For("Zoom"), Damaged);

		Assert.Null(Code(Ask("profile.create", ("name", "Zoom"))));
		Assert.Null(Code(Ask("profile.import", ("text", Json(ButtonRoute).Replace("Test profile", "Zoom")))));

		Assert.Equal(Damaged, File.ReadAllText(path));
		Assert.Equal(["Zoom", "Zoom 2"], _Store.List().Select(static profile => profile.Name).Order(StringComparer.Ordinal));
		Assert.DoesNotContain(_Store.List(), profile => profile.File == Path.GetFileName(path));
	}

	/// <summary>A copy that was damaged later has the id of the good one, which can still be started. An address can only mean that one.</summary>
	[Fact]
	public void ADamagedCopy_GoesByItsFile_AndLeavesTheOtherAlone()
	{
		_Store.Create("Good", Json(ButtonRoute));
		Put("copy.json", """{ "formatVersion": 1, "id": "TEST", "name": "Good" """);
		Put("other.json", Damaged);
		Put("another.json", Damaged);

		Assert.Empty(Assert.Single(_Store.List()).Twins);
		Assert.Equal(["another.json", "copy.json", "other.json"], _Store.Unreadable().Select(static file => file.Id).Order(StringComparer.Ordinal));
	}

	/// <summary>The page names the file as the list does. Whatever else it says leads nowhere.</summary>
	[Fact]
	public void ShowInFolder_OnlyShowsWhatIsInTheList()
	{
		_Store.Create("Good", Json(ButtonRoute));
		var zoom = Put("Zoom.json", Damaged);
		var broken = Put("broken.json", "{");
		File.WriteAllText(Path.Combine(Directory.CreateDirectory(PathOf("sub")).FullName, "inner.json"), "{");

		Assert.Null(Code(Ask("profile.showFile", ("profile", "p-zoom"))));
		Assert.Null(Code(Ask("profile.showFile", ("profile", "broken.json"))));
		Assert.Equal([zoom, broken], _Shown);
		foreach (var other in (string[])["test", "Zoom.json", zoom, "sub/inner.json", @"sub\inner.json", @"..\x.json", "*", ""])
		{
			Assert.NotNull(Code(Ask("profile.showFile", ("profile", other))));
		}

		File.Delete(zoom);
		Assert.Equal("file.missing", Code(Ask("profile.showFile", ("profile", "p-zoom"))));
		Assert.Equal(2, _Shown.Count);
	}

	/// <summary>The Explorer reads its command line itself, and a comma would end a path without quotes.</summary>
	[Fact]
	public void TheExplorer_GetsThePathInQuotes() => Assert.Equal("""/select,"C:\my profiles\a, b.json" """.TrimEnd(), CodePrograms.SelectArguments(@"C:\my profiles\a, b.json"));

	/// <summary>Whatever becomes of the file, the page gets the new list.</summary>
	[Fact]
	public void EveryChange_IsTold()
	{
		_Store.Create("Good", Json(ButtonRoute));
		_Session.Services.Sessions.NoticeFiles(_Store);

		Assert.Equal((1, "damaged"), Told(() => Put("Zoom.json", Damaged)));
		Assert.Equal((1, "newer"), Told(() => Put("Zoom.json", Newer)));
		Assert.Null(Told(static () => { }));
		Assert.Equal((2, null), Told(() => Put("Zoom.json", Newer.Replace("99", "1").Replace(", \"warp\": true", ""))));
		Assert.Equal((1, "damaged"), Told(() => Put("Zoom.json", "{")));
		Assert.Equal((1, null), Told(() => File.Delete(PathOf("Zoom.json"))));

		(int Profiles, string? Why)? Told(Action change)
		{
			_Events.Clear();
			change();
			_Session.Services.Sessions.NoticeFiles(_Store);
			if (_Events.Where(static message => message.GetProperty("type").GetString() == "profiles.changed").ToList() is not [var message])
			{
				return null;
			}

			return (message.GetProperty("profiles").GetArrayLength(), message.GetProperty("unreadable").EnumerateArray().Select(static file => file.GetProperty("why").GetString()).SingleOrDefault());
		}
	}

	/// <summary>Windows doesn't say when another program lets go of a file, so the app looks for it by itself.</summary>
	[Fact]
	public async Task AFileThatSomebodyHolds_ComesBackByItself()
	{
		if (!OperatingSystem.IsWindows())
		{
			return;
		}

		var path = Put("Zoom.json", Json(ButtonRoute));
		ProfileFolderWatcher watcher;
		using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
		{
			watcher = new(new(_Folder), _Store, () => _Session.Services.Sessions.NoticeFiles(_Store));
			Assert.Empty(_Store.List());
			var file = Assert.Single(_Store.Unreadable());
			Assert.Equal((UnreadableKind.NoAccess, "Zoom", "Zoom.json"), (file.Kind, file.Name, file.Id));
			Assert.True(_Store.HasToLookAgain);
		}

		using (watcher)
		{
			using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
			limit.CancelAfter(Patience.Limit);
			while (_Store.HasToLookAgain)
			{
				await Task.Delay(20, limit.Token);
			}
		}

		Assert.Equal("test", Assert.Single(_Store.List()).Id);
		Assert.Empty(_Store.Unreadable());
	}

	private string? Offered() => Ask("profiles.get").GetProperty("unreadable").EnumerateArray().Select(static file => file.TryGetProperty("version", out var version) ? version.GetString() : null).Single();
	private string[] Aside(string id) => Directory.Exists(PathOf($"versions/{id}")) ? [..Directory.GetFiles(PathOf($"versions/{id}"), "unreadable-*").Select(File.ReadAllText)] : [];
	private static string Named(string name) => Json(ButtonRoute).Replace("Test profile", name);

	/// <summary>The newest version of the branch that runs, if that can be read. The damaged file is kept, and none of the versions is touched.</summary>
	[Fact]
	public void ADamagedProfile_CanBecomeItsNewestVersionAgain()
	{
		_Store.Create("Zoom", Named("One"));
		_Store.Write("test", Named("Two"));
		_Store.Write("test", Named("Three"));
		var path = _Store.Find("test")!.Path;
		var newest = _Store.Versions("test").MaxBy(static version => version.SavedAt)!;
		var second = _Store.Versions("test").OrderByDescending(static version => version.SavedAt).ElementAt(1);
		File.WriteAllText(path, "{ broken");

		Assert.Equal(newest.Version, Offered());
		// This one is damaged too.
		File.WriteAllText(PathOf($"versions/test/{newest.Version}.json"), "{");
		Assert.Equal(second.Version, Offered());

		// Only what is offered.
		Assert.Equal("profile.changed", Code(Ask("profile.renew", ("profile", "test"), ("version", newest.Version))));
		Assert.Equal("request.invalid", Code(Ask("profile.renew", ("profile", "test"), ("version", @"..\..\Zoom"))));
		Assert.Equal("{ broken", File.ReadAllText(path));
		Assert.Empty(Aside("test"));

		_Events.Clear();
		Assert.Null(Code(Ask("profile.renew", ("profile", "test"), ("version", second.Version))));

		Assert.Equal("Two", Assert.Single(_Store.List()).Name);
		Assert.Equal(Named("Two"), File.ReadAllText(path));
		Assert.Equal(["{ broken"], Aside("test"));
		Assert.Contains(_Events, static message => message.GetProperty("type").GetString() == "profiles.changed" && message.GetProperty("unreadable").GetArrayLength() == 0);
		// There is nothing damaged anymore.
		Assert.Equal("profile.changed", Code(Ask("profile.renew", ("profile", "test"), ("version", second.Version))));
		Assert.Equal(Named("Two"), File.ReadAllText(path));

		// The next time, the first one that was kept stays.
		File.WriteAllText(path, "{ again");
		Look(1);
		Assert.Null(Code(Ask("profile.renew", ("profile", "test"), ("version", Offered()))));
		Assert.Equal(["{ again", "{ broken"], Aside("test").Order(StringComparer.Ordinal));
	}

	private void Look(double after = 0)
	{
		_Clock.Pass(TimeSpan.FromSeconds(after));
		_Session.Services.Sessions.NoticeFiles(_Store);
	}

	/// <summary>
	/// What the file was before it broke becomes a version, with no page open and whatever is in the file now, also if it is broken in
	/// one way after the other. But not while a program may only be in the middle of saving it.
	/// </summary>
	[Fact]
	public void TheLastGoodState_IsKeptAsAVersion_OnceTheFileStaysBroken()
	{
		_Session.Dispose();
		_Store.Create("Zoom", Named("One"));
		Look();
		var path = _Store.Find("test")!.Path;

		// Saved in two steps, again and again.
		foreach (var name in (string[])["Two", "Three", "Four"])
		{
			File.WriteAllText(path, "{ half");
			Look(1);
			Assert.True(_Store.HasToLookAgain);
			Look(1);
			File.WriteAllText(path, Named(name));
			Look(1);
			Assert.False(_Store.HasToLookAgain);
		}

		Assert.Empty(_Store.Versions("test"));

		File.WriteAllText(path, "{ broken");
		Look();
		Look(2);
		Assert.Empty(_Store.Versions("test"));
		File.WriteAllText(path, Newer);
		Look(1);

		var version = Assert.Single(_Store.Versions("test"));
		Assert.Equal(Named("Four"), _Store.ReadVersion("test", version));
		Assert.False(_Store.HasToLookAgain);
		File.WriteAllText(path, "{ again");
		Look(10);
		Assert.Equal(version, Assert.Single(_Store.Versions("test")));
		Assert.Equal(version, _Store.VersionFor("test"));

		// It was that state already, so there is nothing new to keep.
		File.WriteAllText(path, Named("Four"));
		Look();
		File.WriteAllText(path, "{ once more");
		Look();
		Look(10);
		Assert.Single(_Store.Versions("test"));
	}

	/// <summary>The page is told of the version when there is one. It doesn't ask for the list again and again.</summary>
	[Fact]
	public void TheVersion_IsTold()
	{
		_Store.Create("Zoom", Named("One"));
		Look();
		File.WriteAllText(_Store.Find("test")!.Path, "{");
		Look();
		Assert.Null(Told());
		_Events.Clear();
		Look(3);

		Assert.Equal(_Store.VersionFor("test")!.Version, Told());
		_Events.Clear();
		Look(3);
		Assert.Empty(_Events);

		string? Told() => Assert.Single(_Events, static message => message.GetProperty("type").GetString() == "profiles.changed")
			.GetProperty("unreadable")[0].TryGetProperty("version", out var version) ? version.GetString() : null;
	}

	/// <summary>What wasn't stored yet when the file broke stays a draft, and the broken file stays as it is. With the last good state back, it goes on from there.</summary>
	[Fact]
	public void Edits_AreKeptAsADraft()
	{
		_Store.Create("Zoom", Named("One"));
		Look();
		var path = _Store.Find("test")!.Path;
		var open = Ask("profile.get", ("profile", "test"));
		File.WriteAllText(path, "{ broken");

		var reply = Save(open.GetProperty("serial").GetInt64(), "Two");
		Assert.Null(Code(reply));
		Assert.False(reply.TryGetProperty("stored", out _));
		Assert.Null(Code(Save(reply.GetProperty("serial").GetInt64(), "Three")));
		Assert.Equal("{ broken", File.ReadAllText(path));
		Assert.Equal("profile.unknown", Code(Ask("profile.get", ("profile", "test"))));

		Look(3);
		Assert.Null(Code(Ask("profile.renew", ("profile", "test"), ("version", Offered()))));
		Assert.Equal(Named("One"), File.ReadAllText(path));
		var draft = Ask("profile.get", ("profile", "test")).GetProperty("draft");
		Assert.Equal("Three", draft.GetProperty("document").GetProperty("name").GetString());
		Assert.Equal(open.GetProperty("revision").GetInt32(), draft.GetProperty("baseRevision").GetInt32());

		JsonElement Save(long serial, string name) => Ask("draft.save", ("profile", "test"), ("branch", BranchList.MainId), ("baseRevision", open.GetProperty("revision").GetInt32()),
			("serial", serial), ("document", JsonNode.Parse(Named(name))));
	}

	/// <summary>The app was started after the file broke. The newest version is what is known of it then.</summary>
	[Fact]
	public void Edits_AreKept_AfterTheAppWasStartedAgain()
	{
		_Store.Create("Zoom", Named("One"));
		_Store.Write("test", Named("Two"));
		File.WriteAllText(_Store.Find("test")!.Path, Damaged.Replace("p-zoom", "test"));
		var store = new ProfileStore(new(_Folder), static () => null) { Clock = _Clock };
		using var session = new EditorSession(store, "secret");
		session.Handle(EditorHello.Text);

		var reply = JsonElement.Parse(session.Handle($$"""{ "type": "draft.save", "id": 1, "profile": "test", "baseRevision": 1, "document": {{Named("Three")}} }"""));

		Assert.Null(Code(reply));
		Assert.Contains("Three", store.ReadDraft("test", BranchList.MainId));
	}

	/// <summary>
	/// Nothing but the user ever deletes it: neither the limits of the versions, nor deleting versions and branches. The app has no
	/// way to delete a profile, and if its file is gone, the folder with its versions stays.
	/// </summary>
	[Fact]
	public void TheDamagedFile_IsNeverCleanedUp()
	{
		_Store.Settings.Change(static settings => settings with { KeptApplied = 1, KeptAutomatic = 1 });
		_Store.Create("Zoom", Named("One"));
		_Store.Write("test", Named("Two"));
		var path = _Store.Find("test")!.Path;
		File.WriteAllText(path, "{ broken");
		var kept = Ask("profile.renew", ("profile", "test"), ("version", Offered())).GetProperty("kept").GetString();
		Assert.Null(Code(Ask("profile.showFile", ("profile", "test"), ("kept", kept))));
		Assert.Equal([PathOf($"versions/test/unreadable-{kept}.json").Replace('/', Path.DirectorySeparatorChar)], _Shown);

		for (var number = 0; number < 5; number++)
		{
			_Store.Write("test", Named($"Applied {number}"));
			_Store.KeepVersion("test", BranchList.MainId, Named($"Automatic {number}"), null);
		}

		Assert.True(_Store.Versions("test").Length < 6);
		var other = _Store.CreateBranch("test", BranchList.MainId, "Other", Named("Two"));
		_Store.DeleteBranch("test", other);
		// The applied one can't be deleted.
		var applied = _Store.Branches("test").Branches[0].Applied;
		foreach (var version in _Store.Versions("test").Where(version => version.Version != applied))
		{
			_Store.DeleteVersion("test", version);
		}

		Assert.Equal(["{ broken"], Aside("test"));
		File.Delete(path);
		Look();
		Look(10);
		Assert.Empty(_Store.List());
		Assert.Equal(["{ broken"], Aside("test"));

		// Only a file that was kept, by its time.
		foreach (var wrong in (string[])["draft", @"..\..\x", "20201220-100000-000", ""])
		{
			Assert.Equal("file.missing", Code(Ask("profile.showFile", ("profile", "test"), ("kept", wrong))));
		}

		Assert.Single(_Shown);
	}

	/// <summary>Not a version of another branch, nor what a script gave, nor what the user has deleted.</summary>
	[Fact]
	public void OnlyAStateOfTheBranchThatRuns_IsOffered()
	{
		_Store.Create("Zoom", Named("One"));
		_Store.Write("test", Named("Two"));
		var applied = _Store.Versions("test").MaxBy(static version => version.SavedAt)!;
		var deleted = _Store.KeepVersion("test", BranchList.MainId, Named("Deleted"), "Deleted")!;
		_Store.DeleteVersion("test", deleted);
		_Store.KeepImport("test", BranchList.MainId, Named("Script"), "script.cs", "Import");
		var other = _Store.CreateBranch("test", BranchList.MainId, "Other", Named("Two"));
		_Store.KeepVersion("test", other, Named("On it"), "On it");
		File.WriteAllText(_Store.Find("test")!.Path, "{");

		Assert.Equal(applied.Version, Offered());
	}

	/// <summary>
	/// A version can be from before the profile followed the library of this PC, and name another device file. That one is neither made nor
	/// taken for the library, whether it is there or not. If it isn't, the profile follows the library: it would wait for a file that
	/// nobody has.
	/// </summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void AVersionWithAnotherDeviceFile_LeavesTheLibrary(bool isThere)
	{
		const string library = "My devices.devices.json";
		const string devices = """{ "formatVersion": 1, "fileKind": "devices", "devices": { "stick": { "name": "Stick" } } }""";
		Put(library, devices);
		_Store.Create("Zoom", Following("p-zoom", DeviceLibrary.FileName));
		_Store.Write("p-zoom", Following("p-zoom", DeviceLibrary.FileName));
		_Store.Save("p-zoom", Following("p-zoom", library));
		_Store.Create("Other", Following("p-other", library));
		Assert.Equal(library, _Store.LibraryFile());
		if (isThere)
		{
			Put(DeviceLibrary.FileName, devices.Replace("Stick", "Another"));
		}

		string[] files = [..Directory.GetFiles(_Folder, "*.devices.json")];
		var texts = files.Select(File.ReadAllText).ToArray();
		var path = _Store.Find("p-zoom")!.Path;
		File.WriteAllText(path, "{");
		Assert.Equal(library, _Store.LibraryFile());

		Assert.Null(Code(Ask("profile.renew", ("profile", "p-zoom"), ("version", Offered()))));

		if (isThere)
		{
			Assert.Equal(Following("p-zoom", DeviceLibrary.FileName), File.ReadAllText(path));
		}
		else
		{
			Assert.Equal(library, ProfileJson.Parse(File.ReadAllText(path)).DeviceFile);
		}

		Assert.Equal(library, _Store.LibraryFile());
		Assert.Equal(library, new ProfileStore(new(_Folder), static () => null).LibraryFile());
		Assert.Equal(files, Directory.GetFiles(_Folder, "*.devices.json"));
		Assert.Equal(texts, files.Select(File.ReadAllText));

		static string Following(string id, string file) =>
			$$"""{ "formatVersion": 1, "id": "{{id}}", "name": "{{id}}", "deviceFile": "{{file}}", "layers": [ { "id": "main" } ], "routes": [] }""";
	}

	/// <summary>A file from a newer version is in order, and one without a version has nothing to go back to.</summary>
	[Fact]
	public void WithoutAVersion_OrFromANewerApp_NothingIsOffered()
	{
		_Store.Create("Zoom", Named("One"));
		var path = _Store.Find("test")!.Path;
		File.WriteAllText(path, "{");
		Assert.Null(Offered());

		File.WriteAllText(path, Named("One"));
		_Store.Write("test", Named("Two"));
		var version = _Store.Versions("test").MaxBy(static version => version.SavedAt)!;
		var newer = Newer.Replace("p-zoom", "test");
		File.WriteAllText(path, newer);
		Assert.Null(Offered());
		Assert.Equal("profile.changed", Code(Ask("profile.renew", ("profile", "test"), ("version", version.Version))));
		Assert.Equal(newer, File.ReadAllText(path));
		Assert.Empty(Aside("test"));
	}

	/// <summary>Where the user was last can be in one of them.</summary>
	[Fact]
	public void TheLastPlace_IsStillKnown()
	{
		_Store.Create("Good", Json(ButtonRoute));
		var path = Put("Zoom.json", Newer.Replace("99", "1").Replace(", \"warp\": true", ""));
		Assert.Null(Code(Ask("place.save", ("profile", "test"), ("place", "profile=test"))));
		Assert.Null(Code(Ask("place.save", ("profile", "p-zoom"), ("place", "profile=p-zoom"))));
		File.WriteAllText(path, Damaged);

		using var next = new EditorSession(_Store, "secret");
		Assert.Equal(["p-zoom", "test"], LastPlace.Read(JsonElement.Parse(next.Handle(EditorHello.Text))).Select(static place => place.ProfileId));
	}

	[Theory]
	[InlineData(Newer, "Zoom (can’t run, needs a newer SharpSticks)")]
	[InlineData(Damaged, "Zoom (can’t run, can’t be read)")]
	public void TheMenu_SaysWhy(string text, string line)
	{
		Put("Zoom.json", text);
		Assert.Equal(line, Assert.Single(ProfileMenu.Of(new ProfileCatalog(_Folder).Read(), new ProfileAutomationTests.Runs(), null).Lines).Text);
	}
}
