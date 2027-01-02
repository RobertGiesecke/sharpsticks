using SharpSticks.App;
using SharpSticks.LinuxNative;
using SharpSticks.LinuxOutput;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The block "This PC" on a made-up PC: what is missing, and what its buttons do. Nothing is run.</summary>
public sealed class ThisPcPageTests
{
	private const string Command = "\"/home/me/my apps/sharpsticks\" setup uinput --yes";

	private readonly FakeSetupSystem _System = new() { Programs = { "pkexec" } };
	private bool _HasSdk = true;
	private int _Looks;

	private EditorHost Host(EditorHost? host = null)
	{
		host ??= new(Flight);
		host.Services = host.Services with
		{
			Pc = new PcSetup(_System.Setup, _ =>
			{
				_Looks++;
				return Task.FromResult(_HasSdk);
			}, host.Store.Settings),
		};
		return host;
	}

	private async Task<EditorPage> OpenAsync(bool canMakeSticks, bool hasSdk)
	{
		(_System.IsWritable, _HasSdk) = (canMakeSticks, hasSdk);
		var page = await EditorPage.OpenAsync(Host());
		await page.UntilAsync(() => page.Has("#this-pc") == !(canMakeSticks && hasSdk) && _Looks > 0);
		return page;
	}

	/// <summary>Everything that can be pressed says what it does.</summary>
	private static void AssertTooltips(EditorPage page) => Assert.All(page.All("#this-pc button, #this-pc a"), static control => Assert.False(string.IsNullOrEmpty(control["title"]), control.Text));

	[Fact]
	public async Task BothMissing_AreTwoLines_AboveTheLists()
	{
		await using var page = await OpenAsync(canMakeSticks: false, hasSdk: false);

		Assert.Equal("What is missing on this PC", page.One("#this-pc")["aria-label"]);
		Assert.Equal("SharpSticks can’t make virtual sticks yet. Your profiles can’t run until that is allowed. This adds one rule to this PC.", page.Text("#pc-sticks p"));
		Assert.Equal("A window of your system asks for your password.", page.Text("#pc-asks"));
		Assert.Equal("The .NET 11 SDK isn’t installed. Your profiles run without it. You need it for extensions and for your own code.", page.Text("#pc-sdk p"));
		Assert.Equal(["Set up", "Show the command", "Look again", "Not now"], page.All("#this-pc button").Select(static button => button.Text));
		Assert.Equal(("How to install it", FirstStart.SdkPage), (page.Text("#pc-sdk-how"), page.One("#pc-sdk-how")["href"]));
		AssertTooltips(page);
		// On every tab, and nothing runs without a click.
		await page.ClickAsync("#tab-devices");
		Assert.True(page.Has("#pc-sticks") && page.Has("#pc-sdk"));
		Assert.Empty(_System.Ran);
	}

	[Theory]
	[InlineData(false, true, "#pc-sticks", "#pc-sdk")]
	[InlineData(true, false, "#pc-sdk", "#pc-sticks")]
	public async Task OneMissing_IsTheOnlyLine(bool canMakeSticks, bool hasSdk, string shown, string hidden)
	{
		await using var page = await OpenAsync(canMakeSticks, hasSdk);
		Assert.True(page.Has(shown));
		Assert.False(page.Has(hidden));
	}

	[Fact]
	public async Task NothingMissing_IsNoBlock()
	{
		await using var page = await OpenAsync(canMakeSticks: true, hasSdk: true);
		await page.PassAsync(2000);
		Assert.False(page.Has("#this-pc"));
	}

	/// <summary>On Windows, the app offers nothing to set up.</summary>
	[Fact]
	public async Task WhereThereIsNothingToSetUp_ThereIsNoBlock_AndNoProblem()
	{
		Assert.Equal(OperatingSystem.IsLinux(), PcSetup.OnThisPc(new EditorHost(Flight).Store.Settings) is not null);
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.PassAsync(2000);
		Assert.False(page.Has("#this-pc") || page.Has(".toasts .bad"));
	}

	[Fact]
	public async Task SetUp_SaysThatItWorks_UntilSomethingElseIsShown()
	{
		await using var page = await OpenAsync(canMakeSticks: false, hasSdk: true);
		await page.ClickAsync("#pc-set-up");
		await page.UntilAsync(() => page.Has("#pc-done"));

		Assert.Equal("SharpSticks can make virtual sticks now.", page.Text("#pc-done"));
		Assert.False(page.Has("#pc-sticks"));
		Assert.StartsWith("pkexec --disable-internal-agent /bin/sh -c echo 'KERNEL", Assert.Single(_System.Ran));
		await page.ClickAsync("#tab-devices");
		Assert.False(page.Has("#this-pc"));
	}

	[Fact]
	public async Task Refused_ItSaysSo_AndCanBeTriedAgain()
	{
		await using var page = await OpenAsync(canMakeSticks: false, hasSdk: true);
		_System.Failures["pkexec"] = 126;
		await page.ClickAsync("#pc-set-up");
		await page.UntilAsync(() => page.Has("#pc-refused"));
		// Closing the window is no fault.
		Assert.Equal(("Nothing was changed.", false), (page.Text("#pc-refused"), page.One("#pc-refused").HasClass("bad")));
		Assert.False(page.Has("#pc-command") || page.Has("#pc-problem"));

		_System.Failures.Clear();
		await page.UntilAsync(() => page.Text("#pc-set-up") == "Set up");
		await page.ClickAsync("#pc-set-up");
		await page.UntilAsync(() => page.Has("#pc-done") && !page.Has("#pc-refused"));
	}

	[Fact]
	public async Task Failed_ItShowsTheCommand_WhichCanBeCopied()
	{
		await using var page = await OpenAsync(canMakeSticks: false, hasSdk: true);
		_System.Failures["pkexec"] = 127;
		await page.ClickAsync("#pc-set-up");
		await page.UntilAsync(() => page.Has("#pc-problem"));
		Assert.Equal("That didn’t work. Run the command in a terminal instead.", page.Text("#pc-problem"));
		Assert.Equal(Command, page.Text("#pc-command"));

		await page.ClickAsync("#pc-copy");
		Assert.Equal((Command, "Copied"), (page.Clipboard, page.Text("#pc-copy")));
		AssertTooltips(page);
	}

	[Fact]
	public async Task IfItOnlyWorksAfterARestart_ItSaysSo()
	{
		await using var page = await OpenAsync(canMakeSticks: false, hasSdk: true);
		_System.WorksAtOnce = false;
		await page.ClickAsync("#pc-set-up");
		await page.UntilAsync(() => page.Has("#pc-problem"));
		Assert.Equal("The rule is there, but SharpSticks still can’t make virtual sticks. Restart the PC.", page.Text("#pc-problem"));
	}

	[Fact]
	public async Task TheCommand_IsShownOnRequest_AndAlwaysWhereTheSystemHasNoWindowForIt()
	{
		await using (var page = await OpenAsync(canMakeSticks: false, hasSdk: true))
		{
			Assert.False(page.Has("#pc-command"));
			await page.ClickAsync("#pc-show-command");
			Assert.Equal(Command, page.Text("#pc-command"));
			await page.ClickAsync("#pc-show-command");
			Assert.False(page.Has("#pc-command"));
		}

		_System.Programs.Remove("pkexec");
		await using var without = await OpenAsync(canMakeSticks: false, hasSdk: true);
		Assert.Equal(Command, without.Text("#pc-command"));
		Assert.False(without.Has("#pc-set-up") || without.Has("#pc-show-command"));
		Assert.Empty(_System.Ran);
	}

	[Fact]
	public async Task SetUpInATerminalMeanwhile_ItIsGoneWhenThePageIsInFrontAgain()
	{
		await using var page = await OpenAsync(canMakeSticks: false, hasSdk: true);
		await page.ShowWindowAsync(isInFront: false);
		_System.IsWritable = true;
		await page.ShowWindowAsync(isInFront: true);
		await page.UntilAsync(() => !page.Has("#this-pc"));
	}

	[Fact]
	public async Task TheSdk_IsLookedForAgain_OnlyWhenAsked()
	{
		await using var page = await OpenAsync(canMakeSticks: true, hasSdk: false);
		_HasSdk = true;
		await page.ReloadAsync();
		await page.UntilAsync(() => page.Has("#pc-sdk"));
		Assert.Equal(1, _Looks);

		await page.ClickAsync("#pc-sdk-look");
		await page.UntilAsync(() => !page.Has("#this-pc"));
		Assert.Equal(2, _Looks);
	}

	[Fact]
	public async Task NotNow_IsKept()
	{
		await using var page = await OpenAsync(canMakeSticks: false, hasSdk: false);
		await page.ClickAsync("#pc-sdk-later");
		await page.UntilAsync(() => !page.Has("#pc-sdk"));
		// Without virtual sticks nothing runs, so that stays.
		Assert.True(page.Has("#pc-sticks"));
		Assert.False(page.Host.Store.Settings.Current.SaysSdkIsMissing);

		await page.ReloadAsync();
		await page.UntilAsync(() => page.Has("#pc-sticks"));
		Assert.False(page.Has("#pc-sdk"));
	}

	[Fact]
	public async Task TheSearch_FindsWhatTheButtonsDo()
	{
		await using var page = await OpenAsync(canMakeSticks: false, hasSdk: true);
		await page.ClickAsync("#search-open");
		await page.FillAsync("#search-text", "set up virtual sticks");
		Assert.Contains(page.All("#search-list .row"), static row => row.Text.Contains("Set up virtual sticks on this PC", StringComparison.Ordinal));
	}

	[Fact]
	public async Task WithoutAnOpenProfile_ItIsThereToo()
	{
		var host = new EditorHost(Flight);
		await File.WriteAllTextAsync(Path.Combine(host.Folder, "Zoom.json"), """{ "formatVersion": 99, "id": "p-zoom", "name": "Zoom" }""", TestContext.Current.CancellationToken);
		await using var page = await EditorPage.OpenAsync(Host(host));
		await page.ClickAsync("#profile");
		await page.ClickAsync(page.All("[id^=picker-row-]").First(static row => row.One(".nm").Text == "Zoom"));
		await page.UntilAsync(() => page.Has("#unread") && !page.Has("#frame"));
		Assert.True(page.Has("#pc-sticks"));
	}

	[Fact]
	public async Task AMadeUpPc_ShowsEachCase()
	{
		var host = new EditorHost(Flight);
		var file = Path.Combine(host.Folder, "..", "pc.txt");
		await File.WriteAllTextAsync(file, "sticks sdk\nrefused", TestContext.Current.CancellationToken);
		host.Services = host.Services with { Pc = new SimulatedPcSetup(file) };
		await using var page = await EditorPage.OpenAsync(host);
		await page.UntilAsync(() => page.Has("#pc-sticks") && page.Has("#pc-sdk"));
		await page.ClickAsync("#pc-set-up");
		await page.UntilAsync(() => page.Has("#pc-refused"));
	}

	private static readonly ProfileRunStatus _CantRun = ProfileSupervisor.InParts(new() { State = ProfileRunState.Blocked }, UinputAccess.Explain(13, FakeSetupSystem.Program));

	/// <summary>Without a start, and it is no problem of the profile: that can be edited and is saved.</summary>
	[Fact]
	public async Task TheProblems_BeginWithIt_ForAProfileWithAVirtualStick()
	{
		await using var page = await OpenAsync(canMakeSticks: false, hasSdk: true);
		Assert.Equal("1 to fix", page.Text("#to-fix"));
		await page.ClickAsync("#to-fix");
		Assert.Equal("SharpSticks can’t make virtual sticks yet. This profile can’t run until that is allowed.", page.Text("#problem-pc p"));
		Assert.Equal((Command, "Set up"), (page.Text("#problem-command"), page.Text("#problem-set-up")));
		await page.ClickAsync("#problem-copy");
		Assert.Equal(Command, page.Clipboard);
		Assert.Null(page.One("#run")["disabled"]);
		Assert.DoesNotContain("virtual sticks", File.ReadAllText(page.Host.Store.Find(Flight.Id)!.Path), StringComparison.Ordinal);

		await page.ClickAsync("#problem-set-up");
		await page.UntilAsync(() => page.Has("#pc-done"));
		Assert.False(page.Has("#problem-pc") || page.Has("#to-fix"));
	}

	[Fact]
	public async Task AProfileWithoutAVirtualStick_HasNoSuchProblem()
	{
		await using var page = await EditorPage.OpenAsync(Host(new(Flight with { Outputs = null, Layers = [] })));
		await page.UntilAsync(() => page.Has("#pc-sticks"));
		// It lacks other things.
		await page.ClickAsync("#to-fix");
		Assert.False(page.Has("#problem-pc"));
	}

	/// <summary>Where the system has no window for the password, the command is all there is.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task ThePanelOfTheMessage_HasAllThatHelps(bool hasWindow)
	{
		if (!hasWindow)
		{
			_System.Programs.Remove("pkexec");
		}

		var runs = new MadeUpRuns();
		var host = Host(runs.Host(Flight));
		runs.Set(Flight.Id, _CantRun, hasProcess: false);
		await using var page = await EditorPage.OpenAsync(host);
		await page.UntilAsync(() => page.Has("#pc-sticks"));
		Assert.Equal(hasWindow, page.Has("#run-set-up"));
		await page.ClickAsync("#run-text");
		Assert.Equal(("Can’t run: SharpSticks can’t make virtual sticks yet.", "Your profiles can’t run until that is allowed.", Command), (page.Text("#run-message"), page.Text("#run-more"), page.Text("#run-command")));
		await page.ClickAsync("#run-copy");
		Assert.Equal(Command, page.Clipboard);
		Assert.Equal(hasWindow, page.Has("#run-panel-set-up"));

		if (hasWindow)
		{
			await page.ClickAsync("#run-panel-set-up");
		}
		else
		{
			_System.IsWritable = true;
			await page.PassAsync(2500);
		}

		await page.UntilAsync(() => !page.Has("#run-panel"));
		Assert.StartsWith("Not running", page.Text("#run-state"));
		Assert.Equal("run", page.FocusedId);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task TheHeader_SaysItShort_WithTheWayOut_UntilItIsSetUp(bool inATerminal)
	{
		var runs = new MadeUpRuns();
		var host = Host(runs.Host(Flight));
		runs.Set(Flight.Id, _CantRun, hasProcess: false);
		await using var page = await EditorPage.OpenAsync(host);
		await page.UntilAsync(() => page.Has("#run-set-up"));
		Assert.Equal(("Can’t run: SharpSticks can’t make virtual sticks yet.", "Start"), (page.Text("#run-state"), page.Text("#run")));

		if (inATerminal)
		{
			// The page is in view all the time.
			_System.IsWritable = true;
			await page.PassAsync(2500);
			await page.UntilAsync(() => !page.Has("#this-pc"));
		}
		else
		{
			await page.ClickAsync("#run-set-up");
			await page.UntilAsync(() => page.Has("#pc-done"));
		}

		Assert.StartsWith("Not running", page.Text("#run-state"));
		Assert.False(page.Has("#run-set-up") || page.Has("#to-fix"));
	}
}
