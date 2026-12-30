using SharpSticks.OutputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What the page says beside live values that aren't those that the game gets.</summary>
public sealed class LiveNotePageTests
{
	/// <summary>Has every axis at half of its travel. A branch that doesn't run is only watched.</summary>
	private sealed class HalfWay(IProfileStore store, bool isWatch = false) : IProfileTelemetry
	{
		public void Subscribe(object receiver, string profileId, ImmutableArray<string> watched, int maxHz, Action<string> send, TelemetrySink sendLive, bool controls = false, ImmutableArray<string> extensions = default)
		{
			var (id, branch) = WatchKey.Split(profileId);
			sendLive.SendRoutes(new()
			{
				Number = 1, Profile = id, Branch = branch, Revision = branch is null ? store.Revision(id) : 0, IsWatch = isWatch || branch is not null, Modes = ["main"],
				Routes = [..watched.Select(static route => new LiveRoute(route, false, []))],
			}, [..watched.Select(static _ => (new RouteSample { Active = true, Available = true, Raw = 1500, RawMin = 0, RawMax = 2000, Normalized = 0.5, Scaled = 0.5, Modified = 0.3 }, Array.Empty<LiveHeldControl>()))]);
		}

		public void Unsubscribe(object receiver)
		{
		}
	}

	private const string Note = "#unapplied";

	private static async Task<EditorPage> OpenAsync(bool isRunning)
	{
		var host = new EditorHost(Flight) { IsRunning = isRunning };
		host.Store.Write("flight", ProfileJson.Write(Flight));
		host.Store.CreateBranch("flight", BranchList.MainId, "Try", ProfileJson.Write(Flight));
		host.Services = host.Services with { Telemetry = new HalfWay(host.Store) };
		return await EditorPage.OpenAsync(host);
	}

	private static async Task ShowRollAsync(EditorPage page)
	{
		await page.ClickAsync("main [data-route=roll]");
		await page.UntilAsync(() => page.Has("#live-note"));
	}

	private static async Task ShowTryAsync(EditorPage page)
	{
		await page.ClickAsync("#branch");
		await page.ClickAsync(page.All("#branch-dialog .row").First(static row => row.Text.StartsWith("Try", StringComparison.Ordinal)));
		await page.UntilAsync(() => page.Text("#branch") == "Try");
	}

	[Fact]
	public async Task AnEditWhileTheProfileRuns_WaitsForApply()
	{
		await using var page = await OpenAsync(isRunning: true);
		await ShowRollAsync(page);
		Assert.False(page.Has(Note));

		await page.EnterAsync("#p-exponent", "3");

		await page.UntilAsync(() => page.Has(Note));
		Assert.Equal("Preview. The game gets the applied values until Apply.", page.Text(Note));
	}

	[Fact]
	public async Task WhileNothingRuns_NothingSaysWhatTheGameGets()
	{
		await using var page = await OpenAsync(isRunning: false);
		await ShowRollAsync(page);

		// It isn't stored with a problem, and what is stored is then another state than the one on screen.
		await page.EnterAsync("#p-exponent", "3");
		Assert.False(page.Has(Note));
		await ShowTryAsync(page);
		await ShowRollAsync(page);
		await page.EnterAsync("#p-exponent", "4");

		Assert.False(page.Has(Note));
		Assert.Contains("isn’t running", page.One("#live-note")["title"], StringComparison.Ordinal);
	}

	/// <summary>Its own process reads nothing then, so the inputs are watched. That it isn't running would be wrong, and edits wait for Apply.</summary>
	[Fact]
	public async Task WhileTheProfileIsPaused_ItIsSaid_AndAnEditWaitsForApply()
	{
		var runs = new MadeUpRuns();
		var host = runs.Host(Flight);
		runs.Set("flight", new() { State = ProfileRunState.Paused, Program = "Game.exe", Mode = "gimbals" });
		host.Services = host.Services with { Telemetry = new HalfWay(host.Store, isWatch: true) };
		await using var page = await EditorPage.OpenAsync(host);
		await ShowRollAsync(page);
		Assert.Equal("The input comes from the device. The profile is paused, so nothing goes to the game.", page.One("#live-note")["title"]);
		// The process that watches the inputs is in Main, and doesn't know in which mode the profile was paused.
		Assert.DoesNotContain("live", page.Text("#mode-tree"), StringComparison.Ordinal);
		Assert.Equal(["", "paused", "hold", "cycle"], page.All("#mode-tree .mode-row").Select(static row => row.One(".m").Text));
		Assert.False(page.Has(Note));

		await page.EnterAsync("#p-exponent", "3");
		await page.UntilAsync(() => page.Has(Note));
		Assert.Equal("Preview. The game gets the applied values until Apply.", page.Text(Note));

		await page.ClickAsync("main [data-route=fire]");
		await page.UntilAsync(() => page.Has("#live-button"));
		Assert.Equal("Input is pressed, the profile is paused", page.Text("#live-button"));
	}

	[Fact]
	public async Task WhileAnotherBranchRuns_ItsNameIsSaid()
	{
		await using var page = await OpenAsync(isRunning: true);
		await ShowTryAsync(page);
		await ShowRollAsync(page);

		Assert.Equal("“Default” is running", page.Text("#run-state"));
		Assert.Equal("The game gets “Default” until “Run this branch”.", page.Text(Note));
		Assert.Contains("This branch isn’t the one that runs", page.One("#live-note")["title"], StringComparison.Ordinal);
	}
}
