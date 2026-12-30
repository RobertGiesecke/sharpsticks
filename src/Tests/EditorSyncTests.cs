using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Two pages on one app, in which the profile runs: what one changes, the other hears of.</summary>
public sealed class EditorSyncTests : IDisposable
{
	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly ProfileStore _Store;
	private readonly EditorServices _Services = new();
	private readonly Page _First;
	private readonly Page _Second;

	public EditorSyncTests()
	{
		_Store = new(new(_Folder), () => _Store!.Find("test"));
		_Store.Create("Test", Json(ButtonRoute));
		_Services.Sessions.NoticeFiles(_Store);
		(_First, _Second) = (new(_Store, _Services), new(_Store, _Services));
	}

	public void Dispose()
	{
		_First.Session.Dispose();
		_Second.Session.Dispose();
		Directory.Delete(_Folder, recursive: true);
	}

	private static string Named(string name) => Json(ButtonRoute).Replace("Test profile", name);

	private string ProfileFile => Directory.GetFiles(_Folder, "*.json").Single();

	private sealed class Page
	{
		private readonly List<JsonElement> _Events = [];

		public Page(IProfileStore store, EditorServices services)
		{
			Session = new(store, "secret") { Services = services, Push = text => _Events.Add(JsonElement.Parse(text)) };
			Session.Handle(EditorHello.Text);
		}

		public EditorSession Session { get; }

		/// <summary>What has come since the last call, without the news about versions (<see cref="EditorSavingTests"/>).</summary>
		public List<JsonElement> Events
		{
			get
			{
				var events = _Events.Where(static message => Type(message) != "versions.changed").ToList();
				_Events.Clear();
				return events;
			}
		}

		public JsonElement Ask(string type, params (string Name, JsonNode? Value)[] values)
		{
			var request = new JsonObject { ["type"] = type, ["id"] = 2, ["profile"] = "test" };
			foreach (var (name, value) in values)
			{
				request[name] = value;
			}

			return JsonElement.Parse(Session.Handle(request.ToJsonString()));
		}

		public JsonElement Get(string? branch = null) => branch is null ? Ask("profile.get") : Ask("profile.get", ("branch", branch));

		/// <summary>Saves a draft or applies, knowing the state from <paramref name="known"/>.</summary>
		public JsonElement Send(string type, JsonElement known, string name, params (string Name, JsonNode? Value)[] more) => Ask(type,
		[
			("branch", known.GetProperty("branch").GetString()), ("baseRevision", known.GetProperty("revision").GetInt32()),
			("serial", known.GetProperty("serial").GetInt64()), ("document", JsonNode.Parse(Named(name))), ..more,
		]);
	}

	private static string? Type(JsonElement message) => message.GetProperty("type").GetString();
	private static string? NameIn(JsonElement message) => message.GetProperty("document").GetProperty("name").GetString();

	[Fact]
	public void Draft_GoesToTheOtherPageOnly()
	{
		var reply = _First.Send("draft.save", _First.Get(), "Changed");

		Assert.Empty(_First.Events);
		var message = Assert.Single(_Second.Events);
		Assert.Equal(("draft.changed", "Changed", "main"), (Type(message), NameIn(message), message.GetProperty("branch").GetString()));
		Assert.Equal(reply.GetProperty("serial").GetInt64(), message.GetProperty("serial").GetInt64());
	}

	[Fact]
	public void Draft_OfAPageThatIsBehind_IsRefused()
	{
		var known = _Second.Get();
		_First.Send("draft.save", _First.Get(), "First");

		var reply = _Second.Send("draft.save", known, "Second");

		Assert.Equal("draft.stale", reply.GetProperty("code").GetString());
		Assert.Equal("First", NameIn(_Second.Get().GetProperty("draft")));
	}

	[Fact]
	public void Draft_Discarded_TellsTheOther()
	{
		var saved = _First.Send("draft.save", _First.Get(), "Changed");
		_ = _Second.Events;

		_First.Ask("draft.discard", ("serial", saved.GetProperty("serial").GetInt64()));

		Assert.Equal(JsonValueKind.Null, Assert.Single(_Second.Events).GetProperty("document").ValueKind);
	}

	[Fact]
	public void Apply_TellsTheOther_WithTheRevisionToGoOnFrom()
	{
		_First.Send("profile.apply", _First.Get(), "Applied");

		var events = _Second.Events;
		var message = events.Single(static message => Type(message) == "profile.changed");
		Assert.Equal(("applied", "Applied"), (message.GetProperty("cause").GetString(), NameIn(message)));
		Assert.Contains(events, static message => Type(message) == "profiles.changed");

		// The next draft of the other page is one of the new state.
		_Second.Send("draft.save", message, "Later");
		Assert.Equal(JsonValueKind.Number, _First.Get().GetProperty("draft").GetProperty("baseRevision").ValueKind);
	}

	[Fact]
	public void File_ChangedOutside_TellsBoth()
	{
		File.WriteAllText(ProfileFile, Named("By hand"));

		_Services.Sessions.NoticeFiles(_Store);
		_Services.Sessions.NoticeFiles(_Store);

		foreach (var page in (Page[])[_First, _Second])
		{
			var message = page.Events.Single(static message => Type(message) == "profile.changed");
			Assert.Equal(("file", "By hand"), (message.GetProperty("cause").GetString(), NameIn(message)));
		}
	}

	[Fact]
	public void File_WrittenByTheApp_IsNoChangeFromOutside()
	{
		_First.Send("profile.apply", _First.Get(), "Applied");
		_ = _Second.Events;

		_Services.Sessions.NoticeFiles(_Store);

		Assert.Empty(_Second.Events);
	}

	[Fact]
	public void File_HalfWritten_IsStillThatProfile()
	{
		File.WriteAllText(ProfileFile, "{");
		_Services.Sessions.NoticeFiles(_Store);

		Assert.DoesNotContain(_First.Events, static message => message.TryGetProperty("removed", out var removed) && removed.GetArrayLength() > 0);
	}

	[Fact]
	public void File_Removed_TellsBoth()
	{
		File.Delete(ProfileFile);

		_Services.Sessions.NoticeFiles(_Store);

		Assert.Equal("test", Assert.Single(_Second.Events).GetProperty("removed")[0].GetString());
	}

	[Fact]
	public void Created_TellsTheOther()
	{
		_First.Ask("profile.create", ("name", "New one"));

		var message = Assert.Single(_Second.Events);
		Assert.Contains(message.GetProperty("profiles").EnumerateArray(), static profile => profile.GetProperty("name").GetString() == "New one");
	}

	[Fact]
	public void Opened_SaysHowManyOthersShowIt()
	{
		Assert.Equal(0, _First.Ask("profile.open").GetProperty("others").GetInt32());
		Assert.Equal(1, _Second.Ask("profile.open").GetProperty("others").GetInt32());
		Assert.Equal(1, Assert.Single(_First.Events).GetProperty("others").GetInt32());

		_Second.Session.Dispose();

		Assert.Equal(0, Assert.Single(_First.Events).GetProperty("others").GetInt32());
	}

	/// <summary>The second page has edited the same as the first, and puts its edits on a branch.</summary>
	private JsonElement BranchOff(string start = "Test profile") => _Second.Ask("branch.create",
		("branch", "main"), ("name", "From another window, 14:02"), ("start", JsonNode.Parse(Named(start))), ("document", JsonNode.Parse(Named("Second"))));

	[Fact]
	public void Branch_Created_LeavesTheSharedOneAlone()
	{
		_First.Send("draft.save", _First.Get(), "First");
		_ = _First.Events;

		var branch = BranchOff().GetProperty("branch").GetString()!;

		var shared = _First.Get();
		Assert.Equal(("main", "First"), (shared.GetProperty("branch").GetString(), NameIn(shared.GetProperty("draft"))));
		var own = _Second.Get(branch);
		Assert.Equal((0, "Second"), (own.GetProperty("revision").GetInt32(), NameIn(own.GetProperty("draft"))));
		Assert.Equal(JsonValueKind.Number, own.GetProperty("draft").GetProperty("baseRevision").ValueKind);
		var profile = Assert.Single(_First.Events).GetProperty("profiles")[0];
		Assert.Equal("main", profile.GetProperty("open").GetString());
		Assert.Equal(["Default", "From another window, 14:02"], profile.GetProperty("branches").EnumerateArray().Select(static other => other.GetProperty("name").GetString()));
	}

	/// <summary>The page got no answer and asks again. What was done on the branch since stays.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Branch_AskedForTwice_IsMadeOnce(bool isFromVersion)
	{
		_First.Send("profile.apply", _First.Get(), "A");
		var old = _First.Ask("versions.list").GetProperty("versions")[0].GetProperty("version").GetString();
		var first = Create("0123456789ab");
		var branch = first.GetProperty("branch").GetString()!;
		Assert.Equal("reply", Type(_First.Send("draft.save", _First.Get(branch), "Since")));

		var second = Create("0123456789ab");
		Assert.Equal((branch, true), (second.GetProperty("branch").GetString(), second.GetProperty("existed").GetBoolean()));
		Assert.Equal("Since", NameIn(_First.Get(branch).GetProperty("draft")));
		Assert.Equal(2, second.GetProperty("profiles")[0].GetProperty("branches").GetArrayLength());

		var other = Create("ba9876543210");
		Assert.NotEqual(branch, other.GetProperty("branch").GetString());
		Assert.False(other.GetProperty("existed").GetBoolean());
		Assert.Equal("request.invalid", Create("../../123456").GetProperty("code").GetString());

		JsonElement Create(string key) => isFromVersion
			? _Second.Ask("branch.create", ("key", key), ("branch", "main"), ("name", "Try"), ("version", old))
			: _Second.Ask("branch.create", ("key", key), ("branch", "main"), ("name", "Try"), ("start", JsonNode.Parse(Named("A"))), ("document", JsonNode.Parse(Named("Second"))));
	}

	[Fact]
	public void Branch_FromAVersion_ShowsThatVersion_AndTheListsSayWhereItStarts()
	{
		_First.Send("profile.apply", _First.Get(), "A");
		_First.Send("profile.apply", _First.Get(), "B");
		var versions = _First.Ask("versions.list").GetProperty("versions");
		var (newest, old) = (versions[0], versions[1].GetProperty("version").GetString());
		Assert.Equal(old, newest.GetProperty("parent").GetString());

		var reply = _Second.Ask("branch.create", ("name", "Back"), ("version", old));

		var own = _Second.Get(reply.GetProperty("branch").GetString());
		Assert.False(own.TryGetProperty("draft", out _));
		Assert.Equal(versions.GetArrayLength(), _First.Ask("versions.list").GetProperty("versions").GetArrayLength());
		Assert.Equal(old, reply.GetProperty("profiles")[0].GetProperty("branches")[1].GetProperty("from").GetString());
		Assert.Equal("reply", Type(_Second.Send("draft.save", own, "Edited")));
		Assert.Equal("B", NameIn(_First.Get()));
	}

	[Fact]
	public void Branch_FromAVersion_KeepsTheSummaryOfTheImportClosed()
	{
		_First.Send("profile.apply", _First.Get(), "A");
		var old = _First.Ask("versions.list").GetProperty("versions")[0].GetProperty("version").GetString();
		var now = JsonNode.Parse(Named("A"))!;
		now["ui"] = new JsonObject { [EditorSession.ImportDoneKey] = true };
		var state = _First.Get();
		_First.Ask("draft.save", ("branch", "main"), ("baseRevision", state.GetProperty("revision").GetInt32()), ("serial", state.GetProperty("serial").GetInt64()), ("document", now));

		var branch = _First.Ask("branch.create", ("branch", "main"), ("name", "Back"), ("version", old)).GetProperty("branch").GetString();

		var draft = _First.Get(branch).GetProperty("draft").GetProperty("document");
		Assert.True(draft.GetProperty("ui").GetProperty(EditorSession.ImportDoneKey).GetBoolean());
	}

	[Theory]
	[InlineData("20200101-000000-000", "version.unknown")]
	[InlineData("../secret", "request.invalid")]
	[InlineData(null, "request.invalid")]
	public void Branch_FromNoVersion_IsRefused(string? version, string code) =>
		Assert.Equal(code, _First.Ask("branch.create", ("name", "Back"), ("version", version)).GetProperty("code").GetString());

	[Fact]
	public void Branch_Merged_IsComparedFromThereOn_InBothDirections()
	{
		var branch = BranchOff().GetProperty("branch").GetString()!;
		var before = Compare(branch, "main");
		Assert.Equal(("Test profile", "Second"), Names(before));

		// Nothing was taken over, so the first branch is still what the other one started from.
		Assert.Equal("reply", Type(Merged(before)));

		Assert.Equal(("Second", "Second"), Names(Compare(branch, "main")));
		Assert.Equal(("Second", "Test profile"), Names(Compare("main", branch)));
		var versions = _First.Ask("versions.list").GetProperty("versions").GetArrayLength();
		Assert.Equal("reply", Type(Merged(before)));
		Assert.Equal(versions, _First.Ask("versions.list").GetProperty("versions").GetArrayLength());

		_Second.Send("draft.save", _Second.Get(branch), "Third");
		Assert.Equal(("Second", "Third"), Names(Compare(branch, "main")));
		Assert.Equal("branch.changed", Merged(before).GetProperty("code").GetString());
		Assert.Equal(("Second", "Third"), Names(Compare(branch, "main")));

		JsonElement Compare(string one, string with) => _First.Ask("branch.compare", ("branch", one), ("with", with));
		JsonElement Merged(JsonElement seen) => _First.Ask("branch.merged", ("branch", "main"), ("from", branch), ("serial", seen.GetProperty("serial").GetInt64()));
		static (string?, string?) Names(JsonElement states) =>
			(states.GetProperty("base").GetProperty("name").GetString(), states.GetProperty("theirs").GetProperty("name").GetString());
	}

	[Fact]
	public void Version_Deleted_TheOtherPageHearsOfIt()
	{
		_First.Send("profile.apply", _First.Get(), "A");
		_First.Send("profile.apply", _First.Get(), "B");
		var versions = _First.Ask("versions.list").GetProperty("versions");

		Assert.Equal("version.applied", Delete(0).GetProperty("code").GetString());
		Assert.Equal("reply", Type(Delete(1)));
		Assert.Equal(versions.GetArrayLength() - 1, _Second.Ask("versions.list").GetProperty("versions").GetArrayLength());
		Assert.Equal("request.invalid", _First.Ask("versions.delete", ("version", "../secret")).GetProperty("code").GetString());
		Assert.Equal("reply", Type(_First.Ask("versions.restore", ("version", versions[1].GetProperty("version").GetString()))));
		Assert.Equal(versions.ToString(), _Second.Ask("versions.list").GetProperty("versions").ToString());

		JsonElement Delete(int index) => _First.Ask("versions.delete", ("version", versions[index].GetProperty("version").GetString()));
	}

	[Fact]
	public void Versions_Squashed_AreListedAsOne()
	{
		_First.Send("profile.apply", _First.Get(), "A");
		_First.Send("profile.apply", _First.Get(), "B");
		var versions = _First.Ask("versions.list").GetProperty("versions");
		var (newest, oldest) = (versions[0].GetProperty("version").GetString(), versions[2].GetProperty("version").GetString());

		Assert.Equal(newest, _First.Ask("versions.squash", ("from", oldest), ("to", newest)).GetProperty("version").GetString());

		var left = Assert.Single(_Second.Ask("versions.list").GetProperty("versions").EnumerateArray());
		Assert.Equal((newest, 3, true), (left.GetProperty("version").GetString(), left.GetProperty("merged").GetInt32(), left.GetProperty("canRestore").GetBoolean()));
		Assert.True(left.GetProperty("runs").GetBoolean());
		Assert.False(left.TryGetProperty("parent", out _));
	}

	[Fact]
	public void Branch_EditedByOne_IsNoChangeOfTheOther()
	{
		var known = _First.Get();
		var branch = BranchOff().GetProperty("branch").GetString()!;

		_Second.Send("draft.save", _Second.Get(branch), "Third");

		Assert.Equal("reply", Type(_First.Send("draft.save", known, "First")));
	}

	[Fact]
	public void Branch_AppliedWithoutBeingAsked_IsRefused()
	{
		var own = _Second.Get(BranchOff().GetProperty("branch").GetString()!);

		Assert.Equal("branch.stale", _Second.Send("profile.apply", own, "Second").GetProperty("code").GetString());
		Assert.Equal("Test profile", NameIn(_First.Get()));
	}

	[Fact]
	public void Branch_Applied_Runs_AndTellsBothBranches()
	{
		var branch = BranchOff().GetProperty("branch").GetString()!;
		_ = _First.Events;

		Assert.Equal("reply", Type(_Second.Send("profile.apply", _Second.Get(branch), "Second", ("open", true))));

		var changed = _First.Events.Where(static message => Type(message) == "profile.changed").ToDictionary(static message => message.GetProperty("branch").GetString()!);
		Assert.Equal("applied", changed[branch].GetProperty("cause").GetString());
		Assert.Equal(("branch", 0), (changed["main"].GetProperty("cause").GetString(), changed["main"].GetProperty("revision").GetInt32()));
		Assert.Equal(branch, _First.Get().GetProperty("branch").GetString());
	}

	[Fact]
	public void Branch_Unknown_IsAnError() => Assert.Equal("branch.unknown", _First.Get("b-gone").GetProperty("code").GetString());

	[Fact]
	public void Branch_Compared_GivesTheCommonStateAndItsDraft()
	{
		var branch = BranchOff().GetProperty("branch").GetString()!;
		_First.Send("profile.apply", _First.Get(), "First");

		var reply = _First.Ask("branch.compare", ("branch", branch), ("with", "main"));

		Assert.Equal("Test profile", reply.GetProperty("base").GetProperty("name").GetString());
		Assert.Equal("Second", reply.GetProperty("theirs").GetProperty("name").GetString());
		Assert.NotNull(StoredVersion.Parse(reply.GetProperty("common").GetString()!));
		Assert.NotEqual("Second", reply.GetProperty("applied").GetProperty("name").GetString());
		Assert.False(_First.Ask("branch.compare", ("branch", "main"), ("with", branch)).TryGetProperty("applied", out _));
	}

	[Fact]
	public void Branch_HasTheProgramsOfTheProfile()
	{
		var branch = BranchOff().GetProperty("branch").GetString()!;
		var text = JsonNode.Parse(Named("First"))!;
		text["activation"] = JsonNode.Parse("""{ "programs": ["game.exe"] }""");
		File.WriteAllText(ProfileFile, text.ToJsonString());

		Assert.Equal("game.exe", _Second.Get(branch).GetProperty("document").GetProperty("activation").GetProperty("programs")[0].ToString());
	}
}
