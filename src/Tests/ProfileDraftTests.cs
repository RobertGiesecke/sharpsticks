using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Changes that aren't applied to a profile that runs, with the app's own store in a temporary folder.</summary>
public sealed class ProfileDraftTests : IDisposable
{
	private const string Unsupported = """, { "kind": "unsupported", "id": "u", "layer": "main", "description": "x" }""";

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly string _Original = Json(ButtonRoute);
	private ProfileStore _Store;

	public ProfileDraftTests()
	{
		_Store = NewStore();
		_Store.Create("Test", _Original);
	}

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	private ProfileStore NewStore() => new(new(_Folder), () => _Store!.Find("test"));

	private string VersionFolder => Path.Combine(_Folder, "versions", "test");

	private static string Named(string name) => Json(ButtonRoute).Replace("Test profile", name);

	/// <summary>One page.</summary>
	private EditorSession Page()
	{
		var session = new EditorSession(_Store, "secret");
		session.Handle(EditorHello.Text);
		return session;
	}

	private static JsonElement Ask(EditorSession session, string type, int? baseRevision = null, string? document = null)
	{
		var request = new JsonObject { ["type"] = type, ["id"] = 2, ["profile"] = "test" };
		if (baseRevision is not null)
		{
			request["baseRevision"] = baseRevision;
		}

		if (document is not null)
		{
			request["document"] = JsonNode.Parse(document);
		}

		return JsonElement.Parse(session.Handle(request.ToJsonString()));
	}

	/// <summary>Opens the profile in a new page.</summary>
	private JsonElement? Draft() => Ask(Page(), "profile.get").TryGetProperty("draft", out var draft) ? draft : null;

	private EditorSession SavedDraft(string name = "Changed")
	{
		var page = Page();
		var revision = Ask(page, "profile.get").GetProperty("revision").GetInt32();
		Assert.Equal("reply", Ask(page, "draft.save", revision, Named(name)).GetProperty("type").GetString());
		return page;
	}

	private static void AssertDraft(string name, bool isCurrent, JsonElement? draft)
	{
		Assert.NotNull(draft);
		Assert.Equal(name, draft.Value.GetProperty("document").GetProperty("name").GetString());
		Assert.Equal(isCurrent ? JsonValueKind.Number : JsonValueKind.Null, draft.Value.GetProperty("baseRevision").ValueKind);
		Assert.InRange(DateTime.UtcNow - draft.Value.GetProperty("savedAt").GetDateTime(), TimeSpan.Zero, FromMinutes(1));
	}

	[Fact]
	public void Save_KeepsTheChangesAndNothingElse()
	{
		SavedDraft("First");
		SavedDraft("Second");

		AssertDraft("Second", isCurrent: true, Draft());
		Assert.Equal(_Original, _Store.Read("test"));
		Assert.Equal(1, _Store.Revision("test"));
		Assert.Single(_Store.List());

		// What there was before the first edit.
		Assert.Equal(_Original, _Store.ReadVersion("test", _Store.Versions("test").MinBy(static version => version.SavedAt)!));
		Assert.Contains("draft.json", Directory.GetFiles(VersionFolder).Select(Path.GetFileName));
	}

	[Fact]
	public void Draft_SurvivesARestartOfTheApp()
	{
		Ask(Page(), "profile.apply", 1, Named("Applied"));
		SavedDraft();

		// Revisions start again at 1.
		_Store = NewStore();

		AssertDraft("Changed", isCurrent: true, Draft());
	}

	[Fact]
	public void Draft_MayHaveErrors()
	{
		var page = Page();
		Ask(page, "profile.get");

		Ask(page, "draft.save", 1, Json(ButtonRoute + Unsupported));

		Assert.Equal(2, Draft()!.Value.GetProperty("document").GetProperty("routes").GetArrayLength());
	}

	[Fact]
	public void Apply_DeletesTheDraft()
	{
		var page = SavedDraft();

		Assert.Equal("reply", Ask(page, "profile.apply", 1, Named("Changed")).GetProperty("type").GetString());

		Assert.Null(Draft());
		// The next one is based on what was just applied, without asking for the profile again.
		Ask(page, "draft.save", 2, Named("More"));
		AssertDraft("More", isCurrent: true, Draft());
	}

	[Fact]
	public void Apply_ThatIsRefused_KeepsTheDraft()
	{
		var page = SavedDraft();

		Assert.Equal("profile.invalid", Ask(page, "profile.apply", 1, Json(ButtonRoute + Unsupported)).GetProperty("code").GetString());

		AssertDraft("Changed", isCurrent: true, Draft());
	}

	[Fact]
	public void Draft_AfterAnApplyOfAnotherPage_IsOfAnOlderState()
	{
		var page = Page();
		Ask(page, "profile.get");
		Ask(Page(), "profile.apply", 1, Named("Of the other page"));

		Ask(page, "draft.save", 1, Named("Changed"));

		AssertDraft("Changed", isCurrent: false, Draft());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void Draft_AfterAChangeByHand_IsOfAnOlderState(bool changedBeforeTheDraft)
	{
		var page = Page();
		Ask(page, "profile.get");
		var file = Directory.GetFiles(_Folder).Single();
		if (changedBeforeTheDraft)
		{
			File.WriteAllText(file, Named("By hand"));
		}

		Ask(page, "draft.save", 1, Named("Changed"));
		File.WriteAllText(file, Named("By hand"));

		AssertDraft("Changed", isCurrent: false, Draft());
	}

	[Fact]
	public void Save_OfWhatIsStored_LeavesNoDraft()
	{
		var page = SavedDraft();

		Ask(page, "draft.save", 1, _Original);

		Assert.Null(Draft());
	}

	[Fact]
	public void Discard_DeletesTheDraft()
	{
		var page = SavedDraft();

		Assert.Equal("reply", Ask(page, "draft.discard").GetProperty("type").GetString());
		// Also without one.
		Assert.Equal("reply", Ask(page, "draft.discard").GetProperty("type").GetString());

		Assert.Null(Draft());
	}

	private JsonElement DiscardButKeep(EditorSession session, string document, string? name = "Edits from 14:02")
	{
		var request = new JsonObject { ["type"] = "draft.discard", ["id"] = 2, ["profile"] = "test", ["name"] = name, ["document"] = JsonNode.Parse(document) };
		return JsonElement.Parse(session.Handle(request.ToJsonString()));
	}

	/// <summary>Also with errors, and what the page shows instead of the older draft.</summary>
	[Fact]
	public void Discard_CanKeepTheEditsAsAVersion()
	{
		var page = SavedDraft();
		var edits = Named("Newer").Replace("\"layer\": \"main\"", "\"layer\": \"nowhere\"");

		var reply = DiscardButKeep(page, edits);

		Assert.Null(Draft());
		Assert.Equal(_Original, _Store.Read("test"));
		var version = StoredVersion.Parse(reply.GetProperty("version").GetString()!)!;
		var kept = ProfileJson.Parse(_Store.ReadVersion("test", version)!);
		Assert.Equal(ProfileJson.Write(ProfileJson.Parse(edits)), ProfileJson.Write(kept));
		Assert.Equal("Edits from 14:02", _Store.Branches("test").Versions[version.Version].Name);
	}

	[Fact]
	public void Discard_WithNothingToKeep_MakesNoVersion()
	{
		var page = SavedDraft();
		var before = _Store.Versions("test").Length;

		Assert.False(DiscardButKeep(page, _Original).TryGetProperty("version", out _));

		Assert.Equal(before, _Store.Versions("test").Length);
		Assert.Null(Draft());
	}

	[Fact]
	public void Discard_ThatCantKeepTheEdits_LeavesTheDraft()
	{
		var page = SavedDraft();

		Assert.Equal("request.invalid", DiscardButKeep(page, Named("Newer"), name: " ").GetProperty("code").GetString());
		Assert.Equal("profile.id", DiscardButKeep(page, _Original.Replace("\"id\": \"test\"", "\"id\": \"other\"")).GetProperty("code").GetString());

		AssertDraft("Changed", isCurrent: true, Draft());
	}

	[Fact]
	public void NameOfKeptEdits_HasTheDayOnlyIfItIsAnother()
	{
		var made = new DateTime(2026, 12, 24, 14, 2, 0);

		Assert.Equal("Edits from 14:02", VersionText.OfEdits(made, made.AddHours(3)));
		Assert.Equal("Edits from 24 Dec, 14:02", VersionText.OfEdits(made, made.AddDays(1)));
	}

	[Fact]
	public void Save_OfSomethingElse_KeepsTheLastDraft()
	{
		var page = SavedDraft();

		Assert.Equal("format.json", Ask(page, "draft.save", 1, """{ "formatVersion": 1, "id": "test", "surprise": 1 }""").GetProperty("code").GetString());
		Assert.Equal("profile.id", Ask(page, "draft.save", 1, _Original.Replace("\"id\": \"test\"", "\"id\": \"other\"")).GetProperty("code").GetString());
		Assert.Equal("request.invalid", Ask(page, "draft.save", 1).GetProperty("code").GetString());
		Assert.Equal("request.invalid", Ask(page, "draft.save", document: _Original).GetProperty("code").GetString());

		AssertDraft("Changed", isCurrent: true, Draft());
	}

	[Theory]
	[InlineData("draft.save")]
	[InlineData("draft.discard")]
	public void UnknownProfile_IsAnError(string type)
	{
		var reply = JsonElement.Parse(Page().Handle($$"""{ "type": "{{type}}", "id": 2, "profile": "..\\other", "baseRevision": 1, "document": {} }"""));

		Assert.Equal("profile.unknown", reply.GetProperty("code").GetString());
	}

	[Theory]
	[InlineData("")]
	[InlineData("{")]
	[InlineData("[]")]
	[InlineData("""{ "savedAt": 1, "document": {} }""")]
	[InlineData("""{ "savedAt": "2026-12-27T12:00:00Z", "document": { "formatVersion": 99 } }""")]
	public void BrokenDraft_DoesNotKeepTheProfileFromOpening(string text)
	{
		_Store.WriteDraft("test", BranchList.MainId, text);

		var reply = Ask(Page(), "profile.get");

		Assert.Equal("reply", reply.GetProperty("type").GetString());
		Assert.False(reply.TryGetProperty("draft", out _));

		// It may be all that is left of the edits. The one after it can be read, so there is only one copy.
		SavedDraft("First");
		Assert.Equal(text, File.ReadAllText(Assert.Single(KeptAside())));
		SavedDraft("Second");
		Assert.Single(KeptAside());
		AssertDraft("Second", isCurrent: true, Draft());
	}

	private string[] KeptAside() => Directory.GetFiles(VersionFolder, "draft.json.left-*");

	/// <summary>A backup reads the draft for so long that the page opens without it, and is done before the next edit.</summary>
	/// <param name="next">The name in the next edit.</param>
	/// <param name="isKept">Not if the edit is what the draft had.</param>
	[Theory]
	[InlineData("Other", true)]
	[InlineData("Changed", false)]
	[InlineData("Test profile", true)]
	public void ADraftThatThePageCouldNotRead_IsKeptBesideTheNext(string next, bool isKept)
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows keeps others off an open file.");
		SavedDraft();
		var path = Path.Combine(VersionFolder, "draft.json");
		var before = File.ReadAllText(path);
		var page = Page();
		int revision;
		using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
		{
			var reply = Ask(page, "profile.get");
			Assert.False(reply.TryGetProperty("draft", out _));
			revision = reply.GetProperty("revision").GetInt32();
		}

		Assert.Equal("reply", Ask(page, "draft.save", revision, Named(next)).GetProperty("type").GetString());

		Assert.Equal(isKept ? [before] : [], KeptAside().Select(File.ReadAllText));

		// Edited back to what is applied, there is no draft.
		Assert.Equal(next == "Test profile" ? null : next, Draft()?.GetProperty("document").GetProperty("name").GetString());
		SavedDraft("Third");
		Assert.Equal(isKept ? 1 : 0, KeptAside().Length);
	}

	/// <summary>Nothing is lost then either: the edit is refused, and the page keeps it.</summary>
	[Fact]
	public void ADraftThatSomebodyKeeps_IsNotReplaced()
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows keeps others off an open file.");
		var page = SavedDraft();
		var path = Path.Combine(VersionFolder, "draft.json");
		var before = File.ReadAllText(path);
		using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
		{
			Assert.Equal("error", Ask(page, "draft.save", 1, Named("Other")).GetProperty("type").GetString());
		}

		Assert.Equal(before, File.ReadAllText(path));
		Assert.Empty(KeptAside());
	}
}
