using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Creating, copying and importing profiles, with the app's own store in a temporary folder.</summary>
public sealed class ProfileRequestsTests : IDisposable
{
	private readonly string _Root = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly string _Folder;
	private readonly ProfileStore _Store;

	public ProfileRequestsTests()
	{
		// One level down, so that a file that escapes the folder is noticed and removed.
		_Folder = Path.Combine(_Root, "profiles");
		_Store = new(new(_Folder), static () => null);
	}

	public void Dispose() => Directory.Delete(_Root, recursive: true);

	private EditorSession Session(IScriptImporter? scripts = null, Action<string>? push = null)
	{
		var session = new EditorSession(_Store, "secret") { Services = new() { Scripts = scripts }, Push = push };
		session.Handle("""{ "type": "hello", "id": 1, "protocol": 1, "token": "secret" }""");
		return session;
	}

	private static JsonElement Ask(EditorSession session, string type, params (string Name, JsonNode? Value)[] values)
	{
		var request = new JsonObject { ["type"] = type, ["id"] = 2 };
		foreach (var (name, value) in values)
		{
			request[name] = value;
		}

		return JsonElement.Parse(session.Handle(request.ToJsonString()));
	}

	private ProfileDocument Stored(JsonElement reply)
	{
		Assert.Equal("reply", reply.GetProperty("type").GetString());
		return ProfileJson.Parse(_Store.Read(reply.GetProperty("profile").GetString()!)!);
	}

	private string[] Files() => Directory.Exists(_Folder) ? [..Directory.GetFiles(_Folder).Select(static path => Path.GetFileName(path)!).Order()] : [];

	private const string Script = "\"origin\": { \"script\": \"warthog.cs\", \"notes\": [ { \"code\": \"x\" } ] },";
	private static string Exported(string ui = "") => Json(ButtonRoute).Replace("\"formatVersion\": 1,", "\"formatVersion\": 1, " + Script + ui);

	[Fact]
	public void Create_MakesAnEmptyProfileThatCanRun()
	{
		var reply = Ask(Session(), "profile.create", ("name", "  My stick "));

		var profile = Stored(reply);
		Assert.Equal("My stick", profile.Name);
		Assert.Matches("^p-[0-9a-f]{12}$", profile.Id);
		Assert.Equal(["My stick.sharpsticks.json"], Files());
		Assert.DoesNotContain(reply.GetProperty("problems").EnumerateArray(), static problem => problem.GetProperty("severity").GetString() == "error");
		Assert.Equal("My stick", Assert.Single(reply.GetProperty("profiles").EnumerateArray()).GetProperty("name").GetString());
	}

	[Fact]
	public void Create_WithADocument_KeepsItsContentButNotItsId()
	{
		var profile = Stored(Ask(Session(), "profile.create", ("name", "New"), ("document", JsonNode.Parse(Json(ButtonRoute)))));

		Assert.NotEqual("test", profile.Id);
		Assert.Equal("New", profile.Name);
		Assert.Single(profile.Routes!.Value);
	}

	[Fact]
	public void Copy_HasAnotherIdAndLeavesTheOriginalAlone()
	{
		_Store.Create("Original", Json(ButtonRoute));
		var before = _Store.Read("test");

		var copy = Stored(Ask(Session(), "profile.create", ("name", "Original"), ("copyOf", "test")));

		Assert.NotEqual("test", copy.Id);
		Assert.Single(copy.Routes!.Value);
		Assert.Equal(before, _Store.Read("test"));
		Assert.Equal(["Original 2.sharpsticks.json", "Original.sharpsticks.json"], Files());
	}

	[Theory]
	[InlineData(null, "request.invalid")]
	[InlineData("  ", "request.invalid")]
	[InlineData("Copy", "profile.unknown")]
	public void Create_WithoutANameOrOriginal_StoresNothing(string? name, string code)
	{
		var reply = Ask(Session(), "profile.create", ("name", name), ("copyOf", "missing"));

		Assert.Equal(code, reply.GetProperty("code").GetString());
		Assert.Empty(Files());
	}

	[Theory]
	[InlineData(@"..\..\evil")]
	[InlineData("../../evil")]
	[InlineData(@"C:\evil")]
	[InlineData("/etc/evil")]
	[InlineData("a:b")]
	[InlineData("..")]
	[InlineData(".")]
	[InlineData("CON")]
	[InlineData("nul.txt")]
	[InlineData("com1")]
	[InlineData("line\nbreak\0")]
	[InlineData("trailing. . ")]
	[InlineData("Ünï → 日本 😀")]
	public void Create_AnyName_StaysInTheFolder(string name)
	{
		var session = Session();
		Stored(Ask(session, "profile.create", ("name", name)));
		var second = Stored(Ask(session, "profile.create", ("name", name)));

		Assert.Equal(name.Trim(), second.Name);
		Assert.Equal(2, Files().Length);
		Assert.Equal(2, _Store.List().Length);
		Assert.Equal([_Folder], Directory.GetFileSystemEntries(_Root));
	}

	[Theory]
	[InlineData("CON", "_CON")]
	[InlineData("nul.txt", "_nul.txt")]
	[InlineData("Com1", "_Com1")]
	[InlineData("LPT¹", "_LPT¹")]
	[InlineData("COM", "COM")]
	[InlineData("Console", "Console")]
	[InlineData("a/b\\c:d", "a_b_c_d")]
	[InlineData("...", "profile")]
	[InlineData(" . x . ", "x")]
	public void FileName_IsOneThatWindowsAccepts(string name, string expected)
	{
		Assert.Equal(expected + ".sharpsticks.json", ProfileFileName.For(name));
		Assert.Equal(expected + " 3.sharpsticks.json", ProfileFileName.For(name, 3));
	}

	[Fact]
	public void FileName_IsCutWithoutBreakingACharacter()
	{
		var name = ProfileFileName.For(new string('a', 79) + "😀" + new string('b', 100));

		Assert.Equal(new string('a', 79) + ".sharpsticks.json", name);
	}

	[Fact]
	public void Import_StoresANewProfileWithANewId()
	{
		var profile = Stored(Ask(Session(), "profile.import", ("file", "x.json"), ("text", "\uFEFF" + Exported("\"ui\": { \"importDone\": true, \"kept\": 1 },"))));

		Assert.NotEqual("test", profile.Id);
		Assert.Equal("Test profile", profile.Name);
		Assert.Equal("warthog.cs", profile.Origin!.Script);
		// Its summary was read somewhere else, not here.
		Assert.Equal(["kept"], profile.Ui!.Select(static entry => entry.Key));
	}

	[Theory]
	[InlineData("{", "format.json")]
	[InlineData("", "format.json")]
	[InlineData("[]", "format.version")]
	[InlineData("""{ "formatVersion": 99 }""", "format.version")]
	[InlineData("""{ "formatVersion": 1, "id": "a", "surprise": 1 }""", "format.json")]
	[InlineData("""{ "formatVersion": 1, "id": "a", "routes": [null] }""", "format.null")]
	public void Import_OfSomethingElse_SaysWhyAndStoresNothing(string text, string code)
	{
		var reply = Ask(Session(), "profile.import", ("text", text));

		Assert.Equal(code, reply.GetProperty("code").GetString());
		Assert.Empty(Files());
	}

	[Theory]
	[InlineData("""{ "formatVersion": 1, "id": "a", "routes": [ """, "It isn’t a profile, or the file is damaged.", "JSON")]
	[InlineData("""{ "name": "package", "scripts": {} }""", "It isn’t a profile, or the file is damaged.", "\"formatVersion\" is missing")]
	[InlineData("""{ "formatVersion": 1, "id": "a", "surprise": 1 }""", "It has something at surprise that this version doesn’t understand.", "surprise")]
	[InlineData("""{ "formatVersion": 99 }""", "written by a newer SharpSticks", "written by a newer SharpSticks")]
	public void Import_SaysInPlainWordsWhatIsWrong_WithTheReadersWordsBeside(string text, string message, string detail)
	{
		var reply = Ask(Session(), "profile.import", ("text", text));

		Assert.Contains(message, reply.GetProperty("message").GetString());
		// For the tooltip.
		Assert.Contains(detail, reply.GetProperty("problems")[0].GetProperty("message").GetString());
	}

	[Fact]
	public void Import_WithPlaceholders_IsStoredButNeitherAppliedNorStarted()
	{
		var broken = Json(ButtonRoute + """, { "kind": "unsupported", "id": "u", "layer": "main", "description": "MouseAssist" }""");
		var control = new Control();
		using var session = new EditorSession(_Store, "secret", control);
		session.Handle("""{ "type": "hello", "id": 1, "protocol": 1, "token": "secret" }""");

		var reply = Ask(session, "profile.import", ("text", broken));

		var id = reply.GetProperty("profile").GetString()!;
		Assert.Contains(reply.GetProperty("problems").EnumerateArray(), static problem => problem.GetProperty("code").GetString() == "unsupported");
		Assert.Equal("profile.invalid", Ask(session, "profile.run", ("profile", id), ("mode", "manual")).GetProperty("code").GetString());
		Assert.Equal("profile.invalid", Ask(session, "profile.apply", ("profile", id), ("baseRevision", 1),
			("document", JsonNode.Parse(_Store.Read(id)!))).GetProperty("code").GetString());
		Assert.Empty(control.Started);
	}

	[Fact]
	public void Import_FromTheSameSetup_AsksFirst()
	{
		var session = Session();
		var first = Stored(Ask(session, "profile.import", ("text", Exported())));

		var again = Ask(session, "profile.import", ("text", Exported()));

		Assert.Equal(first.Id, again.GetProperty("existing").GetProperty("profile").GetString());
		Assert.False(again.TryGetProperty("profile", out _));
		Assert.Single(Files());

		var second = Stored(Ask(session, "profile.import", ("text", Exported()), ("asNew", true)));
		Assert.Equal("Test profile 2", second.Name);
		Assert.Equal(2, Files().Length);
	}

	[Fact]
	public void Import_FromAnotherScript_DoesNotAsk()
	{
		var session = Session();
		Ask(session, "profile.import", ("text", Exported()));

		var other = Stored(Ask(session, "profile.import", ("text", Exported().Replace("warthog.cs", "other.cs"))));

		Assert.Equal("Test profile 2", other.Name);
	}

	[Fact]
	public void Write_AfterAnImport_KeepsTheImportedState()
	{
		var id = Ask(Session(), "profile.import", ("text", Exported())).GetProperty("profile").GetString()!;
		var imported = _Store.Read(id)!;

		Assert.Equal(2, _Store.Write(id, imported.Replace("Test profile", "Changed")));

		Assert.Equal(2, _Store.Versions(id).Length);
		Assert.Equal(imported, _Store.ReadVersion(id, _Store.Versions(id).MinBy(static version => version.SavedAt)!));
	}

	[Fact]
	public async Task Script_GivesProgressAndTheText()
	{
		var events = Channel.CreateUnbounded<string>();
		using var session = Session(new Scripts(static (path, progress, _) =>
		{
			progress(IScriptImporter.Building, null);
			return Task.FromResult("text of " + path);
		}), text => events.Writer.TryWrite(text));

		Assert.Equal("reply", Ask(session, "script.import", ("path", "a.cs")).GetProperty("type").GetString());

		Assert.Equal("building", (await Next(events)).GetProperty("step").GetString());
		var exported = await Next(events);
		Assert.Equal("script.exported", exported.GetProperty("type").GetString());
		Assert.Equal("text of a.cs", exported.GetProperty("text").GetString());
		Assert.Empty(Files());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Script_EndsWhenCancelledOrDisconnected(bool cancel)
	{
		var events = Channel.CreateUnbounded<string>();
		var session = Session(new Scripts(static async (_, _, cancellation) =>
		{
			await Task.Delay(Timeout.Infinite, cancellation);
			return string.Empty;
		}), text => events.Writer.TryWrite(text));

		Ask(session, "script.import", ("path", "a.cs"));
		Assert.Equal("script.busy", Ask(session, "script.import", ("path", "b.cs")).GetProperty("code").GetString());
		if (cancel)
		{
			Ask(session, "script.cancel");
		}
		else
		{
			session.Dispose();
		}

		Assert.Equal("script.cancelled", (await Next(events)).GetProperty("code").GetString());
	}

	[Fact]
	public async Task Script_ThatFails_SaysWhy()
	{
		var events = Channel.CreateUnbounded<string>();
		using var session = Session(new Scripts(static (_, _, _) => throw new InvalidOperationException("Broken.")), text => events.Writer.TryWrite(text));

		Ask(session, "script.import", ("path", "a.cs"));

		var failed = await Next(events);
		Assert.Equal("script.failed", failed.GetProperty("type").GetString());
		Assert.Equal("Broken.", failed.GetProperty("message").GetString());
	}

	[Fact]
	public async Task Script_ThatIsTooOld_ComesWithItsUpdate()
	{
		var events = Channel.CreateUnbounded<string>();
		var scripts = new Scripts(static (_, _, _) => throw new OldScriptException(
			new() { Severity = ProblemSeverity.Error, Code = "script.library-old", Path = string.Empty, Message = "Old." },
			new() { Version = "2", Lines = [new() { Old = "a", New = "b" }, new() { Old = "c" }] }));
		using var session = Session(scripts, text => events.Writer.TryWrite(text));

		Ask(session, "script.import", ("path", "a.cs"));

		var failed = await Next(events);
		Assert.Null(scripts.Update);
		Assert.Equal("script.library-old", failed.GetProperty("code").GetString());
		Assert.Equal("""{"version":"2","lines":[{"old":"a","new":"b"},{"old":"c","new":null}]}""", failed.GetProperty("update").GetRawText());

		Ask(session, "script.import", ("path", "a.cs"), ("update", "2"));
		await Next(events);
		Assert.Equal("2", scripts.Update);
	}

	[Fact]
	public void Script_WithoutAnImporter_IsAnError() =>
		Assert.Equal("script.unavailable", Ask(Session(), "script.import", ("path", "a.cs")).GetProperty("code").GetString());

	private static async Task<JsonElement> Next(Channel<string> events) =>
		JsonElement.Parse(await events.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(FromSeconds(10)));

	private sealed class Scripts(Func<string, Action<string, string?>, CancellationToken, Task<string>> export) : IScriptImporter
	{
		public string? Update { get; private set; }

		public Task<string> ExportAsync(string path, string? update, Action<string, string?> progress, CancellationToken cancellation)
		{
			Update = update;
			return export(path, progress, cancellation);
		}
	}

	private sealed class Control : IProfileControl
	{
		public List<string> Started { get; } = [];
		public bool RestartIfRunning(string profileId) => false;
		public void Run(string profileId) => Started.Add(profileId);
		public void Stop() { }
	}
}
