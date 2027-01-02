using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>When edits become the profile, and which versions the app keeps by itself. With the app's own store in a temporary folder.</summary>
public sealed class EditorSavingTests : IDisposable
{
	/// <summary>A route of a kind that no version knows, which is an error.</summary>
	private const string Error = """, { "kind": "unsupported", "id": "u", "layer": "main", "description": "x" }""";

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly string _Original = Json(ButtonRoute);
	private readonly ProfileStore _Store;
	private readonly EditorServices _Services;
	private readonly ManualClock _Clock = new();
	private readonly Runner _Runner;
	private readonly List<IDisposable> _Open = [];

	public EditorSavingTests()
	{
		_Store = new(new(_Folder), () => _Runner!.Running is { } id ? _Store!.Find(id) : null);
		_Runner = new();
		_Store.Create("Test", _Original);
		_Services = new() { Status = _Runner, Clock = _Clock };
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

	private sealed class Runner : IProfileControl, IProfileStatus
	{
		public string? Running { get; private set; }
		public event Action? Changed;
		public bool RestartIfRunning(string profileId) => Running == profileId;

		/// <summary>Whether the running process can take a new state of its file.</summary>
		public bool TakesOver { get; set; }

		public List<(string Curve, IReadOnlyDictionary<string, double> Values)> Tuned { get; } = [];

		public bool Tune(string profileId, string curve, IReadOnlyDictionary<string, double> values)
		{
			if (Running != profileId)
			{
				return false;
			}

			Tuned.Add((curve, values));
			return true;
		}

		public List<OutputTest?> Tested { get; } = [];
		public List<OutputSend?> Sent { get; } = [];

		public bool Send(string profileId, OutputSend? send)
		{
			Sent.Add(send);
			return Running == profileId;
		}

		public bool Test(string profileId, OutputTest? test)
		{
			Tested.Add(test);
			return Running == profileId;
		}

		public ProfileApplied ApplyIfRunning(string profileId) =>
			Running != profileId ? ProfileApplied.NotRunning : TakesOver ? ProfileApplied.TakenOver : ProfileApplied.Restarted;
		public void Run(string profileId) => Set(profileId);
		public void Stop() => Set(null);

		/// <summary>As if the app came to look only after the profile was stopped again.</summary>
		public void RunUnseen(string? profileId) => Running = profileId;

		private void Set(string? running)
		{
			Running = running;
			Changed?.Invoke();
		}
	}

	/// <summary>Time passes only when a test says so.</summary>
	private sealed class ManualClock : TimeProvider
	{
		private readonly List<Alarm> _Alarms = [];
		private TimeSpan _Now;

		public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
		{
			var alarm = new Alarm(this, () => callback(state));
			alarm.Change(dueTime, period);
			return alarm;
		}

		public void Pass(TimeSpan time)
		{
			_Now += time;
			foreach (var alarm in _Alarms.Where(alarm => alarm.Due <= _Now).ToList())
			{
				_Alarms.Remove(alarm);
				alarm.Ring();
			}
		}

		private sealed class Alarm(ManualClock clock, Action ring) : ITimer
		{
			public TimeSpan Due { get; private set; }
			public void Ring() => ring();

			public bool Change(TimeSpan dueTime, TimeSpan period)
			{
				Due = clock._Now + dueTime;
				clock._Alarms.Remove(this);
				clock._Alarms.Add(this);
				return true;
			}

			public void Dispose() => clock._Alarms.Remove(this);

			public ValueTask DisposeAsync()
			{
				Dispose();
				return ValueTask.CompletedTask;
			}
		}
	}

	/// <summary>What was edited while the file was broken is stored once somebody has repaired it, whether or not a page is there.</summary>
	[Fact]
	public async Task EditsOfABrokenFile_AreStored_WhenItIsRepaired()
	{
		var page = new Page(this);
		using var saver = new ProfileSaver(_Store, _Services);
		var path = _Store.Find("test")!.Path;
		var open = page.Ask("profile.get");
		File.WriteAllText(path, "{ broken");
		page.Ask("draft.save", ("branch", BranchList.MainId), ("baseRevision", open.GetProperty("revision").GetInt32()),
			("serial", open.GetProperty("serial").GetInt64()), ("document", JsonNode.Parse(_Original.Replace("Test profile", "Edited"))));
		Assert.Equal("{ broken", await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));

		File.WriteAllText(path, _Original);
		_Services.Sessions.NoticeFiles(_Store);

		using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		limit.CancelAfter(Patience.Limit);
		while (_Store.Read("test")?.Contains("Edited", StringComparison.Ordinal) != true)
		{
			await Task.Delay(20, limit.Token);
		}

		Assert.Null(_Store.ReadDraft("test", BranchList.MainId));
	}

	/// <summary>One window. It always knows the newest state, as the real page does after an event.</summary>
	private sealed class Page
	{
		private readonly EditorSession _Session;

		public Page(EditorSavingTests test)
		{
			_Session = new(test._Store, "secret", test._Runner) { Services = test._Services, Push = text => { lock (Events) Events.Add(JsonElement.Parse(text)); } };
			test._Open.Add(_Session);
			_Session.Handle(EditorHello.Text);
		}

		public List<JsonElement> Events { get; } = [];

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

		/// <returns>The code of the error. Null if it was taken.</returns>
		public string? Refuse(string request) =>
			JsonElement.Parse(_Session.Handle(request)).TryGetProperty("code", out var code) ? code.GetString() : null;

		public JsonElement Save(string document, string? cause = null, string? branch = null)
		{
			var now = branch is null ? Ask("profile.get") : Ask("profile.get", ("branch", branch));
			return Ask("draft.save", ("branch", now.GetProperty("branch").GetString()), ("baseRevision", now.GetProperty("revision").GetInt32()),
				("serial", now.GetProperty("serial").GetInt64()), ("cause", cause), ("document", JsonNode.Parse(document)));
		}
	}

	private Page NewPage() => new(this);

	private ProfileSaver NewSaver()
	{
		var saver = new ProfileSaver(_Store, _Services);
		_Open.Add(saver);
		return saver;
	}

	private static string Named(string name) => Json(ButtonRoute).Replace("Test profile", name);

	/// <summary>A profile with this many more routes.</summary>
	private static string With(int routes) => Json(ButtonRoute + string.Concat(Enumerable.Range(2, routes).Select(static number =>
		$$"""
		, { "kind": "button", "id": "r{{number}}", "layer": "main", "source": { "kind": "button", "device": "stick", "button": {{number}} },
		    "target": { "kind": "outputButton", "output": "vjoy", "button": {{number}} } }
		""")));

	private ProfileDocument InFile => ProfileJson.Parse(_Store.Read("test")!);

	private bool HasDraft => _Store.ReadDraft("test", BranchList.MainId) is not null;

	private int KeptCount => _Store.Versions("test").Length;

	/// <summary>The newest version.</summary>
	private (ProfileDocument Document, VersionInfo Info) Kept
	{
		get
		{
			var newest = _Store.Versions("test").MaxBy(static version => version.SavedAt)!;
			return (ProfileJson.Parse(_Store.ReadVersion("test", newest)!), _Store.Branches("test").Versions[newest.Version]);
		}
	}

	/// <summary>What the app does by itself after a start or stop happens on another thread.</summary>
	private static async Task Until(Func<bool> condition)
	{
		for (var tries = 0; tries < 500 && !condition(); tries++)
		{
			await Task.Delay(10, TestContext.Current.CancellationToken);
		}

		Assert.True(condition());
	}

	// ---- What is the profile ---------------------------------------------------------------------

	[Fact]
	public void NotRunning_AValidEdit_IsTheProfile()
	{
		var reply = NewPage().Save(Named("Changed"));

		Assert.Equal("Changed", InFile.Name);
		Assert.False(HasDraft);
		Assert.True(reply.GetProperty("stored").GetBoolean());
		Assert.Equal(_Store.Revision("test"), reply.GetProperty("revision").GetInt32());
	}

	[Fact]
	public void NotRunning_AnEditWithErrors_LeavesTheLastValidState()
	{
		var page = NewPage();
		page.Save(Named("Good"));

		var reply = page.Save(Json(ButtonRoute + Error));

		Assert.False(reply.TryGetProperty("stored", out _));
		Assert.Equal("Good", InFile.Name);
		Assert.Equal(2, page.Ask("profile.get").GetProperty("draft").GetProperty("document").GetProperty("routes").GetArrayLength());

		page.Save(Named("Fixed"));

		Assert.Equal("Fixed", InFile.Name);
		Assert.False(HasDraft);
	}

	[Fact]
	public void Running_EditsWaitForApply()
	{
		_Runner.Run("test");

		var reply = NewPage().Save(Named("Held"));

		Assert.False(reply.TryGetProperty("stored", out _));
		Assert.Equal("Test profile", InFile.Name);
		Assert.True(HasDraft);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Apply_SaysWhetherTheOutputsWereOpenedAgain(bool takesOver)
	{
		_Runner.Run("test");
		_Runner.TakesOver = takesOver;
		var (page, other) = (NewPage(), NewPage());
		var now = page.Ask("profile.get");

		var reply = page.Ask("profile.apply", ("baseRevision", now.GetProperty("revision").GetInt32()), ("document", JsonNode.Parse(Named("Applied"))));

		Assert.True(reply.GetProperty("restarted").GetBoolean());
		Assert.Equal(!takesOver, reply.GetProperty("outputsRecreated").GetBoolean());
		var told = Assert.Single(other.Events, static message => message.GetProperty("type").GetString() == "profile.applied");
		Assert.Equal(("test", reply.GetProperty("revision").GetInt32(), !takesOver),
			(told.GetProperty("profile").GetString(), told.GetProperty("revision").GetInt32(), told.GetProperty("outputsRecreated").GetBoolean()));
		Assert.DoesNotContain(page.Events, static message => message.GetProperty("type").GetString() == "profile.applied");
	}

	private const string Tunable =
		"""
		"c-fine": { "kind": "curve", "max": 0.5 },
		"c-blend": { "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "ref", "curve": "c-fine" },
		             "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } } ] }
		""";

	[Fact]
	public void OutputSend_ReachesTheRunningProfile_WithWhatToPress_OrTheEndOfIt()
	{
		const string hat = """{ "type": "output.send", "id": 5, "profile": "test", "send": { "output": "vjoy", "hat": 1, "direction": "upRight", "times": 3 } }""";
		var page = NewPage();
		Assert.Contains("profile.stopped", page.Refuse(hat));
		Assert.Empty(_Runner.Sent);

		_Runner.Run("test");
		Assert.Null(page.Refuse(hat));
		Assert.Null(page.Refuse("""{ "type": "output.send", "id": 6, "profile": "test", "send": { "output": "vjoy", "axis": "x" } }"""));
		Assert.Null(page.Refuse("""{ "type": "output.send", "id": 7, "profile": "test" }"""));
		Assert.Equal([new() { Output = "vjoy", Hat = 1, Direction = HatDirection.UpRight, Times = 3 }, new() { Output = "vjoy", Axis = Axis.X }, null], _Runner.Sent);

		// Nothing, two things at once, a hat without a direction, and far too often.
		foreach (var wrong in (string[])["""{ "output": "vjoy" }""", """{ "output": "vjoy", "axis": "x", "button": 1 }""", """{ "output": "vjoy", "hat": 1 }""", """{ "output": "vjoy", "button": 1, "times": 100 }"""])
		{
			Assert.Contains("request.invalid", page.Refuse($$"""{ "type": "output.send", "id": 8, "profile": "test", "send": {{wrong}} }"""));
		}

		Assert.Equal(3, _Runner.Sent.Count);
		Assert.False(HasDraft);
	}

	/// <summary>A page on a profile with curves that runs.</summary>
	private (Page Page, int Revision) Tuning()
	{
		var page = NewPage();
		var now = page.Ask("profile.get");
		var routes = AxisRoute(extra: """, "modifier": { "kind": "ref", "curve": "c-fine" }""") + ","
			+ AxisRoute("pitch", source: "y", target: "y", extra: """, "modifier": { "kind": "curve", "exponent": 2 }""");
		var applied = page.Ask("profile.apply", ("baseRevision", now.GetProperty("revision").GetInt32()), ("document", JsonNode.Parse(Json(routes, curves: Tunable))));
		_Runner.Run("test");
		return (page, applied.GetProperty("revision").GetInt32());
	}

	private static string Tune(int revision, string curve, string values) =>
		$$"""{ "type": "curve.tune", "id": 5, "profile": "test", "revision": {{revision}}, "curve": "{{curve}}", "values": {{values}} }""";

	[Fact]
	public void OutputTest_ReachesTheRunningProfile_AndStoresNothing()
	{
		const string held = """{ "type": "output.test", "id": 5, "profile": "test", "test": { "output": { "id": "a", "type": "contoso.light", "values": { "light": 3 } }, "value": { "red": "full" } } }""";
		var page = NewPage();
		Assert.Contains("profile.stopped", page.Refuse(held));
		Assert.Empty(_Runner.Tested);

		_Runner.Run("test");
		Assert.Null(page.Refuse(held));
		Assert.Null(page.Refuse("""{ "type": "output.test", "id": 6, "profile": "test" }"""));
		Assert.Contains("request.invalid", page.Refuse("""{ "type": "output.test", "id": 7, "profile": "test", "test": { "value": 1 } }"""));

		Assert.Equal(2, _Runner.Tested.Count);
		Assert.Equal((3, "full"), ((int)_Runner.Tested[0]!.Output.Values["light"]!, (string)_Runner.Tested[0]!.Value["red"]!));
		Assert.Null(_Runner.Tested[1]);
		Assert.False(HasDraft);
	}

	[Fact]
	public void Tune_ReachesTheRunningProfile_AndStoresNothing()
	{
		var (page, revision) = Tuning();
		var file = File.ReadAllText(Directory.GetFiles(_Folder, "*.sharpsticks.json").Single());

		Assert.Null(page.Refuse(Tune(revision, "c-fine", """{ "max": 0.25 }""")));
		Assert.Null(page.Refuse(Tune(revision, "route:pitch", """{ "exponent": 1.5, "saturation": 0.9 }""")));

		Assert.Equal(["c-fine", "route:pitch"], _Runner.Tuned.Select(static tune => tune.Curve));
		Assert.Equal(0.25, _Runner.Tuned[0].Values["max"]);
		Assert.Equal((1.5, 0.9), (_Runner.Tuned[1].Values["exponent"], _Runner.Tuned[1].Values["saturation"]));
		Assert.Equal(file, File.ReadAllText(Directory.GetFiles(_Folder, "*.sharpsticks.json").Single()));
		Assert.Equal(revision, page.Ask("profile.get").GetProperty("revision").GetInt32());
		Assert.False(HasDraft);
	}

	[Theory]
	[InlineData("c-none", """{ "max": 1 }""", "curve.unknown")]
	// A reference has the name of the curve it refers to.
	[InlineData("route:roll", """{ "max": 1 }""", "curve.unknown")]
	[InlineData("c-fine", """{ "saturation": 0 }""", "curve.value")]
	[InlineData("c-fine", """{ "factorLow": 0.5 }""", "curve.value")]
	[InlineData("c-fine", """{ "max": "1" }""", "request.invalid")]
	[InlineData("c-blend", """{ "offsetDecayMs": 200 }""", "curve.needsApply")]
	public void Tune_RefusesWhatTheProfileCantTake(string curve, string values, string code)
	{
		var (page, revision) = Tuning();

		Assert.Equal(code, page.Refuse(Tune(revision, curve, values)));
		Assert.Empty(_Runner.Tuned);
	}

	[Fact]
	public void Tune_IsOnlyForTheStateThatRuns()
	{
		var (page, revision) = Tuning();

		Assert.Equal("revision.stale", page.Refuse(Tune(revision - 1, "c-fine", """{ "max": 1 }""")));
		_Runner.Stop();
		Assert.Equal("profile.stopped", page.Refuse(Tune(revision, "c-fine", """{ "max": 1 }""")));
		Assert.Empty(_Runner.Tuned);
	}

	[Fact]
	public void Apply_OfAProfileThatDoesNotRun_SaysNothingAboutOutputs()
	{
		var (page, other) = (NewPage(), NewPage());
		var now = page.Ask("profile.get");

		var reply = page.Ask("profile.apply", ("baseRevision", now.GetProperty("revision").GetInt32()), ("document", JsonNode.Parse(Named("Applied"))));

		Assert.False(reply.GetProperty("restarted").GetBoolean());
		Assert.False(reply.TryGetProperty("outputsRecreated", out _));
		Assert.DoesNotContain(other.Events, static message => message.GetProperty("type").GetString() == "profile.applied");
	}

	[Fact]
	public void AnotherProfileRuns_ThisOneIsSaved()
	{
		_Store.Create("Other", _Original.Replace("\"id\": \"test\"", "\"id\": \"other\""));
		_Runner.Run("other");

		NewPage().Save(Named("Changed"));

		Assert.Equal("Changed", InFile.Name);
	}

	[Fact]
	public async Task Stopped_WhatWasHeld_IsTheProfile()
	{
		NewSaver();
		var page = NewPage();
		_Runner.Run("test");
		page.Save(Named("Held"));

		_Runner.Stop();

		await Until(() => InFile.Name == "Held" && !HasDraft);
		await Until(() => { lock (page.Events) return page.Events.Any(static message => message.TryGetProperty("cause", out var cause) && cause.GetString() == "saved"); });
	}

	[Fact]
	public async Task StoppedBeforeTheStartWasSeen_WhatWasHeld_IsTheProfile()
	{
		NewSaver();
		_Runner.RunUnseen("test");
		NewPage().Save(Named("Held"));
		Assert.True(HasDraft);

		_Runner.Stop();

		await Until(() => InFile.Name == "Held" && !HasDraft);
	}

	[Fact]
	public void Closing_WaitsForWhatIsBeingStored()
	{
		var saver = NewSaver();
		_Runner.RunUnseen("test");
		NewPage().Save(Named("Held"));
		_Runner.RunUnseen(null);
		var closing = new Thread(saver.Dispose);

		// Nothing can be stored while this is held.
		lock (_Services.Sessions.Gate)
		{
			saver.SettleSoon("test");
			closing.Start();
			Assert.False(closing.Join(200));
		}

		closing.Join();
		Assert.Equal("Held", InFile.Name);
		Assert.False(HasDraft);
	}

	[Fact]
	public async Task Stopped_WithErrors_NothingIsStored()
	{
		NewSaver();
		_Runner.Run("test");
		NewPage().Save(Json(ButtonRoute + Error));

		_Runner.Stop();
		await Task.Delay(200, TestContext.Current.CancellationToken);

		Assert.Single(InFile.Routes!.Value);
		Assert.True(HasDraft);
	}

	[Fact]
	public async Task AppEndedWhileItRan_WhatWasHeld_IsTheProfileAtTheNextStart()
	{
		_Runner.Run("test");
		NewPage().Save(Named("Held"));
		_Runner.Stop();

		NewSaver();

		await Until(() => InFile.Name == "Held");
	}

	[Fact]
	public void Start_RunsWhatWasHeld_EvenRightAfterTheStop()
	{
		var page = NewPage();
		_Runner.Run("test");
		page.Save(Named("Held"));
		_Runner.Stop();

		var reply = page.Ask("profile.run", ("mode", "manual"));

		Assert.Equal("Held", InFile.Name);
		Assert.False(reply.TryGetProperty("startedWith", out _));
	}

	[Fact]
	public void Start_WithErrors_RunsTheLastValidState_AndSaysSo()
	{
		var page = NewPage();
		page.Save(Named("Good"));
		page.Save(Json(ButtonRoute + Error));

		var reply = page.Ask("profile.run", ("mode", "manual"));

		Assert.Equal("test", _Runner.Running);
		Assert.Equal("Good", InFile.Name);
		Assert.InRange(DateTime.UtcNow - reply.GetProperty("startedWith").GetDateTime(), TimeSpan.FromSeconds(-1), TimeSpan.FromMinutes(1));
	}

	[Fact]
	public void AnotherBranch_IsNeverTheProfileByItself()
	{
		var page = NewPage();
		var branch = page.Ask("branch.create", ("name", "Other"), ("start", JsonNode.Parse(_Original)), ("document", JsonNode.Parse(Named("A")))).GetProperty("branch").GetString()!;

		page.Save(Named("B"), branch: branch);

		Assert.Equal("Test profile", InFile.Name);
		Assert.NotNull(_Store.ReadDraft("test", branch));
	}

	[Fact]
	public void SecondWindow_GetsTheSavedState_AndGoesOnFromIt()
	{
		var (first, second) = (NewPage(), NewPage());

		first.Save(Named("First"));

		var message = second.Events.Single(static message => message.GetProperty("type").GetString() == "profile.changed");
		Assert.Equal(("saved", "First"), (message.GetProperty("cause").GetString(), message.GetProperty("document").GetProperty("name").GetString()));
		var known = (Revision: message.GetProperty("revision").GetInt32(), Serial: message.GetProperty("serial").GetInt64());
		var reply = second.Ask("draft.save", ("baseRevision", known.Revision), ("serial", known.Serial), ("document", JsonNode.Parse(Named("Second"))));
		Assert.True(reply.GetProperty("stored").GetBoolean());
		Assert.Equal("Second", InFile.Name);
	}

	[Fact]
	public void SavedFile_IsNoChangeFromOutside()
	{
		var page = NewPage();
		page.Save(Named("Changed"));
		var revision = _Store.Revision("test");

		_Services.Sessions.NoticeFiles(_Store);

		Assert.Equal(revision, _Store.Revision("test"));
		Assert.DoesNotContain(page.Events, static message => message.GetProperty("type").GetString() == "profile.changed");
	}

	// ---- Automatic versions ----------------------------------------------------------------------

	[Fact]
	public void FirstEdit_KeepsWhatWasThere()
	{
		NewPage().Save(Named("Changed"));

		Assert.Equal(1, KeptCount);
		Assert.Equal(("Test profile", VersionInfo.Automatic), (Kept.Document.Name, Kept.Info.Kind));
	}

	[Fact]
	public void TenPlaces_AreKeptBeforeTheNextEdit()
	{
		var page = NewPage();
		foreach (var routes in Enumerable.Range(1, 10))
		{
			page.Save(With(routes));
		}

		Assert.Equal(1, KeptCount);

		Assert.True(page.Save(With(11)).TryGetProperty("version", out _));

		Assert.Equal(2, KeptCount);
		Assert.Equal(11, Kept.Document.Routes!.Value.Length);
		Assert.Equal("10 routes in Main", Kept.Info.About);
	}

	[Fact]
	public void WhatOnlyTheEditorRemembers_MakesNoVersion()
	{
		NewSaver();
		var page = NewPage();
		page.Save(WithUi("importDone"));
		_Clock.Pass(FromHours(1));

		Assert.Equal(0, KeptCount);
		Assert.True(InFile.Ui!.ContainsKey("importDone"));

		// The first real edit keeps what was there before it.
		page.Save(WithUi("importDone").Replace("Test profile", "Changed"));
		_Clock.Pass(FromHours(1));
		Assert.Equal(2, KeptCount);

		page.Save(Named("Changed"));
		_Clock.Pass(FromHours(1));
		Assert.Equal(2, KeptCount);
	}

	private static string WithUi(string key)
	{
		var profile = JsonNode.Parse(Json(ButtonRoute))!;
		profile["ui"] = new JsonObject { [key] = true };
		return profile.ToJsonString();
	}

	[Fact]
	public void OneValueManyTimes_IsOnePlace()
	{
		var page = NewPage();
		foreach (var number in Enumerable.Range(1, 30))
		{
			page.Save(Named($"Name {number}"));
		}

		Assert.Equal(1, KeptCount);
	}

	[Fact]
	public void HeldEdits_AreKeptToo_EvenWithErrors()
	{
		_Runner.Run("test");
		var page = NewPage();
		page.Save(With(12).Replace("\"button\": 1 }", "\"button\": 0 }"));
		page.Save(With(13));

		Assert.Equal(13, Kept.Document.Routes!.Value.Length);
		Assert.Equal("Test profile", InFile.Name);
		Assert.Single(InFile.Routes!.Value);
	}

	/// <summary>What the versions changed is noted when they are listed for the first time. That is no change of the profile, for nobody.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void ListingTheVersions_ChangesNothingElse(bool isRunning)
	{
		var folder = Path.Combine(_Folder, "versions", "test");
		Directory.CreateDirectory(folder);
		File.WriteAllText(Path.Combine(folder, "20201220-100000-000.json"), _Original);
		File.WriteAllText(Path.Combine(folder, "20201221-110000-000.json"), Named("Old"));
		if (isRunning)
		{
			_Runner.Run("test");
		}

		// After the start, which it would note at some time on another thread, with a version.
		NewSaver();
		var (page, other) = (NewPage(), NewPage());
		// With the game running, this waits for Apply.
		page.Save(Named("Edited"));
		_Clock.Pass(TimeSpan.FromHours(1));
		Assert.Equal(isRunning, HasDraft);
		page.Events.Clear();
		other.Events.Clear();
		List<string> applied = [];
		_Store.Applied += (_, version, _) => applied.Add(version);
		var list = Path.Combine(folder, "branches.json");
		Dictionary<string, string> Files() => Directory.GetFiles(_Folder, "*", SearchOption.AllDirectories).Where(file => file != list).ToDictionary(static file => file, static file => $"{File.GetLastWriteTimeUtc(file):O} {File.ReadAllText(file)}");
		var (files, known, revision, state) = (Files(), _Store.Branches("test"), _Store.Revision("test"), other.Ask("profile.get").GetRawText());
		Assert.False(known.Versions.ContainsKey("20201221-110000-000"));

		var versions = page.Ask("versions.list").GetProperty("versions").EnumerateArray().ToList();
		other.Ask("versions.list");
		_Services.Sessions.NoticeFiles(_Store);
		_Clock.Pass(TimeSpan.FromHours(1));

		Assert.Equal("name", _Store.Branches("test").Versions["20201221-110000-000"].About);
		Assert.Equal(KeptCount, versions.Count);
		Assert.Empty(page.Events);
		Assert.Empty(other.Events);
		Assert.Empty(applied);
		Assert.Equal(files, Files());
		Assert.Equal(known.Branches, _Store.Branches("test").Branches);
		Assert.Equal((known.Open, revision), (_Store.Branches("test").Open, _Store.Revision("test")));
		Assert.Equal(state, other.Ask("profile.get").GetRawText());
		// Its next edit isn't refused either.
		other.Save(Named("Next"));
	}

	[Fact]
	public void Pause_KeepsWhatWasChanged_Once()
	{
		NewSaver();
		var (page, other) = (NewPage(), NewPage());
		page.Save(Named("First"));
		_Clock.Pass(TimeSpan.FromMinutes(9));
		page.Save(Named("Second"));
		_Clock.Pass(TimeSpan.FromMinutes(9));
		Assert.Equal(1, KeptCount);
		other.Events.Clear();

		_Clock.Pass(TimeSpan.FromMinutes(1));

		Assert.Equal((2, "Second", "name"), (KeptCount, Kept.Document.Name, Kept.Info.About));
		Assert.Equal("versions.changed", Assert.Single(other.Events).GetProperty("type").GetString());

		_Clock.Pass(TimeSpan.FromHours(1));
		Assert.Equal(2, KeptCount);
	}

	[Theory]
	[InlineData(EditorSession.VersionCause)]
	[InlineData(EditorSession.TakeOverCause)]
	public void RestoreAndTakeOver_KeepWhatTheyReplace(string cause)
	{
		var page = NewPage();
		page.Save(Named("Mine"));

		page.Save(_Original, cause);

		Assert.Equal((2, "Mine"), (KeptCount, Kept.Document.Name));
		Assert.Equal("Test profile", InFile.Name);
	}

	[Fact]
	public void ChangedByHand_IsKeptBeforeTheNextEdit()
	{
		var page = NewPage();
		page.Save(Named("Mine"));
		File.WriteAllText(Directory.GetFiles(_Folder, "*.json").Single(), Named("By hand"));
		_Services.Sessions.NoticeFiles(_Store);

		page.Save(Named("Mine again"));

		Assert.Equal("By hand", Kept.Document.Name);
	}

	[Fact]
	public async Task Started_TheStateThatRuns_IsAVersionAndMarked()
	{
		NewSaver();
		var page = NewPage();
		page.Save(Named("Changed"));

		page.Ask("profile.run", ("mode", "manual"));
		await Until(() => KeptCount == 2);

		page.Save(Named("Later"));
		var marked = Assert.Single(page.Ask("versions.list").GetProperty("versions").EnumerateArray(), static version => version.TryGetProperty("runs", out _));
		Assert.Equal("Changed", page.Ask("versions.get", ("version", marked.GetProperty("version").GetString())).GetProperty("document").GetProperty("name").GetString());

		_Runner.Stop();
		Assert.DoesNotContain(page.Ask("versions.list").GetProperty("versions").EnumerateArray(), static version => version.TryGetProperty("runs", out _));
	}

	[Fact]
	public void Keep_NamesTheStateAsItIsNow()
	{
		var page = NewPage();
		page.Save(Named("Mine"));

		page.Ask("versions.keep", ("name", " Good one "));

		Assert.Equal((2, "Mine", "Good one"), (KeptCount, Kept.Document.Name, Kept.Info.Name));

		// The same state again gets a version of its own, because the first name is still wanted.
		page.Ask("versions.keep", ("name", "Better"));
		Assert.Equal((3, "Better"), (KeptCount, Kept.Info.Name));
	}

	[Fact]
	public void Name_CanBeGivenAndTakenAway()
	{
		var page = NewPage();
		page.Save(Named("Mine"));
		var version = page.Ask("versions.list").GetProperty("versions")[0].GetProperty("version").GetString();

		page.Ask("versions.name", ("version", version), ("name", "As it was"));
		Assert.Equal("As it was", page.Ask("versions.list").GetProperty("versions")[0].GetProperty("name").GetString());

		page.Ask("versions.note", ("version", version), ("note", " Before the new throttle "));
		Assert.Equal("Before the new throttle", page.Ask("versions.list").GetProperty("versions")[0].GetProperty("note").GetString());

		page.Ask("versions.name", ("version", version), ("name", null));
		Assert.Equal((null, "Before the new throttle"), (Kept.Info.Name, Kept.Info.Note));
	}

	[Fact]
	public void TwoFilesWithOneId_StartOnlyAfterOneHasGotAnother()
	{
		const string start = """{ "type": "profile.run", "id": 3, "profile": "test", "mode": "manual" }""";
		var original = Path.GetFileName(_Store.Find("test")!.Path);
		File.Copy(_Store.Find("test")!.Path, Path.Combine(_Folder, "zz copy.json"));
		var page = NewPage();

		var listed = Assert.Single(page.Ask("profiles.get").GetProperty("profiles").EnumerateArray());
		Assert.Equal(original, listed.GetProperty("file").GetString());
		Assert.Equal("zz copy.json", Assert.Single(listed.GetProperty("twins").EnumerateArray()).GetString());
		Assert.Equal("profile.twins", page.Refuse(start));
		Assert.Null(_Runner.Running);

		// Only files that are in question, and never a path.
		Assert.Equal("profile.single", page.Refuse("""{ "type": "profile.newId", "id": 3, "file": "../zz copy.json" }"""));

		var profiles = page.Ask("profile.newId", ("file", "zz copy.json")).GetProperty("profiles").EnumerateArray().ToList();
		Assert.Equal(2, profiles.Count);
		Assert.All(profiles, static profile => Assert.False(profile.TryGetProperty("twins", out _)));
		Assert.Equal(original, profiles.Single(static profile => profile.GetProperty("profile").GetString() == "test").GetProperty("file").GetString());
		Assert.Equal("profile.single", page.Refuse("""{ "type": "profile.newId", "id": 3, "file": "zz copy.json" }"""));

		page.Ask("profile.run", ("mode", "manual"));
		Assert.Equal("test", _Runner.Running);
	}

	[Fact]
	public void DamagedList_DoesNotStopTheSaving()
	{
		Directory.CreateDirectory(Path.Combine(_Folder, "versions", "test"));
		File.WriteAllText(Path.Combine(_Folder, "versions", "test", "branches.json"), "{");

		NewPage().Save(Named("Changed"));

		Assert.Equal("Changed", InFile.Name);
	}
}
