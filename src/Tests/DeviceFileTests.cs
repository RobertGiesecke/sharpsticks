using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Shared device files as two pages on one app see them. All devices here are made up.</summary>
public sealed class DeviceFileTests : IDisposable
{
	private const string FileName = "desk.devices.json";

	private const string Devices =
		"""
		{ "formatVersion": 1, "fileKind": "devices", "devices": {
		    "stick": { "name": "Desk stick", "identities": { "windows": { "productName": "Made up", "productGuid": "0000aaaa-0000-0000-0000-504944564944" } } },
		    "pedals": { "name": "Desk pedals" } } }
		""";

	private static string Profile(string id, string name, string device = "stick", string deviceFile = FileName) =>
		$$"""
		{ "formatVersion": 1, "id": "{{id}}", "name": "{{name}}", "deviceFile": "{{deviceFile}}",
		  "outputs": { "vjoy": { "deviceId": 1, "buttonCount": 8 } }, "layers": [ { "id": "main" } ],
		  "routes": [ { "kind": "button", "id": "fire", "layer": "main", "source": { "kind": "button", "device": "{{device}}", "button": 1 },
		    "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } } ] }
		""";

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly ProfileStore _Store;
	private readonly EditorServices _Services = new();
	private readonly Page _First;
	private readonly Page _Second;
	private readonly List<string> _Followed = [];
	private ProfileEntry? _Running;
	private int _Starts;

	public DeviceFileTests()
	{
		_Store = new(new(_Folder), () => _Running) { Starts = _ => _Starts };
		File.WriteAllText(Path.Combine(_Folder, FileName), Devices);
		_Store.Create("One", Profile("one", "One"));
		_Store.Create("Two", Profile("two", "Two", device: "pedals"));
		_Store.Create("Alone", ProfileTestData.Json(ProfileTestData.ButtonRoute));
		_Services.Sessions.NoticeFiles(_Store);
		_Services.Sessions.FileChanged += _Followed.Add;
		(_First, _Second) = (new(_Store, _Services), new(_Store, _Services));
	}

	public void Dispose()
	{
		_First.Session.Dispose();
		_Second.Session.Dispose();
		Directory.Delete(_Folder, recursive: true);
	}

	private sealed class Page
	{
		private readonly List<JsonElement> _Events = [];

		public Page(IProfileStore store, EditorServices services)
		{
			Session = new(store, "secret") { Services = services, Push = text => _Events.Add(JsonElement.Parse(text)) };
			Session.Handle(EditorHello.Text);
		}

		public EditorSession Session { get; }

		public List<JsonElement> Events
		{
			get
			{
				var events = _Events.Where(static message => message.GetProperty("type").GetString() == "deviceFile.changed").ToList();
				_Events.Clear();
				return events;
			}
		}

		public JsonElement Ask(string type, params (string Name, JsonNode? Value)[] values)
		{
			var request = new JsonObject { ["type"] = type, ["id"] = 2 };
			foreach (var (name, value) in values)
			{
				request[name] = value;
			}

			return JsonElement.Parse(Session.Handle(request.ToJsonString()));
		}

		public JsonElement Save(string name, int revision, string document) =>
			Ask("deviceFile.save", ("name", name), ("baseRevision", revision), ("document", JsonNode.Parse(document)));
	}

	private static string Renamed(string name) => Devices.Replace("Desk stick", name);

	private static string? StickName(JsonElement file) => file.GetProperty("document").GetProperty("devices").GetProperty("stick").GetProperty("name").GetString();

	private string OnDisk => File.ReadAllText(Path.Combine(_Folder, FileName));

	[Fact]
	public void Get_ListsTheFiles_WithWhoUsesThem()
	{
		var file = Assert.Single(_First.Ask("deviceFiles.get").GetProperty("files").EnumerateArray());
		Assert.Equal((FileName, 1, "Desk stick"), (file.GetProperty("name").GetString(), file.GetProperty("revision").GetInt32(), StickName(file)));
		Assert.Equal(["One", "Two"], file.GetProperty("usedBy").EnumerateArray().Select(static user => user.GetProperty("name").GetString()));
	}

	[Fact]
	public void Save_WritesTheFile_AndTellsTheOtherPageOnly()
	{
		var reply = _First.Save(FileName, 1, Renamed("Renamed"));

		Assert.Equal(2, reply.GetProperty("revision").GetInt32());
		Assert.Contains("Renamed", OnDisk);
		Assert.Empty(_First.Events);
		var message = Assert.Single(_Second.Events);
		Assert.Equal((FileName, 2, "Renamed"), (message.GetProperty("name").GetString(), message.GetProperty("revision").GetInt32(), StickName(message)));
		Assert.Equal(JsonValueKind.Number, message.GetProperty("by").ValueKind);

		// The values of the profiles that use it follow, as after an edit of their own file.
		Assert.Equal(["one", "two"], _Followed.Order());
	}

	[Fact]
	public void Save_OnAnOlderRevision_IsRefused()
	{
		_First.Save(FileName, 1, Renamed("First"));

		var reply = _Second.Save(FileName, 1, Renamed("Second"));

		Assert.Equal("deviceFile.stale", reply.GetProperty("code").GetString());
		Assert.Contains("First", OnDisk);
		Assert.Equal("reply", _Second.Save(FileName, 2, Renamed("Second")).GetProperty("type").GetString());
		Assert.Contains("Second", OnDisk);
	}

	[Fact]
	public void Save_OfTheSameContent_ChangesNothing()
	{
		var reply = _First.Save(FileName, 1, Devices);
		Assert.Equal(1, reply.GetProperty("revision").GetInt32());
		Assert.Empty(_Second.Events);
		Assert.Empty(_Followed);
	}

	[Theory]
	[InlineData("../evil.devices.json")]
	[InlineData("C:\\evil.devices.json")]
	[InlineData("missing.devices.json")]
	[InlineData("One.sharpsticks.json")]
	public void Save_ReachesNothingButDeviceFiles(string name)
	{
		var reply = _First.Save(name, 1, Devices);
		Assert.Equal("deviceFile.unknown", reply.GetProperty("code").GetString());
		Assert.Contains("\"id\": \"one\"", File.ReadAllText(Path.Combine(_Folder, "One.sharpsticks.json")));
	}

	[Fact]
	public void Save_NeedsADeviceFile()
	{
		var reply = _First.Save(FileName, 1, Profile("one", "One"));
		Assert.Equal("error", reply.GetProperty("type").GetString());
		Assert.Contains("Desk stick", OnDisk);
	}

	[Fact]
	public void Create_NamesTheFileAfterTheText_AndNeverReplacesOne()
	{
		var first = _First.Ask("deviceFile.create", ("name", "Desk"), ("document", JsonNode.Parse(Renamed("New"))));
		var second = _First.Ask("deviceFile.create", ("name", "../Desk"), ("document", JsonNode.Parse(Devices)));

		Assert.Equal("Desk 2.devices.json", first.GetProperty("name").GetString());
		Assert.Equal("_Desk.devices.json", second.GetProperty("name").GetString());
		Assert.Contains("Desk stick", OnDisk);
		Assert.Equal(["Desk 2.devices.json", "_Desk.devices.json"], _Second.Events.Select(static message => message.GetProperty("name").GetString()));
		Assert.Equal(3, _First.Ask("deviceFiles.get").GetProperty("files").GetArrayLength());
	}

	[Fact]
	public void ChangedByAnotherProgram_TellsBoth_WithANewRevision()
	{
		File.WriteAllText(Path.Combine(_Folder, FileName), Renamed("By hand"));

		_Services.Sessions.NoticeFiles(_Store);
		_Services.Sessions.NoticeFiles(_Store);

		foreach (var page in (Page[])[_First, _Second])
		{
			var message = Assert.Single(page.Events);
			Assert.Equal(("By hand", 2, JsonValueKind.Null), (StickName(message), message.GetProperty("revision").GetInt32(), message.GetProperty("by").ValueKind));
		}

		Assert.Equal(["one", "two"], _Followed.Order());
		Assert.Equal("deviceFile.stale", _First.Save(FileName, 1, Renamed("Mine")).GetProperty("code").GetString());
	}

	[Fact]
	public void DeletedByAnotherProgram_IsToldAsRemoved()
	{
		File.Delete(Path.Combine(_Folder, FileName));
		_Services.Sessions.NoticeFiles(_Store);

		var message = Assert.Single(_First.Events);
		Assert.True(message.GetProperty("removed").GetBoolean());
		Assert.False(message.TryGetProperty("document", out _));

		// The profiles still open, with an error.
		var profile = _First.Ask("profile.get", ("profile", "one"));
		Assert.Equal(FileName, profile.GetProperty("document").GetProperty("deviceFile").GetString());
		Assert.Contains(profile.GetProperty("problems").EnumerateArray(), static problem => problem.GetProperty("path").GetString() == "deviceFile");
	}

	[Fact]
	public void BrokenByAnotherProgram_IsToldWithTheReason()
	{
		File.WriteAllText(Path.Combine(_Folder, FileName), """{ "formatVersion": 1, "fileKind": "devices", "devices": 5 }""");
		_Services.Sessions.NoticeFiles(_Store);

		var message = Assert.Single(_First.Events);
		Assert.False(message.TryGetProperty("document", out _));
		Assert.NotEmpty(message.GetProperty("message").GetString()!);
	}

	[Fact]
	public void Uses_ListsTheProfilesThatNameTheDevice_AlsoInEditsThatWait()
	{
		Assert.Equal(["One"], Users("stick"));
		Assert.Equal(["Two"], Users("pedals"));
		Assert.Empty(Users("other"));

		// A draft with an error stays next to the profile.
		var known = _First.Ask("profile.get", ("profile", "two"));
		var draft = JsonNode.Parse(Profile("two", "Two", device: "stick"))!;
		draft["routes"]!.AsArray().Add(JsonNode.Parse("""{ "kind": "unsupported", "id": "u", "layer": "main", "description": "x" }"""));
		_First.Ask("draft.save", ("profile", "two"), ("baseRevision", known.GetProperty("revision").GetInt32()), ("serial", known.GetProperty("serial").GetInt64()), ("document", draft));
		Assert.Equal(["One", "Two"], Users("stick"));

		List<string?> Users(string device) =>
		[
			.._First.Ask("deviceFile.uses", ("name", FileName), ("device", device)).GetProperty("profiles").EnumerateArray().Select(static profile => profile.GetProperty("name").GetString()),
		];
	}

	[Fact]
	public void AVersion_RecordsTheDevicesItUsed()
	{
		var known = _First.Ask("profile.get", ("profile", "one"));
		var applied = _First.Ask("profile.apply", ("profile", "one"), ("baseRevision", known.GetProperty("revision").GetInt32()), ("serial", known.GetProperty("serial").GetInt64()),
			("document", JsonNode.Parse(Profile("one", "One renamed"))));
		Assert.Equal("reply", applied.GetProperty("type").GetString());

		// The file loses the device afterwards.
		_First.Save(FileName, 1, """{ "formatVersion": 1, "fileKind": "devices", "devices": { "pedals": { "name": "Desk pedals" } } }""");

		var versions = _First.Ask("versions.list", ("profile", "one")).GetProperty("versions").EnumerateArray().ToList();
		Assert.NotEmpty(versions);
		foreach (var listed in versions)
		{
			var version = _First.Ask("versions.get", ("profile", "one"), ("version", listed.GetProperty("version").GetString()));
			var used = Assert.Single(version.GetProperty("usedDevices").GetProperty("devices").EnumerateObject());
			Assert.Equal(("stick", "Desk stick"), (used.Name, used.Value.GetProperty("name").GetString()));
			Assert.Equal("Made up", used.Value.GetProperty("identities").GetProperty("windows").GetProperty("productName").GetString());
		}

		// One with its own devices records none.
		var alone = _First.Ask("profile.get", ("profile", "test"));
		_First.Ask("profile.apply", ("profile", "test"), ("baseRevision", alone.GetProperty("revision").GetInt32()), ("serial", alone.GetProperty("serial").GetInt64()),
			("document", JsonNode.Parse(ProfileTestData.Json(ProfileTestData.ButtonRoute).Replace("Test profile", "Renamed"))));
		var own = _First.Ask("versions.list", ("profile", "test")).GetProperty("versions").EnumerateArray().First();
		Assert.False(_First.Ask("versions.get", ("profile", "test"), ("version", own.GetProperty("version").GetString())).TryGetProperty("usedDevices", out _));
	}

	[Fact]
	public void TheListOfProfiles_HasNoDeviceFiles()
	{
		var names = _First.Ask("profiles.get").GetProperty("profiles").EnumerateArray().Select(static profile => profile.GetProperty("name").GetString());
		Assert.Equal(["One", "Test profile", "Two"], names.Order());
	}

	private bool HasDevicesPending(string profile) =>
		_First.Ask("profile.get", ("profile", profile)).TryGetProperty("devicesPending", out var pending) && pending.GetBoolean();

	[Fact]
	public void ARunningProfile_IsToldThatItsDevicesAreNewer_UntilItIsStartedAgain()
	{
		(_Running, _Starts) = (_Store.Find("one"), 1);
		Assert.False(HasDevicesPending("one"));

		_First.Save(FileName, 1, Renamed("Renamed"));

		// Also for a page that is opened only now.
		Assert.True(HasDevicesPending("one"));
		Assert.False(HasDevicesPending("two"));

		// Apply starts it again, with the file as it is.
		_Starts = 2;
		Assert.False(HasDevicesPending("one"));

		// Back to what it was started with: nothing to apply.
		_First.Save(FileName, 2, Renamed("Other"));
		Assert.True(HasDevicesPending("one"));
		_First.Save(FileName, 3, Renamed("Renamed"));
		Assert.False(HasDevicesPending("one"));

		_Running = null;
		_First.Save(FileName, 4, Renamed("Stopped"));
		Assert.False(HasDevicesPending("one"));
	}

	/// <summary>The start of another profile is no start of this one.</summary>
	[Fact]
	public void APausedProfile_IsToldThatItsDevicesAreNewer_Too()
	{
		ProfileEntry[] paused = [];
		var starts = new Dictionary<string, int>();
		var store = new ProfileStore(new(_Folder), () => _Running) { Paused = () => [..paused], Starts = path => starts.GetValueOrDefault(path) };
		(_Running, starts[store.Find("one")!.Path]) = (store.Find("one"), 1);
		Assert.False(store.RunsWithOlderDevices("one"));

		paused = [store.Find("one")!];
		(_Running, starts[store.Find("two")!.Path]) = (store.Find("two"), 1);
		File.WriteAllText(Path.Combine(_Folder, FileName), Devices.Replace("Desk stick", "Renamed"));
		Assert.True(store.RunsWithOlderDevices("one"));

		starts[paused[0].Path] = 2;
		Assert.False(store.RunsWithOlderDevices("one"));
	}

	// ---- A profile that differs in single things ----

	private const string OwnName = """ "devices": { "stick": { "name": "Mine", "buttons": { "1": { "name": "Fire" }, "2": null } } }, "outputs" """;

	private JsonElement Apply(string profile, string document)
	{
		var known = _First.Ask("profile.get", ("profile", profile));
		return _First.Ask("profile.apply", ("profile", profile), ("baseRevision", known.GetProperty("revision").GetInt32()), ("serial", known.GetProperty("serial").GetInt64()),
			("document", JsonNode.Parse(document)));
	}

	[Fact]
	public void WhatTheProfileSetsItself_IsKept_AndHidesAChangeOfTheFile()
	{
		var text = Profile("one", "One").Replace("\"outputs\"", OwnName);
		Assert.Equal("reply", Apply("one", text).GetProperty("type").GetString());

		// Written as it was sent, and still there for the next page.
		var read = _Second.Ask("profile.get", ("profile", "one"));
		Assert.True(JsonNode.DeepEquals(JsonNode.Parse(text), JsonNode.Parse(read.GetProperty("document").GetRawText())));
		Assert.Contains("Desk stick", OnDisk);

		(_Running, _Starts) = (_Store.Find("one"), 1);
		Assert.False(HasDevicesPending("one"));
		_First.Save(FileName, 1, Renamed("Renamed"));
		Assert.False(HasDevicesPending("one"));

		// Something that it doesn't set.
		_First.Save(FileName, 2, Renamed("Renamed").Replace("Made up", "Made up again"));
		Assert.True(HasDevicesPending("one"));
	}

	private static List<string> Names(JsonElement reply, string list, string? number = null) =>
		[..reply.GetProperty(list).EnumerateArray().Select(profile => profile.GetProperty("name").GetString() + (number is null ? "" : $" {profile.GetProperty(number).GetInt32()}"))];

	[Fact]
	public void Uses_SaysWhoFollowsTheFile_InTheDevice_AndInOneThingOfIt()
	{
		Apply("one", Profile("one", "One").Replace("\"outputs\"", OwnName));
		var stick = _First.Ask("deviceFile.uses", ("name", FileName), ("device", "stick"));
		Assert.Equal(["One 1"], Names(stick, "profiles", "uses"));
		Assert.Equal(["One", "Two"], Names(stick, "follows"));

		// One sets the name itself, and has removed that of a button. It doesn't have the pedals.
		Assert.Equal(["Two"], Follows("stick", "name"));
		Assert.Equal(["Two"], Follows("stick", "buttons.2"));
		Assert.Equal(["One", "Two"], Follows("stick", "buttons.3"));
		Assert.Equal(["Two"], Follows("pedals", null));
		Assert.Equal("request.invalid", _First.Ask("deviceFile.uses", ("name", FileName), ("device", "stick"), ("thing", "colour")).GetProperty("code").GetString());

		List<string> Follows(string device, string? thing) => Names(_First.Ask("deviceFile.uses", ("name", FileName), ("device", device), ("thing", thing)), "follows");
	}

	[Fact]
	public void Uses_CountsTheRoutesThatAChangeOfTheFileConcerns()
	{
		static string Axis(string id, string name) => Profile(id, name).Replace("\"routes\": [", """ "routes": [ { "kind": "axis", "id": "roll", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "x" }, "target": { "output": "vjoy", "axis": "x" } }, """)
			.Replace("\"buttonCount\": 8", "\"buttonCount\": 8, \"axes\": [\"x\"]");
		Assert.Equal("reply", Apply("one", Axis("one", "One")).GetProperty("type").GetString());
		Assert.Equal("reply", Apply("two", Axis("two", "Two").Replace("\"outputs\"", """ "devices": { "stick": { "axes": { "x": { "neutral": { "kind": "min" } } } } }, "outputs" """)).GetProperty("type").GetString());

		var moved = Devices.Replace("\"name\": \"Desk stick\"", "\"name\": \"Desk stick\", \"axes\": { \"x\": { \"neutral\": { \"kind\": \"max\" } } }");
		Assert.Equal(["One 1"], Names(_First.Ask("deviceFile.uses", ("name", FileName), ("document", JsonNode.Parse(moved))), "profiles", "routes"));
		Assert.Empty(Names(_First.Ask("deviceFile.uses", ("name", FileName), ("document", JsonNode.Parse(Renamed("Other")))), "profiles", "routes"));
		Assert.DoesNotContain("max", OnDisk);
	}

	[Fact]
	public void TheLibrary_IsMadeOnce()
	{
		// The device file that is there is the library already.
		Assert.Equal("deviceFile.exists", Create(_First).GetProperty("code").GetString());
		Array.ForEach(Directory.GetFiles(_Folder), File.Delete);
		_Services.Sessions.NoticeFiles(_Store);
		_ = _Second.Events;

		JsonElement Create(Page page) => page.Ask("deviceFile.create", ("name", "whatever"), ("library", true), ("document", JsonNode.Parse(Devices)));
		Assert.Equal(DeviceLibrary.FileName, Create(_First).GetProperty("name").GetString());
		Assert.Equal("deviceFile.exists", Create(_Second).GetProperty("code").GetString());
		Assert.Equal(DeviceLibrary.FileName, Assert.Single(_Second.Events).GetProperty("name").GetString());
	}

	private static ImmutableSortedDictionary<string, DeviceDto> DevicesIn(JsonElement file) => ProfileJson.ParseDevices(file.GetProperty("document").GetRawText()).Devices!;

	private static string Written(ImmutableSortedDictionary<string, DeviceDto> devices) =>
		ProfileJson.Write(new DeviceFileDocument { FormatVersion = 1, FileKind = "devices", Devices = devices });

	private static ImmutableSortedDictionary<string, DeviceDto> WithButton(ImmutableSortedDictionary<string, DeviceDto> devices, string button, string name) =>
		devices.SetItem("stick", devices["stick"] with { Buttons = (devices["stick"].Buttons ?? ImmutableSortedDictionary<string, NamedControlDto>.Empty).SetItem(button, new() { Name = name }) });

	[Fact]
	public void TwoPagesChangeTheSameDevice_BothChangesStay_AndUndoTakesBackOnlyItsOwn()
	{
		var both = DevicesIn(_First.Ask("deviceFiles.get").GetProperty("files")[0]);
		_First.Save(FileName, 1, Written(WithButton(both, "1", "First")));

		// The second page was late. It does its change again with what the event has brought.
		Assert.Equal("deviceFile.stale", _Second.Save(FileName, 1, Written(WithButton(both, "2", "Second"))).GetProperty("code").GetString());
		var before = DevicesIn(Assert.Single(_Second.Events));
		var after = WithButton(before, "2", "Second");
		_Second.Save(FileName, 2, Written(after));
		var changes = DeviceLibrary.Changes(before, after);
		Assert.Equal(["1", "2"], DevicesIn(Assert.Single(_First.Events))["stick"].Buttons!.Keys);

		_First.Save(FileName, 3, Written(WithButton(after, "1", "First again")));
		var (undone, left) = DeviceLibrary.Undo(DevicesIn(Assert.Single(_Second.Events)), changes);
		Assert.Empty(left);
		Assert.Equal("First again", Assert.Single(undone["stick"].Buttons!).Value.Name);
	}

	[Fact]
	public void AVersion_HasWhatIsOnlyInTheProfile_AndTheFileIsNoPartOfIt()
	{
		Apply("one", Profile("one", "One").Replace("\"outputs\"", OwnName));
		Apply("one", Profile("one", "One"));
		_First.Save(FileName, 1, Renamed("Renamed"));

		var documents = _First.Ask("versions.list", ("profile", "one")).GetProperty("versions").EnumerateArray()
			.Select(listed => _First.Ask("versions.get", ("profile", "one"), ("version", listed.GetProperty("version").GetString()))).ToList();
		var version = Assert.Single(documents, static version => version.GetProperty("document").TryGetProperty("devices", out _));
		Assert.Equal("stick", Assert.Single(version.GetProperty("document").GetProperty("devices").EnumerateObject()).Name);
		Assert.Equal("Mine", version.GetProperty("usedDevices").GetProperty("devices").GetProperty("stick").GetProperty("name").GetString());
		Assert.DoesNotContain("Renamed", version.GetRawText());
	}
}
