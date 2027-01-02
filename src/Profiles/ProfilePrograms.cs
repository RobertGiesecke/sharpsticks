namespace SharpSticks.Profiles;

/// <summary>What a profile does right now, as the app that starts and stops profiles sees it (library design, section 6c).</summary>
public enum ProfileRunState
{
	/// <summary>It starts by hand and wasn't started, or it was stopped by hand.</summary>
	Stopped,

	/// <summary>None of its programs is running.</summary>
	Waiting,
	Running,

	/// <summary>A program of it is running, but not in front. Everything is let go, and its mode stays.</summary>
	Paused,

	/// <summary>It would run, but another profile goes first, or nobody has said yet which one does.</summary>
	Queued,

	/// <summary>It can't run as it is.</summary>
	Blocked,
}

public sealed record ProfileRunStatus
{
	public static ProfileRunStatus Stopped { get; } = new() { State = ProfileRunState.Stopped };

	public required ProfileRunState State { get; init; }

	/// <summary>The program it runs for, waits for, or is paused for.</summary>
	public string? Program { get; init; }

	/// <summary>It runs only because its editor is in front: keys and mouse actions are worked out and not sent.</summary>
	public bool IsEditorOnly { get; init; }

	/// <summary>For <see cref="ProfileRunState.Running"/>: the button that pauses it is on, see <see cref="ProfileDocument.PausedWhile"/>.</summary>
	public bool IsPausedByButton { get; init; }

	/// <summary>
	/// For <see cref="ProfileRunState.Queued"/> and <see cref="ProfileRunState.Paused"/>: the id of the profile that runs in its place. Null
	/// while nobody has chosen, and for one that is paused only because its program isn't in front.
	/// </summary>
	public string? Behind { get; init; }

	/// <summary><see cref="Behind"/> was started by hand.</summary>
	public bool IsBehindManual { get; init; }

	/// <summary>For <see cref="ProfileRunState.Paused"/>: the id of the profile that has some of its output devices until it goes on.</summary>
	public string? LentTo { get; init; }

	/// <summary>The names of those output devices, for a sentence: "VJoy1 and VJoy2".</summary>
	public string? LentOutputs { get; init; }

	/// <summary>For <see cref="ProfileRunState.Paused"/>: the id of the mode it goes on in. Null if that isn't known, or if it <see cref="StartsOver"/>.</summary>
	public string? Mode { get; init; }

	/// <summary>
	/// For <see cref="ProfileRunState.Paused"/>: its process had to be ended, so it goes on in the mode it starts in, and not where
	/// it was.
	/// </summary>
	public bool StartsOver { get; init; }

	/// <summary>For <see cref="ProfileRunState.Blocked"/>: why, as one sentence, or as whatever text a device or an extension gave.</summary>
	public string? Reason { get; init; }

	/// <summary>What <see cref="Reason"/> means, and what to do about it. Null if there is no more to say.</summary>
	public string? Explanation { get; init; }

	/// <summary>Helps if it is run once in a terminal.</summary>
	public string? Command { get; init; }

	/// <summary><see cref="Reason"/> for where there is little room. Null if there is no shorter one.</summary>
	public string? ShortReason { get; init; }

	/// <summary>For <see cref="ProfileRunState.Blocked"/>: what the user can do about it, as a sentence. Null if there is nothing to say.</summary>
	public string? WayOut { get; init; }

	/// <summary>For <see cref="ProfileRunState.Blocked"/>: what the editor can set up on this PC is missing, see <see cref="IPcSetup"/>.</summary>
	public bool NeedsSetup { get; init; }

	/// <summary>
	/// For <see cref="ProfileRunState.Blocked"/>: the names of the output devices that another program has, for a sentence: "VJoy1 and
	/// VJoy2". Null for every other cause.
	/// </summary>
	public string? TakenOutputs { get; init; }

	/// <summary>For <see cref="ProfileRunState.Blocked"/>: it is tried again by itself while its program is in front.</summary>
	public bool TriesAgain { get; init; }
}

/// <summary>A program for the picker of "Starts with a program": a file name, never a path or a window title.</summary>
public sealed record ListedProgram(string Name, bool IsRunning);

/// <summary>Of two profiles that want to run at the same moment, <see cref="First"/> does.</summary>
public sealed record ProfileOrder
{
	public required string First { get; init; }
	public required string Second { get; init; }

	public bool IsFor(string one, string other) =>
		ProfileIds.Comparer.Equals(First, one) && ProfileIds.Comparer.Equals(Second, other)
		|| ProfileIds.Comparer.Equals(First, other) && ProfileIds.Comparer.Equals(Second, one);
}

/// <summary>Starting, pausing and stopping profiles by the programs that run, for the editor.</summary>
public interface IProfilePrograms
{
	/// <summary>False where the system doesn't say which window is in front. A profile then runs as long as its program does.</summary>
	bool FocusKnown { get; }

	/// <summary>False while a profile that was started by hand runs: programs start nothing until it is stopped.</summary>
	bool IsAutomatic { get; }

	ProfileRunStatus StatusOf(string profileId);

	/// <summary>The profiles that want to run now and have no order. Empty if nothing has to be decided.</summary>
	ImmutableArray<string> Asking { get; }

	/// <summary>The orders that are remembered, of all profiles.</summary>
	ImmutableArray<ProfileOrder> Orders { get; }

	/// <param name="first">Goes first.</param>
	/// <param name="second">Waits.</param>
	/// <param name="remember">False: only until other profiles want to run.</param>
	void SetOrder(string first, string second, bool remember);

	/// <summary>The next time both want to run, the user is asked again.</summary>
	void ForgetOrder(string one, string other);

	/// <summary>The id of the profile that runs while no program of any profile does. Null: none. It can be one that is gone.</summary>
	string? WhenNoProgramFits { get; }

	void SetWhenNoProgramFits(string? profileId);

	/// <summary>Programs start and stop the profiles again, after one was started or stopped by hand.</summary>
	void Automatic();

	/// <summary>An editor says which profile it shows while it is in front.</summary>
	/// <param name="editor">Who says so.</param>
	/// <param name="profileId">Null: it isn't in front anymore, or it is gone.</param>
	void EditorFocus(object editor, string? profileId);

	/// <summary>The programs that are running, and those that profiles name.</summary>
	ImmutableArray<ListedProgram> Programs();
}

/// <summary>The app's own settings, which belong to this PC and to no profile.</summary>
public sealed record AppSettingsDocument
{
	/// <summary>Which of two profiles goes first when both want to run.</summary>
	public ImmutableArray<ProfileOrder>? Order { get; init; }

	/// <summary>The id of the profile that runs while no program of any profile does. Null: none.</summary>
	public string? WhenNoProgramFits { get; init; }

	/// <summary>For the import of files of other programs.</summary>
	public ImportsDto? Imports { get; init; }
}

public interface IAppSettings
{
	AppSettingsDocument Read();

	/// <exception cref="ProfileException">The file can't be written.</exception>
	void Change(Func<AppSettingsDocument, AppSettingsDocument> change);

	/// <summary>Raised on any thread, after every change.</summary>
	event Action? Changed;
}
