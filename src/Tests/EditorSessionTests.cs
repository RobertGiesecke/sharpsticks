using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

public sealed class EditorSessionTests
{
	private const string Token = "secret";
	private static readonly string Hello = EditorHello.Text;

	private sealed class Store : IProfileStore
	{
		public Dictionary<string, string> Files { get; } = new() { ["test"] = Json(ButtonRoute) };

		public ImmutableArray<StoredProfile> List() =>
			[..Files.Keys.Select(static id => new StoredProfile { Id = id, Name = "Test profile", File = id + ".json" })];

		public string? Read(string profileId) => Files.GetValueOrDefault(profileId);

		public DeviceFileDocument ReadDeviceFile(string name) =>
			throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error, Code = "device-file.missing", Path = "deviceFile", Message = "No such file.",
			});

		public int CurrentRevision { get; private set; } = 7;

		public int Revision(string profileId) => CurrentRevision;

		public int Write(string profileId, string json)
		{
			// As the app does it: the old state is kept if no version has it, then the new one.
			var now = new DateTimeOffset(2026, 12, 27, 12, 0, CurrentRevision, TimeSpan.Zero);
			if (Kept.Count == 0 || Kept[Kept.Keys.Max(StringComparer.Ordinal)!] != Files[profileId])
			{
				Kept[StoredVersion.NameFor(now.AddMilliseconds(-1))] = Files[profileId];
			}

			Kept[StoredVersion.NameFor(now)] = json;
			Files[profileId] = json;
			return ++CurrentRevision;
		}

		public void Create(string name, string json) => Files.Add(ProfileJson.Parse(json).Id, json);

		public string? ReadDraft(string profileId, string branch) => null;
		public void WriteDraft(string profileId, string branch, string text) => throw new NotSupportedException();
		public void DeleteDraft(string profileId, string branch) { }

		/// <summary>The versions of the profile "test" by their name.</summary>
		public Dictionary<string, string> Kept { get; } = [];

		public ImmutableArray<StoredVersion> Versions(string profileId) =>
			profileId == "test" ? [..Kept.Keys.Select(static name => StoredVersion.Parse(name)!)] : [];

		public string? ReadVersion(string profileId, StoredVersion version) =>
			profileId == "test" ? Kept.GetValueOrDefault(version.Version) : null;
	}

	private static JsonElement Ask(EditorSession session, string request)
	{
		using var document = JsonDocument.Parse(session.Handle(request));
		return document.RootElement.Clone();
	}

	private static EditorSession Greeted(Store? store = null)
	{
		var session = new EditorSession(store ?? new Store(), Token);
		Assert.Equal("reply", Ask(session, Hello).GetProperty("type").GetString());
		return session;
	}

	[Fact]
	public void Hello_ListsTheProfiles()
	{
		var reply = Ask(new(new Store(), Token), Hello);

		Assert.Equal(1, reply.GetProperty("id").GetInt32());
		Assert.Equal(EditorSession.ProtocolVersion, reply.GetProperty("protocol").GetInt32());
		var profile = Assert.Single(reply.GetProperty("profiles").EnumerateArray());
		Assert.Equal("test", profile.GetProperty("profile").GetString());
		Assert.Equal("stopped", profile.GetProperty("state").GetString());
	}

	[Fact]
	public void Problems_NameThePartTheyAreIn()
	{
		var broken = Json(ButtonRoute).Replace("\"button\": 1", "\"button\": 0");

		var reply = Ask(Greeted(), $$"""{ "type": "profile.validate", "id": 3, "document": {{broken}} }""");

		var inRoute = reply.GetProperty("problems").EnumerateArray()
			.Where(static problem => problem.GetProperty("path").GetString()!.StartsWith("routes[0]", StringComparison.Ordinal))
			.ToArray();
		Assert.NotEmpty(inRoute);
		Assert.All(inRoute, static problem =>
			Assert.Equal("fire", Assert.Single(problem.GetProperty("ids").EnumerateArray()).GetString()));
	}

	[Theory]
	[InlineData("""{ "type": "hello", "id": 1, "protocol": 1, "token": "wrong" }""", "hello.token")]
	[InlineData("""{ "type": "hello", "id": 1, "protocol": 1 }""", "hello.token")]
	[InlineData("""{ "type": "hello", "id": 1, "protocol": 0, "token": "secret" }""", "hello.protocol")]
	[InlineData("""{ "type": "hello", "id": 1, "protocol": 99, "token": "secret" }""", "hello.protocol")]
	[InlineData("""{ "type": "hello", "id": 1, "token": "secret" }""", "hello.protocol")]
	[InlineData("""{ "type": "profiles.get", "id": 1 }""", "hello.missing")]
	[InlineData("no request", "request.invalid")]
	[InlineData("""[ "hello" ]""", "request.invalid")]
	[InlineData("""{ "id": 1 }""", "request.invalid")]
	public void WithoutAValidHello_TheConnectionIsRefused(string request, string code)
	{
		var session = new EditorSession(new Store(), Token);

		var reply = Ask(session, request);

		Assert.Equal("error", reply.GetProperty("type").GetString());
		Assert.Equal(code, reply.GetProperty("code").GetString());
		Assert.True(session.IsRefused);
	}

	[Fact]
	public void AnOpenPage_GoesOnAfterWhatIsNoRequest()
	{
		var session = Greeted();
		Assert.Equal("request.invalid", Ask(session, "no request").GetProperty("code").GetString());
		Assert.False(session.IsRefused);
	}

	[Fact]
	public void GetProfile_GivesDocumentRevisionAndProblems()
	{
		var reply = Ask(Greeted(), """{ "type": "profile.get", "id": 2, "profile": "test" }""");

		Assert.Equal("reply", reply.GetProperty("type").GetString());
		Assert.Equal(7, reply.GetProperty("revision").GetInt32());
		Assert.Equal("test", reply.GetProperty("document").GetProperty("id").GetString());
		Assert.Equal(JsonValueKind.Array, reply.GetProperty("problems").ValueKind);
	}

	[Fact]
	public void GetProfile_UnknownId_IsAnError()
	{
		var reply = Ask(Greeted(), """{ "type": "profile.get", "id": 2, "profile": "..\\other" }""");

		Assert.Equal("profile.unknown", reply.GetProperty("code").GetString());
	}

	[Fact]
	public void GetProfile_UnreadableFile_ReportsWhy()
	{
		var store = new Store();
		store.Files["test"] = """{ "formatVersion": 99 }""";

		var reply = Ask(Greeted(store), """{ "type": "profile.get", "id": 2, "profile": "test" }""");

		Assert.Equal("format.version", reply.GetProperty("code").GetString());
		Assert.Single(reply.GetProperty("problems").EnumerateArray());
	}

	[Fact]
	public void Validate_ReportsTheProblemsOfTheDocument()
	{
		var broken = Json(ButtonRoute).Replace("\"fire\"", "\"\"");

		var reply = Ask(Greeted(), $$"""{ "type": "profile.validate", "id": 3, "document": {{broken}} }""");

		Assert.Equal("reply", reply.GetProperty("type").GetString());
		Assert.Contains(reply.GetProperty("problems").EnumerateArray(),
			static problem => problem.GetProperty("severity").GetString() == "error");
	}

	[Fact]
	public void Validate_UnreadableDocument_IsAnAnswerToo()
	{
		var reply = Ask(Greeted(), """{ "type": "profile.validate", "id": 3, "document": { "formatVersion": 1, "routes": [null] } }""");

		Assert.Equal("reply", reply.GetProperty("type").GetString());
		Assert.Equal("format.null", Assert.Single(reply.GetProperty("problems").EnumerateArray()).GetProperty("code").GetString());
	}

	[Fact]
	public void Apply_SavesAndCountsTheRevision()
	{
		var store = new Store();
		var changed = Json(ButtonRoute).Replace("Test profile", "Renamed");

		var reply = Ask(Greeted(store), $$"""{ "type": "profile.apply", "id": 5, "profile": "test", "baseRevision": 7, "document": {{changed}} }""");

		Assert.Equal("reply", reply.GetProperty("type").GetString());
		Assert.Equal(8, reply.GetProperty("revision").GetInt32());
		Assert.False(reply.GetProperty("restarted").GetBoolean());
		Assert.Equal("Renamed", ProfileJson.Parse(store.Files["test"]).Name);
	}

	[Fact]
	public void Apply_WithAnOldRevision_ChangesNothing()
	{
		var store = new Store();
		var before = store.Files["test"];

		var reply = Ask(Greeted(store), $$"""{ "type": "profile.apply", "id": 5, "profile": "test", "baseRevision": 6, "document": {{Json(ButtonRoute)}} }""");

		Assert.Equal("revision.stale", reply.GetProperty("code").GetString());
		Assert.Equal(before, store.Files["test"]);
	}

	[Fact]
	public void Apply_WithErrors_ChangesNothingAndListsThem()
	{
		var store = new Store();
		var before = store.Files["test"];
		var broken = Json(ButtonRoute).Replace("\"button\": 1", "\"button\": 0");

		var reply = Ask(Greeted(store), $$"""{ "type": "profile.apply", "id": 5, "profile": "test", "baseRevision": 7, "document": {{broken}} }""");

		Assert.Equal("profile.invalid", reply.GetProperty("code").GetString());
		Assert.NotEmpty(reply.GetProperty("problems").EnumerateArray());
		Assert.Equal(before, store.Files["test"]);
	}

	[Fact]
	public void Apply_OfAnotherProfilesDocument_IsRefused()
	{
		var other = Json(ButtonRoute).Replace("\"id\": \"test\"", "\"id\": \"other\"");

		var reply = Ask(Greeted(), $$"""{ "type": "profile.apply", "id": 5, "profile": "test", "baseRevision": 7, "document": {{other}} }""");

		Assert.Equal("profile.id", reply.GetProperty("code").GetString());
	}

	[Fact]
	public void Versions_AreListedNewestFirst()
	{
		var store = new Store { Kept = { ["20261224-235959-001"] = "", ["20261227-080910-123"] = "", ["20261225-000000-000"] = "" } };

		var reply = Ask(Greeted(store), """{ "type": "versions.list", "id": 6, "profile": "test" }""");

		Assert.Equal("reply", reply.GetProperty("type").GetString());
		Assert.Equal("test", reply.GetProperty("profile").GetString());
		var versions = reply.GetProperty("versions").EnumerateArray().ToArray();
		Assert.Equal(["20261227-080910-123", "20261225-000000-000", "20261224-235959-001"],
			versions.Select(static version => version.GetProperty("version").GetString()));
		Assert.Equal("2026-12-27T08:09:10.123Z", versions[0].GetProperty("savedAt").GetString());
	}

	[Fact]
	public void Apply_KeepsTheStateBeforeTheFirstOneAndEachAppliedOne()
	{
		var session = Greeted();

		Assert.Equal(["First", "Test profile"], ApplyAndList("First", 7));
		Assert.Equal(["Second", "First", "Test profile"], ApplyAndList("Second", 8));

		IEnumerable<string?> ApplyAndList(string name, int baseRevision)
		{
			var document = Json(ButtonRoute).Replace("Test profile", name);
			var applied = Ask(session, $$"""{ "type": "profile.apply", "id": 5, "profile": "test", "baseRevision": {{baseRevision}}, "document": {{document}} }""");
			Assert.Equal("reply", applied.GetProperty("type").GetString());

			var list = Ask(session, """{ "type": "versions.list", "id": 6, "profile": "test" }""");
			return
			[
				..list.GetProperty("versions").EnumerateArray().Select(version => Ask(session,
						$$"""{ "type": "versions.get", "id": 7, "profile": "test", "version": {{version.GetProperty("version").GetRawText()}} }""")
					.GetProperty("document").GetProperty("name").GetString()),
			];
		}
	}

	[Fact]
	public void Apply_ThatIsRefused_KeepsNoVersion()
	{
		var store = new Store();

		Ask(Greeted(store), $$"""{ "type": "profile.apply", "id": 5, "profile": "test", "baseRevision": 6, "document": {{Json(ButtonRoute)}} }""");

		Assert.Empty(store.Kept);
	}

	[Fact]
	public void Versions_OfAProfileWithoutAny_AreAnEmptyList()
	{
		var reply = Ask(Greeted(), """{ "type": "versions.list", "id": 6, "profile": "test" }""");

		Assert.Empty(reply.GetProperty("versions").EnumerateArray());
	}

	[Fact]
	public void GetVersion_GivesItsDocumentAndProblems()
	{
		var store = new Store { Kept = { ["20261227-080910-123"] = Json(ButtonRoute).Replace("Test profile", "Old name") } };

		var reply = Ask(Greeted(store), """{ "type": "versions.get", "id": 7, "profile": "test", "version": "20261227-080910-123" }""");

		Assert.Equal("reply", reply.GetProperty("type").GetString());
		Assert.Equal("test", reply.GetProperty("profile").GetString());
		Assert.Equal("20261227-080910-123", reply.GetProperty("version").GetString());
		Assert.Equal("Old name", reply.GetProperty("document").GetProperty("name").GetString());
		Assert.Equal(JsonValueKind.Array, reply.GetProperty("problems").ValueKind);
	}

	[Theory]
	[InlineData("\"20261227-080910-124\"", "version.unknown")]
	[InlineData("\"\"", "request.invalid")]
	[InlineData("\"..\"", "request.invalid")]
	[InlineData("\"../test/20261227-080910-123\"", "request.invalid")]
	[InlineData("\"..\\\\20261227-080910-123\"", "request.invalid")]
	[InlineData("\"20261227-080910-123.json\"", "request.invalid")]
	[InlineData("\"20261227-080910-123 \"", "request.invalid")]
	[InlineData("\"20261327-080910-123\"", "request.invalid")]
	[InlineData("5", "request.invalid")]
	[InlineData("null", "request.invalid")]
	public void GetVersion_OtherNames_AreErrors(string version, string code)
	{
		var store = new Store { Kept = { ["20261227-080910-123"] = Json(ButtonRoute) } };

		var reply = Ask(Greeted(store), $$"""{ "type": "versions.get", "id": 7, "profile": "test", "version": {{version}} }""");

		Assert.Equal(code, reply.GetProperty("code").GetString());
	}

	[Theory]
	[InlineData("""{ "type": "versions.list", "id": 6, "profile": "other" }""", "profile.unknown")]
	[InlineData("""{ "type": "versions.get", "id": 7, "profile": "other", "version": "20261227-080910-123" }""", "profile.unknown")]
	[InlineData("""{ "type": "versions.get", "id": 7, "profile": "test" }""", "request.invalid")]
	[InlineData("""{ "type": "versions.list", "id": 6 }""", "request.invalid")]
	public void Versions_WithoutAKnownProfileOrName_AreErrors(string request, string code)
	{
		Assert.Equal(code, Ask(Greeted(), request).GetProperty("code").GetString());
	}

	[Theory]
	[InlineData("not json", "request.invalid")]
	[InlineData("[1]", "request.invalid")]
	[InlineData("""{ "type": "format.disk", "id": 4 }""", "request.unknown")]
	public void OtherRequests_AreErrors(string request, string code)
	{
		Assert.Equal(code, Ask(Greeted(), request).GetProperty("code").GetString());
	}
}
