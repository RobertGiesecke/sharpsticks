using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What the menu of the tray icon says about the profiles. There is no icon, no window and no process: the test says what is in front.</summary>
public sealed class ProfileMenuTests : IDisposable
{
	private const string Taskbar = "Shell_TrayWnd";
	private const string Overflow = "NotifyIconOverflowWindow";
	private const string Game = "UnrealWindow";
	private const string Notepad = "Notepad";

	private const string Runs = "* Black | Landing (waiting for Landing.exe)";
	private const string IsPaused = "Black (paused, InTheBlack.exe is not in focus) | Landing (waiting for Landing.exe)";

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks menu").FullName;
	private readonly ProfileAutomationTests.Programs _Programs = new();
	private readonly ProfileAutomationTests.Runs _Runs = new();
	private readonly ProfileAutomationTests.ManualClock _Clock = new();
	private readonly ProfileCatalog _Catalog;
	private readonly ProfileAutomation _Automation;
	private readonly MenuArea _Area;

	public ProfileMenuTests()
	{
		Write("black", "Black", """ "activation": { "programs": ["InTheBlack.exe"] }, """);
		Write("landing", "Landing", """ "activation": { "programs": ["Landing.exe"] }, """);
		_Catalog = new(_Folder);
		_Automation = new(_Catalog.Read, _Runs, _Programs, new AppSettingsInMemory(), _Clock);
		_Area = new(_Runs);
		_Automation.Start();
		_Programs.Start("InTheBlack.exe");
		Front(Game, "InTheBlack.exe");
	}

	public void Dispose()
	{
		_Automation.Dispose();
		Directory.Delete(_Folder, recursive: true);
	}

	private void Write(string id, string name, string activation) => File.WriteAllText(Path.Combine(_Folder, $"{id}.json"),
		Json(ButtonRoute).Replace("\"id\": \"test\",", $"\"id\": \"{id}\", {activation}").Replace("\"name\": \"Test profile\"", $"\"name\": \"{name}\""));

	/// <summary>A window comes to the front, and stays there for some time.</summary>
	private void Front(string windowClass, string program = "explorer.exe", double seconds = 5)
	{
		_Area.OnForeground(windowClass);
		_Programs.Focus(program);
		Settle();
		_Clock.Advance(TimeSpan.FromSeconds(seconds));
		Settle();
	}

	private void Settle() => _Automation.LookAsync().GetAwaiter().GetResult();
	private ProfileMenu Menu() => ProfileMenu.Of(_Catalog.Read(), _Runs, _Automation, _Area.Ran);
	private string Lines() => string.Join(" | ", Menu().Lines.Select(static line => (line.IsMarked ? "* " : string.Empty) + line.Text));

	[Fact]
	public void AProfileThatItsButtonPauses_IsPaused()
	{
		_Runs.PauseButton(true);
		Settle();
		Assert.Equal("* Black (paused) | Landing (waiting for Landing.exe)", Lines());
		_Runs.PauseButton(false);
		Settle();
		Assert.Equal(Runs, Lines());
	}

	/// <summary>As in the editor: those that can’t be read come last. One that only can’t start right now keeps its place.</summary>
	[Fact]
	public void ThoseThatCannotBeRead_AreAfterTheOthers()
	{
		Write("zulu", "Zulu", string.Empty);
		File.WriteAllText(Path.Combine(_Folder, "beta.json"), """{ "formatVersion": 1, "id": "beta", "name": "Beta" """);
		File.WriteAllText(Path.Combine(_Folder, "alpha.json"), """{ "formatVersion": 99, "id": "alpha", "name": "Alpha" }""");
		string[] names = ["Black", "Landing", "Zulu", "Alpha", "Beta"];
		Assert.Equal(names, Menu().Lines.Select(static line => line.Profile.Name));

		_Runs.RefusedFor = "landing";
		_Programs.Start("Landing.exe");
		Front(Game, "Landing.exe");
		var lines = Menu().Lines;

		Assert.StartsWith("Landing (can’t run", lines[1].Text, StringComparison.Ordinal);
		Assert.Equal(names, lines.Select(static line => line.Profile.Name));
		var store = new ProfileStore(_Catalog, static () => null);
		Assert.Equal(names, store.List().Select(static profile => profile.Name).Concat(store.Unreadable().Select(static file => file.Name)));
	}

	[Fact]
	public void DirectlyFromTheGame_ItRuns()
	{
		Front(Taskbar, seconds: 0.05);
		Assert.False(_Runs.Steering.IsPaused);
		Assert.Equal(Runs, Lines());
	}

	[Theory]
	[InlineData("Shell_TrayWnd")]
	[InlineData("Shell_SecondaryTrayWnd")]
	[InlineData("NotifyIconOverflowWindow")]
	[InlineData("TopLevelWindowForOverflowXamlIsland")]
	public void OnlyTheWayToTheMenuHasPausedIt_ItRuns(string windowClass)
	{
		Front(windowClass);
		Assert.True(_Runs.Steering.IsPaused);
		Assert.Equal(Runs, Lines());
		Assert.Equal("Black", Menu().Stops?.Name);
	}

	[Fact]
	public void ThroughTheOverflowArea_ItRuns()
	{
		Front(Taskbar);
		Front(Overflow);
		Front(MenuArea.TrayWindow, "sharpsticks.exe");
		Assert.Equal(Runs, Lines());
	}

	[Fact]
	public void FromAnotherWindow_ItIsPaused()
	{
		Front(Notepad, "Notepad.exe");
		Assert.Equal(IsPaused, Lines());
		Front(Taskbar);
		Front(MenuArea.TrayWindow, "sharpsticks.exe");
		Assert.Equal(IsPaused, Lines());
		Assert.Equal("Black", Menu().Stops?.Name);
	}

	[Fact]
	public void OpenedTwice_ItStillRuns_UntilAnotherWindowIsInFront()
	{
		Front(Taskbar);
		Front(MenuArea.TrayWindow, "sharpsticks.exe");
		Front(Taskbar);
		// A window that is gone before anybody can ask for its class.
		Front(string.Empty);
		Assert.Equal(Runs, Lines());

		Front(Notepad, "Notepad.exe");
		Front(Taskbar);
		Assert.Equal(IsPaused, Lines());

		Front(Game, "InTheBlack.exe");
		Front(Taskbar);
		Assert.Equal(Runs, Lines());
	}

	[Fact]
	public void ItsProgramEndsMeanwhile_ItWaits()
	{
		Front(Taskbar);
		_Programs.End("InTheBlack.exe");
		Settle();
		Assert.Equal("Black (waiting for InTheBlack.exe) | Landing (waiting for Landing.exe)", Lines());
	}

	[Fact]
	public void StoppedInTheMenu_ItIsNotShownAsRunning()
	{
		Front(Taskbar);
		Menu().StopAsync(_Runs, _Automation).GetAwaiter().GetResult();
		Settle();
		Assert.DoesNotContain("*", Lines(), StringComparison.Ordinal);
		Assert.Null(_Runs.Running);
	}

	/// <summary>The other one doesn't pause out of focus, so it goes on as soon as the game is not in front.</summary>
	[Fact]
	public void AnotherOneRunsMeanwhile_ItIsShownAsBefore()
	{
		Write("landing", "Landing", """ "activation": { "programs": ["Landing.exe"], "whenUnfocused": "keepRunning" }, """);
		_Automation.Refresh();
		_Automation.SetOrder("black", "landing", remember: true);
		_Programs.Start("Landing.exe", focus: false);
		Settle();
		const string before = "* Black | Landing (not running, another profile goes first)";
		Assert.Equal(before, Lines());

		Front(Taskbar);
		Assert.Equal("landing", _Runs.Running?.Id);
		Assert.Equal("* Black | Landing (paused, “Black” runs instead)", Lines());
		Assert.Equal("Black", Menu().Stops?.Name);

		// By hand, it is what the user wants.
		_Automation.RunByHandAsync("landing").GetAwaiter().GetResult();
		Settle();
		Assert.Equal("Black (paused, “Landing” was started by hand) | * Landing", Lines());
	}
}
