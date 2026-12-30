using System.Collections.Concurrent;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What the page shows of the devices while the profile doesn't run, and what it says when there is nothing to show.</summary>
public sealed class LiveInputsPageTests
{
	/// <summary>The app's end of the live values, with processes that are only made up.</summary>
	private sealed class Processes
	{
		public Processes(EditorHost host)
		{
			Hub = new(host.Store.Revision);
			host.Services = host.Services with { Telemetry = Hub };
		}

		public TelemetryHub Hub { get; }

		/// <summary>Starts to read the inputs, and has one button of the right stick pressed.</summary>
		/// <param name="key">What it watches.</param>
		/// <param name="button">Which button.</param>
		/// <param name="isAvailable">Whether the right stick can be read.</param>
		public IDisposable Watch(string key, int button = 1, bool isAvailable = true)
		{
			TelemetryHub.RunningProfile? running = null;
			var early = new ConcurrentQueue<string>();
			running = Hub.Start(key, line =>
			{
				if (running is null)
				{
					early.Enqueue(line);
				}
				else
				{
					Answer(line);
				}
			});
			while (early.TryDequeue(out var line))
			{
				Answer(line);
			}

			return running;

			void Answer(string line)
			{
				if (TelemetryWatch.FromLine(line) is not { } asked)
				{
					return;
				}

				var layout = new LiveLayout
				{
					Number = asked.Number, Profile = asked.Profile, Branch = asked.Branch, Revision = asked.Revision, IsWatch = true, Modes = ["main"],
					Devices = asked.Controls ? [new("right", [], [button], [])] : [],
				};
				TelemetrySink send = running!.Publish;
				send.SendRoutes(layout);
				if (asked.Controls)
				{
					send.SendControls(layout, true, static _ => new(true, 1), isAvailable);
				}
			}
		}
	}

	private static async Task ShowRightStickAsync(EditorPage page)
	{
		await page.ClickAsync("#tab-devices");
		await page.ClickAsync("#devices-list [data-device='device/right']");
	}

	private const string Line = "#no-live";
	private const string Header = "#no-live-inputs";

	/// <summary>Opens the inputs of the right stick, which nothing has read yet.</summary>
	private static async Task<(EditorPage Page, Processes Processes)> OpenAsync(EditorHost? host = null)
	{
		host ??= new EditorHost(Flight).With(Connected);
		var processes = new Processes(host);
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Right stick']");
		await page.UntilAsync(() => processes.Hub.Wanted.Length == 1);
		return (page, processes);
	}

	private static async Task ReportAsync(EditorPage page, Processes processes, WatchObstacle obstacle)
	{
		processes.Hub.Report("flight", obstacle);
		await page.PassAsync(2000);
		await page.UntilAsync(() => page.Has(Line));
	}

	[Theory]
	[InlineData(WatchObstacleKind.Missing, null, "No live inputs: the file of this profile is gone or can’t be read.", null)]
	[InlineData(WatchObstacleKind.Problems, null, "No live inputs until the problems of this profile are fixed.", null)]
	[InlineData(WatchObstacleKind.Code, null, "No live inputs yet: your code is being built.", null)]
	[InlineData(WatchObstacleKind.Failed, "Access is denied", "The devices can’t be read: Access is denied.", "Try again")]
	[InlineData(WatchObstacleKind.Failed, null, "The devices can’t be read, and no reason was given.", "Try again")]
	[InlineData(WatchObstacleKind.Stopped, "Out of memory.\r\n   at Main()", "Reading the devices stopped: Out of memory.", "Try again")]
	[InlineData(WatchObstacleKind.Stopped, " ", "Reading the devices stopped, and no reason was given.", "Try again")]
	[InlineData(WatchObstacleKind.Limit, null, "No live inputs here while more than 8 other profiles are open. Click in this window to get them back.", null)]
	public async Task Reason_IsSaidInTheInputs_InTheHeader_AndAtTheDevice(WatchObstacleKind kind, string? text, string sentence, string? button)
	{
		var (page, processes) = await OpenAsync();
		await using var _ = page;

		await ReportAsync(page, processes, new(kind, text));

		Assert.Equal(sentence, page.Text($"{Line} span"));
		Assert.Equal(button, page.One(Line).Find(".b")?.Text);
		Assert.Equal("Not running · no live inputs", page.Text("#run-state"));
		Assert.Equal(sentence, page.One(Header)["title"]);

		await ShowRightStickAsync(page);
		Assert.Equal(sentence, page.Text($"aside {Line} span"));
		Assert.Equal(button, page.One($"aside {Line}").Find(".b")?.Text);
		Assert.False(page.Has("#device-pressed"));
		await page.ClickAsync(Header);
		Assert.True(page.Has(Line));
	}

	/// <summary>A paused profile counts as running. The app says a reason once, so an Apply must not take it away.</summary>
	[Fact]
	public async Task Reason_StaysWithANewRevision_WhileTheProfileIsOpen()
	{
		var host = new EditorHost(Flight) { IsRunning = true }.With(Connected);
		var (page, processes) = await OpenAsync(host);
		await using var _ = page;
		await ReportAsync(page, processes, new(WatchObstacleKind.Limit));
		await page.ClickAsync("#tab-devices");
		await page.ClickAsync("[data-device='device/right']");
		await page.EnterAsync("#device-name", "One");
		await page.UntilAsync(() => page.Text("#apply") == "Apply 1");
		Assert.True(page.Has(Line));
		await page.ClickAsync("#apply");
		await page.UntilAsync(() => page.Text("#apply") == "Applied");
		Assert.True(page.Has(Line));
	}

	/// <summary>Most of what is in the way at first is over before anybody could read it.</summary>
	[Fact]
	public async Task Reason_ComesAfterAMoment_AndGoesWithTheFirstValues()
	{
		var (page, processes) = await OpenAsync();
		await using var _ = page;
		processes.Hub.Report("flight", new(WatchObstacleKind.Failed));
		await page.PassAsync(1900);
		Assert.False(page.Has(Line));
		Assert.Equal("Not running", page.Text("#run-state"));
		await page.PassAsync(100);
		await page.UntilAsync(() => page.Has(Line));

		using var watch = processes.Watch("flight");

		await page.UntilAsync(() => page.Text("#run-state") == "Not running · inputs live");
		Assert.False(page.Has(Line));
	}

	[Fact]
	public async Task TryAgain_WaitsForTheOutcome()
	{
		var (page, processes) = await OpenAsync();
		await using var _ = page;
		var tries = 0;
		processes.Hub.RetryWanted += _ => tries++;
		await ReportAsync(page, processes, new(WatchObstacleKind.Failed, "Access is denied."));

		await page.ClickAsync("#no-live-retry");
		Assert.Equal(("Trying…", true, 1), (page.Text("#no-live-retry"), page.One("#no-live-retry").IsDisabled, tries));
		processes.Hub.Report("flight", new(WatchObstacleKind.Failed, "Access is denied."));
		await page.UntilAsync(() => page.Text("#no-live-retry") == "Try again");

		await page.ClickAsync("#no-live-retry");
		processes.Hub.Report("flight", new(WatchObstacleKind.Failed, "It is busy."));
		await page.UntilAsync(() => page.Text($"{Line} span") == "The devices can’t be read: It is busy.");

		await page.ClickAsync("#no-live-retry");
		using var watch = processes.Watch("flight");
		await page.UntilAsync(() => !page.Has(Line));
		Assert.Equal(3, tries);
	}

	/// <summary>The app says the reason that it knows to each new subscription, also while it tries again.</summary>
	[Fact]
	public async Task TryAgain_GoesOn_WhenThePageSubscribesAnew()
	{
		var (page, processes) = await OpenAsync();
		await using var _ = page;
		await ReportAsync(page, processes, new(WatchObstacleKind.Failed, "It is busy."));
		await page.ClickAsync("#no-live-retry");
		var subscriptions = 0;
		processes.Hub.SubscriptionsChanged += () => subscriptions++;

		await page.ClickAsync("#tab-devices");
		await page.UntilAsync(() => subscriptions > 0);
		await page.ClickAsync("#tab-inputs");

		Assert.Equal("Trying…", page.Text("#no-live-retry"));
		processes.Hub.Report("flight", new(WatchObstacleKind.Failed, "It is busy."));
		await page.UntilAsync(() => page.Text("#no-live-retry") == "Try again");
	}

	[Fact]
	public async Task ClickAnywhere_BringsTheInputsBack_WhenTooManyProfilesAreOpen()
	{
		var (page, processes) = await OpenAsync();
		await using var _ = page;
		await ReportAsync(page, processes, new(WatchObstacleKind.Limit));
		processes.Hub.Subscribe(new(), "other", ["roll"], 60, static _ => { });
		Assert.Equal(["other", "flight"], processes.Hub.Wanted);

		await page.ClickAsync("#controls");

		await page.UntilAsync(() => processes.Hub.Wanted[0] == "flight");
	}

	[Fact]
	public async Task ProblemsInTheWay_AreOneClickAway()
	{
		var host = new EditorHost(Change("Flight", more: AxisRoute("wrong", "nobody", "x", "x"))).With(Connected);
		var (page, processes) = await OpenAsync(host);
		await using var _ = page;
		await ReportAsync(page, processes, new(WatchObstacleKind.Problems));

		await page.ClickAsync("#no-live-problems");

		Assert.True(page.Has("#problems-note"));
	}

	[Theory]
	[InlineData("building", "", "", "No live inputs yet: your code is being built.", null)]
	[InlineData("failed", """{ "code": "CS1002", "message": "; expected", "file": "Mine.cs", "line": 3 }""", "", "No live inputs: your code doesn’t build.", "Show error")]
	[InlineData("failed", "", """{ "id": "Curves", "version": "1.0.0" }""", "No live inputs: a package needs your permission first.", "Show package")]
	public async Task CodeInTheWay_IsSaidAsItIs(string state, string errors, string packages, string sentence, string? button)
	{
		var host = new EditorHost(string.Empty, Flight).With(Connected);
		host.SetBuild(state, errors, packages);
		var (page, processes) = await OpenAsync(host);
		await using var _ = page;
		await ReportAsync(page, processes, new(WatchObstacleKind.Code));

		await page.UntilAsync(() => page.Text($"{Line} span") == sentence);

		Assert.Equal(button, page.One(Line).Find(".b")?.Text);
		if (button is not null)
		{
			await page.ClickAsync($"{Line} .b");
			Assert.Contains(packages.Length > 0 ? "Allow these packages" : "; expected", page.Text("aside"), StringComparison.Ordinal);
		}
	}

	[Fact]
	public async Task EditorWithoutTheTrayApp_SaysThatItHasNone()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight).With(Connected));
		await page.ClickAsync("#tab-inputs");

		await page.UntilAsync(() => page.Has(Line));

		Assert.Equal("No live inputs: the SharpSticks tray app reads the devices, and this editor runs without it.", page.Text(Line));
		Assert.True(page.Has(Header));
	}

	/// <summary>That is about one device, so the header doesn't say it.</summary>
	[Fact]
	public async Task DeviceThatCantBeRead_IsSaidOnlyForThatDevice()
	{
		const string sentence = "Right stick is connected, but it can’t be read. Another program may be holding it.";
		var (page, processes) = await OpenAsync();
		await using var _ = page;
		using var watch = processes.Watch("flight", isAvailable: false);
		await page.UntilAsync(() => page.Text("#run-state") == "Not running · inputs live");
		await page.UntilAsync(() => page.Has(Line));

		Assert.Equal(sentence, page.Text($"{Line} span"));
		Assert.Equal("Not running · inputs live", page.Text("#run-state"));
		Assert.Equal("bad", page.One("[data-device='Right stick']")["data-state"]);
		await page.ClickAsync("[data-device='Left stick']");
		Assert.False(page.Has(Line));
		Assert.Null(page.One("[data-device='Left stick']")["data-state"]);

		await page.ClickAsync("[data-device='Right stick']");
		await page.ClickAsync("#no-live-device");
		await page.UntilAsync(() => page.Has("#device-details"));
		Assert.Equal(sentence, page.Text($"aside {Line} span"));
		Assert.False(page.Has("#no-live-device"));
		Assert.False(page.Has("#device-pressed"));
		Assert.Equal(["Can’t be read", "Can’t be read"], Statuses(page));
	}

	/// <summary>Of the right stick, in its row and in the head of what it is on this PC.</summary>
	private static string[] Statuses(EditorPage page) => [page.One("[data-device='device/right']").All(".nm").First().Text, page.Text("aside .dv-when")];

	[Fact]
	public async Task DeviceThatCanBeReadAgain_IsConnected()
	{
		var (page, processes) = await OpenAsync();
		await using var _ = page;
		var unreadable = processes.Watch("flight", isAvailable: false);
		await ShowRightStickAsync(page);
		await page.UntilAsync(() => Statuses(page) is ["Can’t be read", "Can’t be read"]);

		unreadable.Dispose();
		using var watch = processes.Watch("flight");

		await page.UntilAsync(() => page.Has("#device-pressed") && page.Text("#device-pressed") == "Pressed: Button 1 (Trigger)");
		Assert.Equal(["Connected", "Connected"], Statuses(page));
		Assert.False(page.Has(Line));
	}

	/// <summary>What the header says then is more important, so the reason is only in its tooltip.</summary>
	[Fact]
	public async Task ProfileThatWaitsForItsProgram_HasTheReasonInTheTooltip()
	{
		var host = new EditorHost(Change("Flight", """ "activation": { "programs": ["Game.exe"] } """)).With(Connected);
		using var automation = new ProfileAutomation(new ProfileCatalog(host.Folder).Read, new ProfileAutomationTests.Runs(), new ProfileAutomationTests.Programs(), new AppSettingsInMemory());
		automation.Start();
		await automation.LookAsync();
		host.Services = host.Services with { Status = automation, Programs = automation };
		var (page, processes) = await OpenAsync(host);
		await using var _ = page;
		const string waits = "Waiting for Game.exe";
		Assert.Equal((waits, waits), (page.Text("#run-state"), page.One("#run-text")["title"]));

		await ReportAsync(page, processes, new(WatchObstacleKind.Problems));

		Assert.Equal((waits, $"{waits}. No live inputs until the problems of this profile are fixed."), (page.Text("#run-state"), page.One("#run-text")["title"]));
	}

	[Fact]
	public async Task DeviceThatIsNotConnected_HasOnlyThatLine()
	{
		var host = new EditorHost(Flight).With(Connected with { Devices = [..Connected.Devices!.Value.Where(static device => device.ProductName != "Right")] });
		var (page, processes) = await OpenAsync(host);
		await using var _ = page;
		processes.Hub.Report("flight", new(WatchObstacleKind.Failed));
		await page.UntilAsync(() => page.Has(Header));

		Assert.True(page.Has("#controls-waits"));
		Assert.False(page.Has(Line));
		await ShowRightStickAsync(page);
		Assert.False(page.Has(Line));
		Assert.False(page.Has("#device-pressed"));
	}

	/// <summary>Each branch has its own watcher, and the header says which one runs.</summary>
	[Fact]
	public async Task BranchThatDoesNotRun_ShowsItsInputs()
	{
		var host = new EditorHost(Flight).With(Connected);
		host.Store.Write("flight", ProfileJson.Write(Flight));
		var branch = host.Store.CreateBranch("flight", BranchList.MainId, "Try", ProfileJson.Write(Flight));
		var processes = new Processes(host);
		using var onDefault = processes.Watch("flight", button: 1);
		using var onTry = processes.Watch(WatchKey.Of("flight", branch), button: 6);
		await using var page = await EditorPage.OpenAsync(host);
		await ShowRightStickAsync(page);
		await page.UntilAsync(() => page.Has("#device-pressed") && page.Text("#device-pressed") == "Pressed: Button 1 (Trigger)");

		await page.ClickAsync("#branch");
		await page.ClickAsync(page.All("#branch-dialog .row").First(static row => row.Text.StartsWith("Try", StringComparison.Ordinal)));
		await page.UntilAsync(() => page.Text("#branch") == "Try");
		await ShowRightStickAsync(page);

		await page.UntilAsync(() => page.Has("#device-pressed") && page.Text("#device-pressed") == "Pressed: Button 6 (Thumb)");
		Assert.Equal("Not running, Start runs “Default”", page.Text("#run-state"));
		Assert.Equal("Not running, Start runs “Default”", page.One("#run-state")["title"]);
		Assert.StartsWith("Start runs “Default”, not this branch.", page.One("#branch")["title"], StringComparison.Ordinal);
		Assert.Equal([WatchKey.Of("flight", branch)], processes.Hub.Wanted);
	}
}