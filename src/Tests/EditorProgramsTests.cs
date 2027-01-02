using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What the editor asks about profiles that start with a program. With the app's own store in a temporary folder.</summary>
public sealed class EditorProgramsTests : IDisposable
{
	private const string Game = """{ "programs": ["Game.exe"] }""";

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly ProfileStore _Store;
	private readonly EditorServices _Services;
	private readonly Programs _Programs = new();
	private readonly List<IDisposable> _Open = [];
	private string? _Running;

	public EditorProgramsTests()
	{
		_Store = new(new(_Folder), () => _Running is { } id ? _Store!.Find(id) : null);
		_Store.Create("Test", Json(ButtonRoute));
		_Services = new() { Status = _Programs, Programs = _Programs };
		_Services.Sessions.NoticeFiles(_Store);
	}

	public void Dispose()
	{
		foreach (var open in _Open)
		{
			open.Dispose();
		}

		Directory.Delete(_Folder, recursive: true);
	}

	private sealed class Programs : IProfilePrograms, IProfileStatus
	{
		public Dictionary<string, ProfileRunStatus> Statuses { get; } = [];
		public Dictionary<object, string> Editors { get; } = [];
		public List<string> Log { get; } = [];
		public event Action? Changed;
		public bool FocusKnown { get; set; } = true;
		public bool IsAutomatic { get; set; } = true;
		public ImmutableArray<string> Asking { get; set; } = [];
		public ImmutableArray<ProfileOrder> Orders { get; set; } = [];

		public ProfileRunStatus StatusOf(string profileId) => Statuses.GetValueOrDefault(profileId, ProfileRunStatus.Stopped);
		public void SetOrder(string first, string second, bool remember) => Log.Add($"{first} before {second}{(remember ? string.Empty : " once")}");
		public void ForgetOrder(string one, string other) => Log.Add($"forget {one} {other}");
		public string? WhenNoProgramFits { get; private set; }

		public void SetWhenNoProgramFits(string? profileId)
		{
			WhenNoProgramFits = profileId;
			Log.Add($"none fits {profileId ?? "nothing"}");
		}
		public void Automatic() => Log.Add("automatic");

		public void EditorFocus(object editor, string? profileId)
		{
			if (profileId is null)
			{
				Editors.Remove(editor);
			}
			else
			{
				Editors[editor] = profileId;
			}
		}

		ImmutableArray<ListedProgram> IProfilePrograms.Programs() => [new("Game.exe", true), new("Other.exe", false)];
		public void Raise() => Changed?.Invoke();
	}

	private sealed class Control : IProfileControl
	{
		public List<string> Stopped { get; } = [];
		public bool RestartIfRunning(string profileId) => false;
		public void Stop(string profileId) => Stopped.Add(profileId);

		public void Run(string profileId)
		{
		}

		public void Stop()
		{
		}
	}

	private sealed class Page
	{
		private readonly EditorSession _Session;

		public Control Control { get; } = new();

		public Page(EditorProgramsTests test)
		{
			_Session = new(test._Store, "secret", Control) { Services = test._Services, Push = text => { lock (Events) Events.Add(JsonElement.Parse(text)); } };
			test._Open.Add(_Session);
			_Session.Handle(EditorHello.Text);
		}

		public List<JsonElement> Events { get; } = [];

		public void Close() => _Session.Dispose();

		public JsonElement Ask(string type, params (string Name, JsonNode? Value)[] values)
		{
			var request = new JsonObject { ["type"] = type, ["id"] = 2, ["profile"] = "test" };
			foreach (var (name, value) in values)
			{
				request[name] = value;
			}

			var reply = JsonElement.Parse(_Session.Handle(request.ToJsonString()));
			Assert.True(reply.GetProperty("type").GetString() == "reply", reply.GetRawText());
			return reply;
		}

		public JsonElement Save(string document)
		{
			var now = Ask("profile.get");
			return Ask("draft.save", ("branch", now.GetProperty("branch").GetString()), ("baseRevision", now.GetProperty("revision").GetInt32()),
				("serial", now.GetProperty("serial").GetInt64()), ("document", JsonNode.Parse(document)));
		}
	}

	private Page NewPage() => new(this);

	private ProfileDocument InFile => ProfileJson.Parse(_Store.Read("test")!);

	private static string Named(string name, string? activation = null)
	{
		var document = JsonNode.Parse(Json(ButtonRoute))!;
		document["name"] = name;
		if (activation is not null)
		{
			document["activation"] = JsonNode.Parse(activation);
		}

		return document.ToJsonString();
	}

	[Fact]
	public void HowItStarts_IsSavedAtOnce_AndToldToTheOtherWindows()
	{
		var page = NewPage();
		var other = NewPage();
		other.Ask("profile.get");
		var before = _Store.Revision("test");

		var reply = page.Ask("profile.activation", ("activation", JsonNode.Parse("""{ "programs": [" Game.exe ", "game", "Other.exe"], "whenUnfocused": "keepRunning" }""")));

		Assert.Equal(["Game.exe", "Other.exe"], InFile.Activation!.Programs!.Value);
		Assert.Equal(UnfocusedBehavior.KeepRunning, InFile.Activation.WhenUnfocused);
		Assert.Equal(before, reply.GetProperty("previousRevision").GetInt32());
		Assert.Equal(_Store.Revision("test"), reply.GetProperty("revision").GetInt32());
		Assert.Equal(2, reply.GetProperty("profiles")[0].GetProperty("programs").GetArrayLength());

		var told = Assert.Single(other.Events, static message => message.GetProperty("type").GetString() == "profile.activation");
		Assert.Equal("Game.exe", told.GetProperty("activation").GetProperty("programs")[0].GetString());
		Assert.Equal(_Store.Revision("test"), told.GetProperty("revision").GetInt32());
		Assert.DoesNotContain(page.Events, static message => message.GetProperty("type").GetString() == "profile.activation");

		// The other window goes on from what it has: its next edit is one of the new state.
		var saved = other.Ask("draft.save", ("branch", "main"), ("baseRevision", told.GetProperty("revision").GetInt32()),
			("document", JsonNode.Parse(Named("Changed"))));
		Assert.True(saved.GetProperty("stored").GetBoolean());
		Assert.Equal("Changed", InFile.Name);
		Assert.Equal(2, InFile.Activation!.Programs!.Value.Length);
	}

	[Fact]
	public void TheProfileForNoProgram_IsChosen_AndTold()
	{
		var page = NewPage();
		Assert.False(page.Ask("profiles.get").GetProperty("automation").TryGetProperty("whenNoProgramFits", out _));
		Assert.Equal("test", page.Ask("profiles.whenNoProgramFits").GetProperty("automation").GetProperty("whenNoProgramFits").GetString());
		Assert.False(page.Ask("profiles.whenNoProgramFits", ("profile", null)).GetProperty("automation").TryGetProperty("whenNoProgramFits", out _));
		Assert.Equal(["none fits test", "none fits nothing"], _Programs.Log);
	}

	[Fact]
	public void WithAProgram_ButNoneYet_StaysSo_AndByHandIsNothing()
	{
		var page = NewPage();
		page.Ask("profile.activation", ("activation", new JsonObject()));
		Assert.NotNull(InFile.Activation);
		Assert.False(InFile.Activation.HasPrograms);

		page.Ask("profile.activation", ("activation", null));
		Assert.Null(InFile.Activation);
	}

	[Fact]
	public void WhileItRuns_ItIsSavedAtOnceToo_AndTheEditsThatWaitStay()
	{
		var page = NewPage();
		_Running = "test";
		page.Save(Named("Waits"));
		Assert.NotNull(_Store.ReadDraft("test", BranchList.MainId));

		page.Ask("profile.activation", ("activation", JsonNode.Parse(Game)));

		Assert.True(InFile.Activation!.HasPrograms);
		Assert.Equal("Test profile", InFile.Name);
		var now = page.Ask("profile.get");
		var draft = now.GetProperty("draft");
		Assert.Equal("Waits", draft.GetProperty("document").GetProperty("name").GetString());
		Assert.Equal("Game.exe", draft.GetProperty("document").GetProperty("activation").GetProperty("programs")[0].GetString());
		// Still edits of what is stored, and not of an older state.
		Assert.False(draft.TryGetProperty("stale", out var stale) && stale.GetBoolean(), draft.GetRawText());
	}

	[Fact]
	public void AnEdit_NeverChangesHowItStarts()
	{
		var page = NewPage();
		page.Ask("profile.activation", ("activation", JsonNode.Parse(Game)));

		// As an old version would have it, or a page that hasn't heard yet.
		page.Save(Named("Restored", """{ "programs": ["Old.exe"] }"""));

		Assert.Equal("Restored", InFile.Name);
		Assert.Equal(["Game.exe"], InFile.Activation!.Programs!.Value);

		page.Save(Named("Restored again"));
		Assert.Equal(["Game.exe"], InFile.Activation!.Programs!.Value);
	}

	[Fact]
	public void TheList_SaysWhatEachProfileDoes()
	{
		_Programs.Statuses["test"] = new() { State = ProfileRunState.Paused, Program = "Game.exe" };
		_Programs.Asking = ["test", "other"];
		_Programs.Orders = [new() { First = "test", Second = "other" }];
		_Programs.FocusKnown = false;
		var page = NewPage();

		var reply = page.Ask("profiles.get");

		var profile = reply.GetProperty("profiles")[0];
		Assert.Equal("paused", profile.GetProperty("state").GetString());
		Assert.Equal("Game.exe", profile.GetProperty("program").GetString());
		var automation = reply.GetProperty("automation");
		Assert.True(automation.GetProperty("automatic").GetBoolean());
		Assert.False(automation.GetProperty("focusKnown").GetBoolean());
		Assert.Equal(2, automation.GetProperty("asking").GetArrayLength());
		Assert.Equal("test", automation.GetProperty("orders")[0].GetProperty("first").GetString());
	}

	[Theory]
	[InlineData(ProfileRunState.Waiting, "waiting")]
	[InlineData(ProfileRunState.Queued, "queued")]
	[InlineData(ProfileRunState.Blocked, "blocked")]
	[InlineData(ProfileRunState.Running, "running")]
	[InlineData(ProfileRunState.Stopped, "stopped")]
	public void EveryState_HasItsWord(ProfileRunState state, string word)
	{
		_Programs.Statuses["test"] = new() { State = state, Reason = state == ProfileRunState.Blocked ? "Broken." : null, IsEditorOnly = state == ProfileRunState.Running };
		var profile = NewPage().Ask("profiles.get").GetProperty("profiles")[0];
		Assert.Equal(word, profile.GetProperty("state").GetString());
		Assert.Equal(state == ProfileRunState.Blocked, profile.TryGetProperty("reason", out _));
		Assert.Equal(state == ProfileRunState.Running, profile.TryGetProperty("editorOnly", out _));
	}

	[Fact]
	public void ProfilesThatWantToRunTogether_AreAskedAboutOnce()
	{
		var page = NewPage();
		_Programs.Asking = ["test", "other"];
		_Programs.Raise();
		_Programs.Raise();

		var asked = Assert.Single(page.Events, static message => message.GetProperty("type").GetString() == "profiles.needsPrecedence");
		Assert.Equal(["test", "other"], asked.GetProperty("profiles").EnumerateArray().Select(static id => id.GetString()));
		Assert.Equal(2, page.Events.Count(static message => message.GetProperty("type").GetString() == "profiles.status"));
	}

	[Fact]
	public void TheOrder_IsSet_ForOnce_AndForgotten()
	{
		var page = NewPage();
		page.Ask("profile.precedence", ("first", "test"), ("second", "other"));
		page.Ask("profile.precedence", ("first", "other"), ("second", "test"), ("remember", false));
		page.Ask("profile.precedence", ("first", "other"), ("second", "test"), ("forget", true));
		page.Ask("profile.run", ("mode", "automatic"));
		Assert.Equal(["test before other", "other before test once", "forget other test", "automatic"], _Programs.Log);
	}

	/// <summary>Another profile may run while the page shows a paused one.</summary>
	[Fact]
	public void Stop_IsForTheProfileThatThePageShows()
	{
		var page = NewPage();
		page.Ask("profile.run", ("mode", "stop"));
		Assert.Equal(["test"], page.Control.Stopped);
	}

	[Fact]
	public void TheEditorInFront_IsTold_AndAClosedOneIsNot()
	{
		var page = NewPage();
		page.Ask("editor.focus", ("focused", true));
		Assert.Equal("test", Assert.Single(_Programs.Editors).Value);

		page.Ask("editor.focus", ("focused", false));
		Assert.Empty(_Programs.Editors);

		page.Ask("editor.focus", ("focused", true));
		page.Close();
		Assert.Empty(_Programs.Editors);
	}

	[Fact]
	public void Programs_AreListed()
	{
		var reply = NewPage().Ask("processes.get");
		Assert.True(reply.GetProperty("known").GetBoolean());
		Assert.Equal("Game.exe", reply.GetProperty("programs")[0].GetProperty("name").GetString());
		Assert.True(reply.GetProperty("programs")[0].GetProperty("running").GetBoolean());
	}
}
