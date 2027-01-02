using SharpSticks.LinuxInput;

namespace SharpSticks.Tests;

/// <summary>
/// Which programs run and which one is in front on Linux (library design, "Windows and Linux"). Everything but the
/// calls into the system: /proc is a folder of the test, and the window in front is set by hand.
/// </summary>
public sealed class LinuxProcessTests : IDisposable
{
	private sealed class Files : IProcessFiles
	{
		public Dictionary<int, ProcessFacts> Processes { get; } = [];
		public bool IsReadable { get; set; } = true;

		public void FillProcessIds(List<int> processIds)
		{
			if (IsReadable)
			{
				processIds.AddRange(Processes.Keys);
			}
		}

		public bool TryRead(int processId, out ProcessFacts facts) => Processes.TryGetValue(processId, out facts);
	}

	private sealed class Front : IFocusedWindow
	{
		public int? Process { get; set; }
		public int? ProcessId() => Process;

		public void Dispose()
		{
		}
	}

	private static readonly ProcessFacts _Shell = new("bash", "/usr/bin/bash", "bash\0");
	private static readonly ProcessFacts _Native = new("Game", "/home/me/games/Game", "/home/me/games/Game\0-windowed\0");

	// As Proton starts a game: the file that runs is Wine's, and the kernel cuts the name.
	private static readonly ProcessFacts _UnderWine = new("Infinity Battle", "/usr/lib/wine/wine64-preloader",
		"Z:\\games\\Infinity Battlescape\\Infinity Battlescape.exe\0-fullscreen\0");

	private readonly string _Folder = Path.Combine(Path.GetTempPath(), $"sharpsticks-proc-{Guid.NewGuid():N}");
	private readonly Files _Files = new();
	private readonly Front _Front = new();

	public void Dispose()
	{
		if (Directory.Exists(_Folder))
		{
			Directory.Delete(_Folder, recursive: true);
		}
	}

	private static ProcessCondition Running(string name) => ProcessEvents.For(name).Running;
	private static ProcessCondition Focused(string name) => ProcessEvents.For(name).Focused;

	private void Write(string processId, string name, string commandLine, string? executable)
	{
		var folder = Path.Combine(_Folder, processId);
		Directory.CreateDirectory(folder);
		File.WriteAllText(Path.Combine(folder, "comm"), name + "\n");
		File.WriteAllText(Path.Combine(folder, "cmdline"), commandLine);
		if (executable is not null)
		{
			File.WriteAllText(Path.Combine(folder, "exe.target"), executable);
		}
	}

	/// <summary>Links need a privilege on Windows, so a file next to it says where the link would lead.</summary>
	private ProcFolder Proc() => new(_Folder, static link => File.Exists(link + ".target") ? File.ReadAllText(link + ".target") : throw new IOException("Not yours."));

	[Fact]
	public void TheFolder_GivesEachProcess_AndNothingElse()
	{
		Write("100", "bash", "bash\0", "/usr/bin/bash");
		Write("2315", "Infinity Battle", _UnderWine.CommandLine, _UnderWine.Executable);
		Write("7", "kthreadd", string.Empty, null);
		Directory.CreateDirectory(Path.Combine(_Folder, "self"));
		Directory.CreateDirectory(Path.Combine(_Folder, "sys"));
		var proc = Proc();

		var ids = new List<int>();
		proc.FillProcessIds(ids);
		Assert.Equal([7, 100, 2315], ids.Order());

		Assert.True(proc.TryRead(2315, out var game));
		Assert.Equal(_UnderWine, game);
		// The link of somebody else's process can't be read. The rest still counts.
		Assert.True(proc.TryRead(7, out var kernel));
		Assert.Equal(new("kthreadd", null, string.Empty), kernel);
		// It has ended in the meantime.
		Assert.False(proc.TryRead(4242, out _));
	}

	[Fact]
	public void AFolderThatIsNotThere_HasNoProcesses()
	{
		var ids = new List<int> { 1 };
		Proc().FillProcessIds(ids);
		Assert.Empty(ids);
	}

	[Theory]
	[InlineData("Game.exe", true)]
	[InlineData("game", true)]
	[InlineData("Game2.exe", false)]
	[InlineData("bash", false)]
	public void ANativeProgram_IsFoundByItsFile_WithOrWithoutExe(string asked, bool expected) =>
		Assert.Equal(expected, ProcessNames.Matches(_Native, Running(asked)));

	[Theory]
	[InlineData("games/Game", true)]
	[InlineData(@"me\games\Game.exe", true)]
	[InlineData("bin/Game", false)]
	public void ANativeProgram_WithAFolder_IsOnlyTheOneThere(string asked, bool expected) =>
		Assert.Equal(expected, ProcessNames.Matches(_Native, Running(asked)));

	[Fact]
	public void AProgramUnderWine_IsFoundByTheExeOfItsCommandLine()
	{
		Assert.True(ProcessNames.Matches(_UnderWine, Running("infinity battlescape/Infinity Battlescape.exe")));
		Assert.False(ProcessNames.Matches(_UnderWine, Running("bin/Infinity Battlescape.exe")));
		Assert.True(ProcessNames.Matches(_UnderWine, Running("Infinity Battlescape.exe")));
		Assert.True(ProcessNames.Matches(_UnderWine, Running("infinity battlescape")));
		Assert.False(ProcessNames.Matches(_UnderWine, Running("Battlescape.exe")));
		Assert.Equal("Infinity Battlescape.exe", ProcessNames.Shown(_UnderWine).ToString());

		// Started as "wine Game.exe": the program is an argument of the loader.
		var loader = new ProcessFacts("wine64", "/usr/bin/wine64", "wine64\0/games/Game.exe\0");
		Assert.True(ProcessNames.Matches(loader, Running("Game.exe")));
		Assert.Equal("Game.exe", ProcessNames.Shown(loader).ToString());
	}

	[Fact]
	public void AnExeThatIsOnlyAnArgument_OfAnotherProgram_DoesNotCount()
	{
		var search = new ProcessFacts("grep", "/usr/bin/grep", "grep\0Game.exe\0notes.txt\0");
		Assert.False(ProcessNames.Matches(search, Running("Game.exe")));
		Assert.Equal("grep", ProcessNames.Shown(search).ToString());
	}

	[Fact]
	public void AFileThatWasReplacedWhileItRuns_IsStillThatProgram() =>
		Assert.True(ProcessNames.Matches(new("Game", "/opt/Game (deleted)", "/opt/Game\0"), Running("Game")));

	[Fact]
	public void WithoutItsFile_AProcessIsFoundByItsShortName_AlsoWhereThatIsCut()
	{
		Assert.True(ProcessNames.Matches(new("Game", null, "Game\0"), Running("Game.exe")));
		var cut = new ProcessFacts("VeryLongProgram", null, "x\0");
		Assert.True(ProcessNames.Matches(cut, Running("VeryLongProgramName")));
		Assert.False(ProcessNames.Matches(cut, Running("VeryLongProgra")));
		Assert.False(ProcessNames.Matches(new("Game", null, "Game\0"), Running("GameServer")));
	}

	[Fact]
	public void TheListOfPrograms_HasEachNameOnce_AndNoThreadsOfTheKernel()
	{
		_Files.Processes[1] = _Shell;
		_Files.Processes[2] = _Shell;
		_Files.Processes[3] = _UnderWine;
		_Files.Processes[4] = new("kworker/0:1", null, string.Empty);
		_Files.Processes[5] = _Native;
		var watcher = new LinuxProcessWatcher(_Files, _Front, poll: null);

		Assert.Equal(["bash", "Game", "Infinity Battlescape.exe"], watcher.RunningPrograms());
	}

	[Fact]
	public void Running_FollowsTheProcesses_AndSetsTheSharedEvent()
	{
		_Files.Processes[1] = _Shell;
		var watcher = new LinuxProcessWatcher(_Files, _Front, poll: null);
		using var changed = new AutoResetEvent(false);
		using var condition = watcher.Open(Running("Infinity Battlescape.exe"), changed);
		Assert.False(condition.IsActive);
		Assert.Same(changed, condition.Changed);
		Assert.False(changed.WaitOne(0));

		_Files.Processes[9] = _UnderWine;
		watcher.Refresh();
		Assert.True(condition.IsActive);
		Assert.True(changed.WaitOne(0));

		// The window is asked for more often than the list is read. Nothing changes in between.
		_Files.Processes.Remove(9);
		watcher.Refresh(readsList: false);
		Assert.True(condition.IsActive);

		watcher.Refresh();
		Assert.False(condition.IsActive);
		Assert.True(changed.WaitOne(0));
	}

	[Fact]
	public void AProgramThatRunsAlready_IsSeenWhenTheConditionOpens()
	{
		_Files.Processes[5] = _Native;
		var watcher = new LinuxProcessWatcher(_Files, _Front, poll: null);
		using var condition = watcher.Open(Running("Game.exe"));
		Assert.True(condition.IsActive);
	}

	[Fact]
	public void AListThatCannotBeRead_ChangesNothing()
	{
		_Files.Processes[5] = _Native;
		var watcher = new LinuxProcessWatcher(_Files, _Front, poll: null);
		using var condition = watcher.Open(Running("Game.exe"));

		_Files.IsReadable = false;
		watcher.Refresh();
		Assert.True(condition.IsActive);
	}

	[Fact]
	public void Focused_FollowsTheWindowInFront()
	{
		_Files.Processes[1] = _Shell;
		_Files.Processes[9] = _UnderWine;
		_Front.Process = 1;
		var watcher = new LinuxProcessWatcher(_Files, _Front, poll: null);
		Assert.True(watcher.FocusKnown);
		using var game = watcher.Open(Focused("Infinity Battlescape.exe"));
		using var running = watcher.Open(Running("Infinity Battlescape.exe"));
		Assert.False(game.IsActive);
		Assert.True(running.IsActive);

		_Front.Process = 9;
		watcher.Refresh(readsList: false);
		Assert.True(game.IsActive);
		Assert.True(running.IsActive);

		// No window in front, or one that doesn't say whose it is.
		_Front.Process = null;
		watcher.Refresh(readsList: false);
		Assert.False(game.IsActive);

		// A window of a process that has ended.
		_Front.Process = 4242;
		watcher.Refresh();
		Assert.False(game.IsActive);
		Assert.True(running.IsActive);
	}

	[Fact]
	public void AProgramThatStartsInFront_RunsWithTheSameLook()
	{
		_Files.Processes[1] = _Shell;
		_Front.Process = 1;
		var watcher = new LinuxProcessWatcher(_Files, _Front, poll: null);
		using var game = watcher.Open(Focused("Infinity Battlescape.exe"));
		using var running = watcher.Open(Running("Infinity Battlescape.exe"));
		Assert.False(running.IsActive);

		// The window is asked for before the list is read again.
		_Files.Processes[9] = _UnderWine;
		_Front.Process = 9;
		watcher.Refresh(readsList: false);
		Assert.True(game.IsActive);
		Assert.True(running.IsActive);

		// It goes on running behind another window, and a list that has it changes nothing.
		_Front.Process = 1;
		watcher.Refresh(readsList: false);
		Assert.False(game.IsActive);
		Assert.True(running.IsActive);
		watcher.Refresh();
		Assert.True(running.IsActive);

		// Gone, and then in front again while there is no list.
		_Files.Processes.Remove(9);
		watcher.Refresh();
		Assert.False(running.IsActive);
		_Files.Processes[9] = _UnderWine;
		_Files.IsReadable = false;
		_Front.Process = 9;
		watcher.Refresh();
		Assert.True(game.IsActive);
		Assert.True(running.IsActive);
	}

	[Fact]
	public void WhereTheSessionDoesNotTell_FocusedHoldsWhileTheProgramRuns()
	{
		_Files.Processes[1] = _Shell;
		var watcher = new LinuxProcessWatcher(_Files, focus: null, poll: null);
		Assert.False(watcher.FocusKnown);

		using var changed = new AutoResetEvent(false);
		using var game = watcher.Open(Focused("Game.exe"), changed);
		using var running = watcher.Open(Running("Game.exe"));
		Assert.False(game.IsActive);

		_Files.Processes[5] = _Native;
		watcher.Refresh();
		Assert.True(game.IsActive);
		Assert.True(running.IsActive);
		Assert.True(changed.WaitOne(0));

		// Between two readings of the list it stays as it is, like a condition for a program that runs.
		watcher.Refresh(readsList: false);
		Assert.True(game.IsActive);

		_Files.Processes.Remove(5);
		watcher.Refresh();
		Assert.False(game.IsActive);
		Assert.True(changed.WaitOne(0));
	}

	[Fact]
	public void AClosedCondition_IsNotFollowedAnyMore()
	{
		var watcher = new LinuxProcessWatcher(_Files, _Front, poll: null);
		using var changed = new AutoResetEvent(false);
		var condition = watcher.Open(Running("Game.exe"), changed);
		condition.Dispose();

		_Files.Processes[5] = _Native;
		watcher.Refresh();
		Assert.False(condition.IsActive);
		// The event belongs to whoever gave it.
		Assert.False(changed.WaitOne(0));
	}

	[Theory]
	[InlineData("x11", null, ":0", true)]
	[InlineData(null, null, ":0", true)]
	// Wayland has DISPLAY too, for old programs. Its X server only knows their windows.
	[InlineData("wayland", "wayland-0", ":0", false)]
	[InlineData(null, "wayland-0", ":0", false)]
	[InlineData("Wayland", null, ":0", false)]
	[InlineData("tty", null, null, false)]
	[InlineData("x11", null, "", false)]
	public void TheSession_SaysHowTheWindowInFrontIsFound(string? sessionType, string? waylandDisplay, string? display, bool isX11) =>
		Assert.Equal(isX11 ? FocusSource.X11 : FocusSource.None, LinuxSession.FocusSourceOf(sessionType, waylandDisplay, display));
}
