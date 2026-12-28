using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Changes that aren't applied, with the app's own store in a temporary folder.</summary>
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

	private ProfileStore NewStore() => new(new(_Folder), static () => null);

	private string VersionFolder => Path.Combine(_Folder, "versions", "test");

	private static string Named(string name) => Json(ButtonRoute).Replace("Test profile", name);

	/// <summary>One page.</summary>
	private EditorSession Page()
	{
		var session = new EditorSession(_Store, "secret");
		session.Handle("""{ "type": "hello", "id": 1, "protocol": 1, "token": "secret" }""");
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
		Assert.Empty(_Store.Versions("test"));
		Assert.Single(_Store.List());
		Assert.Equal(["draft.json"], Directory.GetFiles(VersionFolder).Select(Path.GetFileName));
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
		_Store.WriteDraft("test", text);

		var reply = Ask(Page(), "profile.get");

		Assert.Equal("reply", reply.GetProperty("type").GetString());
		Assert.False(reply.TryGetProperty("draft", out _));
	}
}
