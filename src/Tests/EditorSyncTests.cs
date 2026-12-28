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
			Session.Handle("""{ "type": "hello", "id": 1, "protocol": 1, "token": "secret" }""");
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
