using System.Collections.Concurrent;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What the editor hears of the builds, and an Apply that needs one.</summary>
public sealed class CustomBuildSessionTests : CustomBuildTestBase
{
	[Fact]
	public void KindsGet_AnswersAtOnceAndTellsTheRest()
	{
		CreateGlobal();
		var events = new BlockingCollection<string>();
		using var session = Session(events);

		var first = Ask(session, """{ "type": "kinds.get", "id": 3, "profile": "test" }""");
		Assert.Equal(("building", 0), (first.GetProperty("state").GetString(), first.GetProperty("kinds").GetArrayLength()));
		WaitFor(events, "ok");

		var kinds = Ask(session, """{ "type": "kinds.get", "id": 4, "profile": "test" }""").GetProperty("kinds").EnumerateArray();
		Assert.Contains("globals.steps", kinds.Select(static kind => kind.GetProperty("type").GetString()));

		var curve = Ask(session, """
			{ "type": "modifier.simulate", "id": 5, "profile": "test", "modifier": { "kind": "custom", "type": "globals.steps", "values": { "count": 1 } },
			  "sweep": { "from": 0, "to": 1, "points": 3 } }
			""");
		Assert.Equal([0, 0, 1], curve.GetProperty("outputs").EnumerateArray().Select(static value => value.GetDouble()));
		Assert.Equal("request.invalid", Ask(session, """
			{ "type": "modifier.simulate", "id": 6, "profile": "test", "modifier": { "kind": "curve" }, "sweep": { "points": 100000 } }
			""").GetProperty("code").GetString());
	}

	[Fact]
	public void TypesAreOffered_ToAProfileThatUsesNoneYet()
	{
		var events = new BlockingCollection<string>();
		using var session = Session(events);
		Assert.False(CustomCodeNeed.UsesCustomTypes(Load(Json(AxisRoute()))));

		// Its own code, as "New custom modifier…" makes it.
		Ask(session, """{ "type": "extensions.create", "id": 2, "profile": "test", "scope": "profile", "package": "Hunternet.Extensions" }""");
		Assert.Equal("building", Ask(session, KindsGet).GetProperty("state").GetString());
		WaitFor(events, "ok");

		var kinds = Ask(session, KindsGet);
		Assert.Equal("ok", kinds.GetProperty("state").GetString());
		Assert.Contains("globals.mouseAssist", kinds.GetProperty("kinds").EnumerateArray().Select(static kind => kind.GetProperty("type").GetString()));
	}

	[Fact]
	public void CodeThatAppearsLater_IsBuilt()
	{
		var events = new BlockingCollection<string>();
		using var session = Session(events);
		var otherEvents = new BlockingCollection<string>();
		using var other = Session(otherEvents);
		Assert.Equal("none", Ask(session, KindsGet).GetProperty("state").GetString());
		Assert.Equal("none", Ask(other, KindsGet).GetProperty("state").GetString());

		// By another process, such as "sharpsticks custom".
		var elsewhere = new CustomCode(CustomRoot, Version, static () => [], static (_, _) => { });
		var record = new ExtensionFile(Path.Combine(_Home, ExtensionFile.Name));
		Assert.Equal(0, CustomCommand.Run(elsewhere, record, GlobalId, null, isGlobal: true, TextWriter.Null, TextWriter.Null));

		WaitFor(events, "ok");
		WaitFor(otherEvents, "ok");
		Assert.NotEqual(0, Ask(session, KindsGet).GetProperty("kinds").GetArrayLength());
		Assert.Equal(1, _Sdk.Builds);

		record.Update(static all => all with { Global = [] });
		WaitFor(events, "none");
		Assert.Equal(0, Ask(session, KindsGet).GetProperty("kinds").GetArrayLength());
	}

	[Fact]
	public void WithoutCode_ThereIsNothingToBuild()
	{
		using var session = Session();
		Assert.Equal("none", Ask(session, """{ "type": "kinds.get", "id": 3, "profile": "test" }""").GetProperty("state").GetString());
		Assert.Equal("profile.invalid", Ask(session, Apply(Json(CustomRoute()))).GetProperty("code").GetString());
		Assert.Equal(0, _Sdk.Builds);
	}

	[Fact]
	public void Apply_WaitsForTheBuildAndRefusesBrokenCode()
	{
		var file = Path.Combine(CreateGlobal(), "Extensions", "MouseAssist.cs");
		var control = new Control();
		var events = new BlockingCollection<string>();
		using var session = Session(events, control);
		_Sdk.Error = $"{file}(12,9): error CS0103: The name 'x' does not exist [x.csproj]";

		var refused = Ask(session, Apply(Json(CustomRoute())));

		Assert.Equal(CustomBuildReport.FailedCode, refused.GetProperty("code").GetString());
		Assert.Contains("MouseAssist.cs, line 12", refused.GetProperty("message").GetString());
		JsonElement failed;
		do
		{
			failed = NextBuild(events);
		} while (failed.GetProperty("state").GetString() != "failed");

		var error = Assert.Single(failed.GetProperty("errors").EnumerateArray());
		Assert.Equal(("globals.extensions/Extensions/MouseAssist.cs", 12, 9, "CS0103"),
			(error.GetProperty("file").GetString(), error.GetProperty("line").GetInt32(), error.GetProperty("column").GetInt32(), error.GetProperty("code").GetString()));
		// What runs is left alone.
		Assert.Equal(0, control.Restarts);

		_Sdk.Error = null;
		File.AppendAllText(file, "// fixed");
		var applied = Ask(session, Apply(Json(CustomRoute())));
		Assert.Equal("reply", applied.GetProperty("type").GetString());
		Assert.Equal("ok", applied.GetProperty("custom").GetString());
		Assert.Equal(1, control.Restarts);

		// Its settings are checked with the code.
		var invalid = Ask(session, Apply(Json(CustomRoute(values: """ "count": "two" """)), 2));
		Assert.Equal("value.type", Assert.Single(invalid.GetProperty("problems").EnumerateArray()).GetProperty("code").GetString());
	}

	[Fact]
	public async Task AnEditWithCustomCode_IsTheProfileOnceTheCodeHasAcceptedIt()
	{
		CreateGlobal();
		using var gate = new ManualResetEventSlim();
		_Sdk.OnBuild = () => gate.Wait(_Patience);
		var store = new ProfileStore(new(Path.Combine(_Home, "profiles")), static () => null);
		store.Create("Test", Json(AxisRoute()));
		var services = new EditorServices { Custom = _Custom, Builds = _Builds };
		using var saver = new ProfileSaver(store, services);
		using var session = new EditorSession(store, "secret") { Services = services };
		session.Handle(EditorHello.Text);

		Assert.False(Save(Json(CustomRoute())).TryGetProperty("stored", out _));
		Assert.DoesNotContain("custom", store.Read("test"));

		gate.Set();
		// The draft goes last.
		await Until(() => store.ReadDraft("test", BranchList.MainId) is null);
		Assert.Contains("custom", store.Read("test"));

		// The code is there now, but it refuses this.
		Save(Json(CustomRoute(values: """ "count": "two" """)));
		await Task.Delay(200, TestContext.Current.CancellationToken);
		Assert.DoesNotContain("two", store.Read("test"));

		Save(Json(CustomRoute(values: """ "count": 3 """)));
		await Until(() => store.Read("test")!.Contains("\"count\": 3"));

		JsonElement Save(string document)
		{
			var revision = Ask(session, """{ "type": "profile.get", "id": 2, "profile": "test" }""").GetProperty("revision").GetInt32();
			var reply = Ask(session, $$"""{ "type": "draft.save", "id": 3, "profile": "test", "baseRevision": {{revision}}, "document": {{document}} }""");
			Assert.Equal("reply", reply.GetProperty("type").GetString());
			return reply;
		}
	}

	[Fact]
	public async Task AnEditDuringASlowCheck_DoesNotKeepTheOneBeforeFromBeingSaved()
	{
		CreateGlobal();
		await _Builds.BuildAsync(_Profile, CancellationToken.None).WaitAsync(_Patience);
		var store = new ProfileStore(new(Path.Combine(_Home, "profiles")), static () => null);
		store.Create("Test", Json(AxisRoute()));
		using var turns = new SemaphoreSlim(0);
		using var asked = new SemaphoreSlim(0);
		var services = new EditorServices { Custom = _Custom, Builds = new SlowChecks(_Builds, asked, turns) };
		using var saver = new ProfileSaver(store, services);
		using var session = new EditorSession(store, "secret") { Services = services };
		session.Handle(EditorHello.Text);

		Save(3);
		Assert.True(await asked.WaitAsync(_Patience, TestContext.Current.CancellationToken));
		Save(4);
		turns.Release();
		// The next check has begun, so all of the first one is done.
		Assert.True(await asked.WaitAsync(_Patience, TestContext.Current.CancellationToken));
		Assert.Contains("\"count\": 3", store.Read("test"));

		// The newer edit is still there, and is one of the state that is stored now.
		var state = Ask(session, """{ "type": "profile.get", "id": 2, "profile": "test" }""");
		Assert.Contains("\"count\": 4", state.GetProperty("draft").GetProperty("document").GetRawText());
		Assert.Equal(state.GetProperty("revision").GetInt32(), state.GetProperty("draft").GetProperty("baseRevision").GetInt32());

		turns.Release();
		await Until(() => store.ReadDraft("test", BranchList.MainId) is null);
		Assert.Contains("\"count\": 4", store.Read("test"));

		void Save(int count)
		{
			var revision = Ask(session, """{ "type": "profile.get", "id": 2, "profile": "test" }""").GetProperty("revision").GetInt32();
			var document = Json(CustomRoute(values: $""" "count": {count} """));
			Assert.Equal("reply", Ask(session, $$"""{ "type": "draft.save", "id": 3, "profile": "test", "baseRevision": {{revision}}, "document": {{document}} }""").GetProperty("type").GetString());
		}
	}

	/// <summary>Each check waits for its turn.</summary>
	private sealed class SlowChecks(ICustomBuilds builds, SemaphoreSlim asked, SemaphoreSlim turns) : ICustomBuilds
	{
		public event Action<CustomBuildReport>? Changed
		{
			add => builds.Changed += value;
			remove => builds.Changed -= value;
		}

		public event Action<CustomOutput>? Wrote
		{
			add => builds.Wrote += value;
			remove => builds.Wrote -= value;
		}

		public async Task<ImmutableArray<ProfileProblem>> ValidateAsync(LoadedProfile profile, CancellationToken cancellation)
		{
			asked.Release();
			await turns.WaitAsync(cancellation);
			return await builds.ValidateAsync(profile, cancellation);
		}

		public CustomBuildState Get(LoadedProfile profile, bool retry = false) => builds.Get(profile, retry);
		public Task<CustomBuildState> BuildAsync(LoadedProfile profile, CancellationToken cancellation) => builds.BuildAsync(profile, cancellation);
		public Task<CustomBuildState> ReloadAsync(LoadedProfile profile, CancellationToken cancellation, string? branch = null) => builds.ReloadAsync(profile, cancellation, branch);
		public Task<GridAnswer> PreviewAsync(LoadedProfile profile, GridQuestion question, CancellationToken cancellation) => builds.PreviewAsync(profile, question, cancellation);
		public Task<JsonElement> EntriesAsync(LoadedProfile profile, ImmutableSortedDictionary<string, DeviceDescription> devices, CancellationToken cancellation) => builds.EntriesAsync(profile, devices, cancellation);
		public Task<IOpenModifier> OpenAsync(LoadedProfile prepared, ModifierListener listener, CancellationToken cancellation) => builds.OpenAsync(prepared, listener, cancellation);
		public void Follow(object follower, LoadedProfile profile) => builds.Follow(follower, profile);
		public void Unfollow(object follower) => builds.Unfollow(follower);
		public void Agree(ImmutableArray<PackageDto> packages) => builds.Agree(packages);
	}

	[Fact]
	public void ALateAnswer_DoesNotHoldUpOthers()
	{
		CreateGlobal();
		using var gate = new ManualResetEventSlim();
		_Sdk.OnBuild = () => gate.Wait(_Patience);
		var answers = new BlockingCollection<string>();
		using var session = Session(answers: answers);

		Assert.Empty(session.Handle(Apply(Json(CustomRoute()))));
		Assert.Equal("apply.busy", Ask(session, Apply(Json(CustomRoute()))).GetProperty("code").GetString());
		Assert.Equal("reply", Ask(session, """{ "type": "profiles.get", "id": 8 }""").GetProperty("type").GetString());
		Assert.Equal("building", Ask(session, $$"""{ "type": "profile.validate", "id": 9, "document": {{Json(CustomRoute())}} }""").GetProperty("custom").GetString());

		gate.Set();
		Assert.True(answers.TryTake(out var answer, _Patience));
		Assert.Contains("\"id\":7", answer);
		Assert.Contains("\"type\":\"reply\"", answer);
	}

	// ---- Running ----------------------------------------------------------------------------------

	[Fact]
	public async Task TheSupervisor_KeepsWhatRunsUntilTheNewProgramIsBuilt()
	{
		var file = Path.Combine(CreateGlobal(), "Extensions", "Chord.cs");
		var plain = Store("plain", Json(AxisRoute()));
		var custom = Store("custom", Json(CustomRoute()));
		var started = new BlockingCollection<RunnerCommand>();
		var failures = new ConcurrentQueue<string>();
		await using var supervisor = new ProfileSupervisor(command =>
		{
			started.Add(command);
			return new Runner();
		}, null, _Builds);
		supervisor.Failed += (_, text) => failures.Enqueue(text);
		supervisor.ApplyFailed += (_, text) => failures.Enqueue(text);

		await supervisor.SwitchToAsync(plain).WaitAsync(_Patience);
		Assert.Null(started.Take().Host);

		_Sdk.Error = $"{file}(1,2): error CS1002: ; expected [x.csproj]";
		await supervisor.SwitchToAsync(custom).WaitAsync(_Patience);
		Assert.Equal(plain, supervisor.Current);
		Assert.Contains("Chord.cs, line 1", Assert.Single(failures));

		// Stopped while it is built: it doesn't start any more.
		using var gate = new ManualResetEventSlim();
		_Sdk.Error = null;
		_Sdk.OnBuild = () => gate.Wait(_Patience);
		File.AppendAllText(file, "// fixed");
		var switching = supervisor.SwitchToAsync(custom);
		Assert.Equal(plain, supervisor.Current);
		await supervisor.StopAsync().WaitAsync(_Patience);
		gate.Set();
		await switching.WaitAsync(_Patience);
		Assert.Null(supervisor.Current);
		Assert.Empty(started);

		await supervisor.SwitchToAsync(custom).WaitAsync(_Patience);
		Assert.Equal(custom, supervisor.Current);
		Assert.EndsWith(HostProject.ProgramFile, started.Take().Host!.Library);
		Assert.Single(failures);

		// As after an Apply: its process takes the new state. The editor would save edits into the file if it saw the profile stop.
		var seen = new ConcurrentQueue<ProfileEntry?>();
		supervisor.Changed += () => seen.Enqueue(supervisor.Running);
		Assert.True(supervisor.CanTakeOver(custom));
		await supervisor.SwitchToAsync(custom).WaitAsync(_Patience);
		Assert.Empty(started);
		Assert.All(seen, running => Assert.Equal(custom, running));
		await supervisor.StopAsync().WaitAsync(_Patience);
		Assert.Null(supervisor.Running);
	}

	/// <summary>The program is a part of the profile's process that can't change while it runs, but the outputs are the same.</summary>
	[Fact]
	public async Task ApplyThatChangesTheProgram_GivesTheOutputsToTheNewProgram()
	{
		CreateGlobal();
		var custom = Store("custom", Json(CustomRoute()));
		var started = new BlockingCollection<(RunnerCommand Command, Runner Runner)>();
		var failures = new ConcurrentQueue<string>();
		await using var supervisor = new ProfileSupervisor(command =>
		{
			var runner = new Runner();
			started.Add((command, runner));
			return runner;
		}, null, _Builds);
		supervisor.Failed += (_, text) => failures.Enqueue(text);
		supervisor.ApplyFailed += (_, text) => failures.Enqueue(text);
		await supervisor.SwitchToAsync(custom).WaitAsync(_Patience);
		var first = started.Take();
		Assert.NotNull(first.Command.Host);
		Assert.Null(first.Command.Handover);

		// The profile needs no code anymore, so it runs in the app's own program from now on.
		SafeWrite.Replace(custom.Path, Json(AxisRoute()).Replace("\"id\": \"test\"", "\"id\": \"custom\""));
		Assert.False(supervisor.CanTakeOver(custom));
		await supervisor.SwitchToAsync(custom).WaitAsync(_Patience);

		var second = started.Take();
		Assert.Null(second.Command.Host);
		Assert.Equal(["main"], RunnerMessage.ToHandover(second.Command.Handover)!.Layers);
		Assert.Equal([RunnerMessage.ReleaseCommand, RunnerMessage.StopCommand], first.Runner.Commands);
		Assert.Empty(second.Runner.Commands);
		Assert.Equal(custom, supervisor.Current);
		Assert.Empty(failures);
		await supervisor.StopAsync().WaitAsync(_Patience);
	}
}
