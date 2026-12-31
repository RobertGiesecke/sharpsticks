using System.Collections.Concurrent;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>The made-up extensions that the browser checks of the page use answer as the real ones do.</summary>
public sealed class SimulatedBuildTests : IDisposable
{
	private const string Mine = "Mine.Extensions";
	private const string Type = """{ "type": "globals.steps", "category": "modifier", "properties": [] }""";
	private static readonly TimeSpan _Patience = Patience.Limit;

	private readonly string _Home = Path.Combine(Path.GetTempPath(), "sharpsticks-simulated-" + Guid.NewGuid().ToString("N"));
	private readonly BlockingCollection<string> _Answers = [];
	private SimulatedBuilds? _Builds;

	private string KindsFile => Path.Combine(_Home, "kinds.json");

	public SimulatedBuildTests() => Directory.CreateDirectory(_Home);

	public void Dispose()
	{
		_Builds?.Dispose();
		Directory.Delete(_Home, recursive: true);
	}

	private void Say(string extensions, string more = "", string kinds = "") =>
		SafeWrite.Replace(KindsFile, $$"""{ "state": "ok", "errors": [], "packagesToAgree": [], "kinds": [{{kinds}}], "extensions": { {{extensions}} } {{more}} }""");

	private EditorSession Session(string extensions, string kinds = "", string? routes = null)
	{
		Say(extensions, kinds: kinds);
		var code = new CustomCode(Path.Combine(_Home, "custom"), "1.0.0", static () => [], static (_, _) => { });
		_Builds = new(KindsFile, code) { BuildTime = TimeSpan.FromMilliseconds(50) };
		var store = new ProfileStore(new(Path.Combine(_Home, "profiles")), static () => null) { GlobalsOf = _Builds.GlobalsOf };
		store.Create("Test", Json(routes ?? AxisRoute()));
		var session = new EditorSession(store, "secret", null) { Services = new() { Custom = _Builds.Code, Builds = _Builds, Feed = _Builds, News = new(_Builds) }, Answer = _Answers.Add, Parts = new PartText() };
		session.Handle(EditorHello.Text);
		return session;
	}

	/// <summary>Waits for the answer if it comes later.</summary>
	private JsonElement Ask(EditorSession session, string type, string more = """ "more": 0 """)
	{
		var text = PartText.Handle(session, $$"""{ "type": "{{type}}", "id": 5, "profile": "test", {{more}} }""");
		if (string.IsNullOrEmpty(text))
		{
			Assert.True(_Answers.TryTake(out text, _Patience), "There was no answer.");
			((PartText)session.Parts!).Learn(text);
		}

		using var document = JsonDocument.Parse(text!);
		return document.RootElement.Clone();
	}

	private JsonElement Done(EditorSession session, string type, string more)
	{
		var reply = Ask(session, type, more);
		Assert.True(reply.GetProperty("type").GetString() == "reply", reply.GetRawText());
		return reply;
	}

	private string Rows(EditorSession session) => string.Join("; ", Ask(session, "extensions.list").GetProperty("extensions").EnumerateArray().Select(static row =>
		$"{row.GetProperty("package").GetString()} {row.GetProperty("scope").GetString()} {(row.GetProperty("follow").GetBoolean() ? "follow" : "pinned")} {row.GetProperty("version").GetString() ?? "nothing"} {row.GetProperty("state").GetString()}"));

	private async Task Until(EditorSession session, string rows)
	{
		// The page asks too, and a version that is new to the profile is stored after that, on another thread.
		await Wait(() =>
		{
			Ask(session, "kinds.get");
			return Rows(session) == rows && !Ask(session, "profile.get").GetRawText().Contains($"\"{PackageDto.NothingBuilt}\"", StringComparison.Ordinal);
		}, () => $"{Rows(session)}, stored: {Ask(session, "profile.get")}");
	}

	[Fact]
	public async Task ANewExtension_IsBuilt_AndFollowed()
	{
		using var session = Session($""" "created": [{Type}] """);
		Assert.Equal(string.Empty, Rows(session));
		Assert.Equal("none", Ask(session, "extensions.check", """ "package": "Mine.Extensions" """).GetProperty("problem").GetString() ?? "none");
		Done(session, "extensions.create", $""" "scope": "profile", "package": "{Mine}" """);
		Assert.NotNull(Ask(session, "extensions.check", """ "package": "mine.extensions" """).GetProperty("problem").GetString());
		Assert.Equal("package.id", Ask(session, "extensions.create", $""" "scope": "profile", "package": "{Mine}" """).GetProperty("code").GetString());

		await Until(session, $"{Mine} profile follow 1.0.0-debug.1 ok");
		Assert.Equal((Mine, "globals.steps"), Ask(session, "kinds.get").GetProperty("kinds")[0] is var kind ? (kind.GetProperty("package").GetString(), kind.GetProperty("type").GetString()) : default);

		// Files were saved.
		Say($""" "created": [{Type}] """, """, "newer": "ready" """);
		await Wait(() => Ask(session, "kinds.get").GetProperty("newer").GetString() == "ready");
		Assert.Equal($"{Mine} profile follow 1.0.0-debug.1 ok", Rows(session));
		Done(session, "custom.reload", """ "more": 0 """);
		Assert.Equal($"{Mine} profile follow 1.0.0-debug.2 ok", Rows(session));
		Assert.Equal("none", Ask(session, "kinds.get").GetProperty("newer").GetString() ?? "none");

		// Back to an older one, and on again.
		Done(session, "extensions.pin", $""" "package": "{Mine}", "version": "1.0.0-debug.1" """);
		Assert.Equal($"{Mine} profile pinned 1.0.0-debug.1 ok", Rows(session));
		Done(session, "extensions.follow", $""" "package": "{Mine}" """);
		Assert.Equal("ready", Ask(session, "kinds.get").GetProperty("newer").GetString());

		Assert.Equal("1.0.0", Done(session, "extensions.pack", $""" "package": "{Mine}" """).GetProperty("version").GetString());
		Assert.Equal("package.exists", Ask(session, "extensions.pack", $""" "package": "{Mine}" """).GetProperty("code").GetString());

		Done(session, "extensions.scope", $""" "package": "{Mine}", "scope": "global" """);
		Assert.StartsWith($"{Mine} global follow", Rows(session), StringComparison.Ordinal);
		Done(session, "extensions.remove", $""" "package": "{Mine}", "scope": "global" """);
		Assert.Equal(string.Empty, Rows(session));
		Assert.False(Directory.Exists(Path.Combine(_Home, "custom")));
	}

	/// <summary>The states of the code are stored on other threads, so an old one can come last.</summary>
	[Fact]
	public void AnOldState_DoesNotTakeBackAVersion()
	{
		var state = CustomBuildState.None with { Moved = [Entry("1.0.0-debug.1")], MovedFrom = [Entry(PackageDto.NothingBuilt)] };
		PackageDto other = new() { Id = "Other.Extensions", Version = PackageDto.NothingBuilt, Follow = true };
		Assert.Equal([other, Entry("1.0.0-debug.1")], EditorSession.MovedSince([other, Entry(PackageDto.NothingBuilt)], state));
		// Reloaded in the meantime, or a version was chosen.
		Assert.Equal([Entry("1.0.0-debug.2")], EditorSession.MovedSince([Entry("1.0.0-debug.2")], state));
		Assert.Equal([Entry(PackageDto.NothingBuilt) with { Follow = false }], EditorSession.MovedSince([Entry(PackageDto.NothingBuilt) with { Follow = false }], state));

		static PackageDto Entry(string version) => new() { Id = Mine, Version = version, Follow = true };
	}

	[Fact]
	public async Task OldCode_IsMigrated()
	{
		using var session = Session(""" "sources": [ { "package": "Globals.Extensions", "folder": "globals", "old": true } ] """, Type,
			AxisRoute(extra: """, "modifier": { "kind": "custom", "type": "globals.steps", "values": {} }"""));
		Assert.Equal("globals", Ask(session, "extensions.list").GetProperty("migrate")[0].GetProperty("folder").GetString());

		Done(session, "extensions.migrate", $""" "folder": "globals", "package": "{Mine}" """);

		await Until(session, $"{Mine} global follow 1.0.0-debug.1 ok");
		var list = Ask(session, "extensions.list");
		Assert.Equal((0, 1), (list.GetProperty("migrate").GetArrayLength(), list.GetProperty("extensions")[0].GetProperty("uses").GetArrayLength()));
	}

	[Fact]
	public void TheFile_SaysWhatIsThere()
	{
		using var session = Session(
			"""
			"sources": [ { "package": "Copied.Extensions", "agreed": false } ],
			"packages": [ { "package": "Shared.Tools", "version": "1.0.0-debug.4" }, { "package": "Shared.Tools", "version": "1.0.0" }, { "package": "Other.Tools", "version": "2.0.0", "agreed": false, "offers": [ { "type": "other.one", "category": "modifier", "description": "Does it.", "properties": [] } ] },
				{ "package": "SharpSticks.Shared", "version": "1.0.0" } ],
			"global": [ { "package": "Shared.Tools", "version": "1.0.0" }, { "package": "Copied.Extensions", "version": "0.0.0-debug", "follow": true } ],
			"programs": [ { "id": "one", "name": "One" } ]
			""");
		Assert.Equal("Shared.Tools global pinned 1.0.0 ok; Copied.Extensions global follow nothing agree", Rows(session));
		var list = Ask(session, "extensions.list");
		Assert.Equal(("Other.Tools", "One"), (Assert.Single(list.GetProperty("available").EnumerateArray()).GetProperty("package").GetString(), list.GetProperty("programs")[0].GetProperty("name").GetString()));
		var other = list.GetProperty("available")[0];
		Assert.Equal((false, "known", "Does it."), (other.GetProperty("allowed").GetBoolean(), other.GetProperty("offersState").GetString(), other.GetProperty("offers")[0].GetProperty("description").GetString()));

		// A restored state had other versions, and one of them is gone.
		var document = ProfileJson.Parse(Json(AxisRoute()));
		var asBefore = document with { Packages = [new() { Id = "Shared.Tools", Version = "1.0.0-debug.4", Global = true }] };
		Assert.Equal("1.0.0-debug.4", _Builds!.GlobalsOf(ProfileJson.Write(asBefore))!.Value[0].Version);
		var gone = document with { Packages = [new() { Id = "Shared.Tools", Version = "1.0.0-debug.3", Global = true }] };
		Assert.Equal("1.0.0-debug.3", Assert.Single(_Builds.Get(LoadedProfile.FromDocument(gone)).Replaced).Version);
	}

	[Fact]
	public void ANewClass_IsCheckedBeforeAnythingIsCreated()
	{
		using var session = Session("");
		Assert.NotNull(Done(session, "extensions.check", """ "kind": "modifier", "class": "Delay" """).GetProperty("classProblem").GetString());
		Assert.Null(Done(session, "extensions.check", """ "kind": "modifier", "class": "Soft centre" """).GetProperty("classProblem").GetString());

		Assert.Equal("custom.class", Ask(session, "extensions.create", $""" "scope": "profile", "package": "{Mine}", "kind": "modifier", "class": "Delay" """).GetProperty("code").GetString());
		Assert.Equal(string.Empty, Rows(session));
		Done(session, "extensions.create", $""" "scope": "profile", "package": "{Mine}", "kind": "modifier", "class": "Soft centre" """);
		Assert.Equal("mine.extensions/Extensions/Pause.cs",
			Done(session, "extensions.addClass", $""" "package": "{Mine}", "kind": "macroAction", "class": "Pause" """).GetProperty("file").GetString());
		Assert.Equal("extension.unknown", Ask(session, "extensions.addClass", """ "package": "Not.Here", "kind": "modifier", "class": "A" """).GetProperty("code").GetString());
		Assert.Equal("custom.class", Ask(session, "extensions.addClass", $""" "package": "{Mine}", "kind": "else", "class": "A" """).GetProperty("code").GetString());
	}

	[Fact]
	public void AScript_IsPacked_Added_AndPackedAgain()
	{
		using var session = Session("");
		var path = Path.Combine(Path.GetTempPath(), "mouse-assist.cs");
		var json = JsonSerializer.Serialize(path);
		Assert.NotNull(Done(session, "extensions.check", $""" "package": "MouseAssist", "path": "mouse-assist.cs" """).GetProperty("problem").GetString());
		Assert.Null(Done(session, "extensions.check", $""" "package": "MouseAssist", "path": {json} """).GetProperty("problem").GetString());
		Assert.Equal("extension.unknown", Ask(session, "extensions.packScript", """ "package": "MouseAssist" """).GetProperty("code").GetString());

		Assert.Equal("1.0.1", Done(session, "extensions.packScript", $""" "package": "MouseAssist", "path": {json}, "scope": "profile" """).GetProperty("version").GetString());
		var row = Ask(session, "extensions.list").GetProperty("extensions").EnumerateArray().Single();
		Assert.Equal((path, "same", "1.0.1", "ok"), (row.GetProperty("script").GetProperty("path").GetString(), row.GetProperty("script").GetProperty("state").GetString(),
			row.GetProperty("version").GetString(), row.GetProperty("state").GetString()));

		Assert.Equal("1.0.2", Done(session, "extensions.packScript", """ "package": "MouseAssist" """).GetProperty("version").GetString());
		Assert.Equal("1.0.2", Ask(session, "extensions.list").GetProperty("extensions").EnumerateArray().Single().GetProperty("version").GetString());
	}

	[Fact]
	public void APackageOnNuGetOrg_IsFound_AskedAbout_AndUpdated()
	{
		const string Curves = "Acme.Curves";
		using var session = Session($$""" "online": [ { "package": "{{Curves}}", "versions": ["2.0.0", "1.0.0"], "by": "acme", "about": "Soft." }, { "package": "Plain.Library", "versions": ["9.0.0"], "tagged": false } ] """);

		var found = Assert.Single(Done(session, "extensions.search", """ "text": "soft" """).GetProperty("found").EnumerateArray());
		Assert.Equal((Curves, "2.0.0", "acme"), (found.GetProperty("package").GetString(), found.GetProperty("version").GetString(), found.GetProperty("by").GetString()));

		Done(session, "extensions.add", $""" "scope": "profile", "package": "{Curves}", "version": "1.0.0" """);
		Assert.Equal($"{Curves} profile pinned 1.0.0 agree", Rows(session));
		var asked = Assert.Single(Ask(session, "kinds.get").GetProperty("packagesToAgree").EnumerateArray());
		Assert.Equal(("nuget", "acme"), (asked.GetProperty("origin").GetString(), asked.GetProperty("by").GetString()));

		// Looking changes nothing.
		var look = Done(session, "extensions.look", $""" "package": "{Curves}" """);
		Assert.Equal(("2.0.0", true), (look.GetProperty("newer").GetString(), look.GetProperty("isThere").GetBoolean()));
		Assert.Contains("pinned 1.0.0", Rows(session));

		// Only what the user has read about.
		Assert.Equal("package.version", Ask(session, "extensions.update", $""" "package": "{Curves}", "version": "1.5.0", "origin": "nuget" """).GetProperty("code").GetString());
		Assert.Equal("package.version", Ask(session, "extensions.update", $""" "package": "{Curves}", "version": "2.0.0", "origin": "file" """).GetProperty("code").GetString());
		Assert.Equal("2.0.0", Done(session, "extensions.update", $""" "package": "{Curves}", "version": "2.0.0", "origin": "nuget" """).GetProperty("version").GetString());
		// That was the question before its code runs too.
		Assert.Empty(Ask(session, "kinds.get").GetProperty("packagesToAgree").EnumerateArray());
		Assert.Equal(JsonValueKind.Null, Done(session, "extensions.look", $""" "package": "{Curves}" """).GetProperty("newer").ValueKind);
		Assert.Contains("pinned 2.0.0", Rows(session));
		Done(session, "extensions.pin", $""" "package": "{Curves}", "version": "1.0.0" """);
		Assert.Contains("pinned 1.0.0", Rows(session));
		Assert.Equal("package.missing", Ask(session, "extensions.pin", $""" "package": "{Curves}", "version": "3.0.0" """).GetProperty("code").GetString());
	}

	[Fact]
	public void MadeUpInputsAndSteps_CanBeTried()
	{
		using var session = Session("", """
			{ "type": "globals.axis", "category": "source", "output": "axis", "properties": [ { "name": "left", "value": "buttonSource" } ] },
			{ "type": "globals.both", "category": "source", "output": "button", "properties": [ { "name": "first", "value": "buttonSource" } ] },
			{ "type": "globals.tap", "category": "macroAction", "properties": [] }
			""");
		Assert.Equal([0.5, 0.5], Source("globals.axis"));
		Assert.Equal([1, 1], Source("globals.both"));

		var action = Done(session, "action.open", """ "action": { "kind": "custom", "type": "globals.tap", "values": { } } """).GetProperty("instance").GetInt64();
		Assert.Equal((true, 1), Step(action, true));
		Assert.Equal((true, 0), Step(action, false));
		Assert.Equal((false, 1), Step(action, false));

		double[] Source(string type)
		{
			var instance = Done(session, "source.open", $$""" "source": { "type": "{{type}}", "settings": { "left": { "kind": "button", "device": "stick", "button": 1 } } } """).GetProperty("instance").GetInt64();
			return
			[
				Done(session, "source.step", $$""" "instance": {{instance}}, "inputs": { "settings": { "left": 0.5 } } """).GetProperty("output").GetDouble(),
				Done(session, "source.step", $$""" "instance": {{instance}} """).GetProperty("output").GetDouble(),
			];
		}

		(bool, int) Step(long instance, bool isStart)
		{
			var reply = Done(session, "action.step", $""" "instance": {instance}, "elapsedMs": 60, "run": {(isStart ? "true" : "false")} """);
			return (reply.GetProperty("running").GetBoolean(), reply.GetProperty("sent").GetArrayLength());
		}
	}

	/// <param name="isDone">What to wait for.</param>
	/// <param name="now">What there is instead, for the message.</param>
	private static async Task Wait(Func<bool> isDone, Func<string>? now = null)
	{
		var end = Environment.TickCount64 + (long)_Patience.TotalMilliseconds;
		while (!isDone())
		{
			Assert.True(Environment.TickCount64 < end, now?.Invoke());
			await Task.Delay(20, TestContext.Current.CancellationToken);
		}
	}
}
