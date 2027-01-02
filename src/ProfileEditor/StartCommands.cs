using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the app says about starting profiles with programs, next to its list of profiles. Null where programs start nothing.</summary>
/// <param name="IsAutomatic">False while a profile that was started by hand runs.</param>
/// <param name="FocusKnown">False where the system doesn't say which window is in front.</param>
/// <param name="Asking">The profiles that want to run now and have no order.</param>
/// <param name="Orders">Of all profiles.</param>
public sealed record AutomationInfo(bool IsAutomatic, bool FocusKnown, ImmutableArray<string> Asking, ImmutableArray<ProfileOrder> Orders)
{
	public static AutomationInfo? Read(JsonElement reply) => !reply.TryGetProperty("automation", out var automation) ? null : new(
		automation.GetProperty("automatic").GetBoolean(),
		automation.GetProperty("focusKnown").GetBoolean(),
		[..automation.GetProperty("asking").EnumerateArray().Select(static id => id.GetString()!)],
		[
			..automation.GetProperty("orders").EnumerateArray().Select(static order =>
				new ProfileOrder { First = order.GetProperty("first").GetString()!, Second = order.GetProperty("second").GetString()! }),
		]) { WhenNoProgramFits = Text(automation, "whenNoProgramFits") };

	/// <summary>The id of the profile that runs while no program of any profile does. Null: none.</summary>
	public string? WhenNoProgramFits { get; init; }

	public static ProfileRunStatus Status(JsonElement profile) => new()
	{
		State = profile.GetProperty("state").GetString() switch
		{
			"running" => ProfileRunState.Running,
			"waiting" => ProfileRunState.Waiting,
			"paused" => ProfileRunState.Paused,
			"queued" => ProfileRunState.Queued,
			"blocked" => ProfileRunState.Blocked,
			_ => ProfileRunState.Stopped,
		},
		Program = Text(profile, "program"),
		IsPausedByButton = IsSet(profile, "pausedByButton"),
		IsEditorOnly = IsSet(profile, "editorOnly"),
		Behind = Text(profile, "behind"),
		IsBehindManual = IsSet(profile, "behindByHand"),
		LentTo = Text(profile, "lentTo"),
		LentOutputs = Text(profile, "lentOutputs"),
		StartsOver = IsSet(profile, "startsOver"),
		Mode = Text(profile, "mode"),
		TakenOutputs = Text(profile, "takenOutputs"),
		TriesAgain = IsSet(profile, "triesAgain"),
		Reason = Text(profile, "reason"),
		Explanation = Text(profile, "explanation"),
		Command = Text(profile, "command"),
		ShortReason = Text(profile, "shortReason"),
		WayOut = Text(profile, "wayOut"),
		NeedsSetup = IsSet(profile, "needsSetup"),
	};

	private static string? Text(JsonElement profile, string name) => profile.TryGetProperty(name, out var value) ? value.GetString() : null;
	private static bool IsSet(JsonElement profile, string name) => profile.TryGetProperty(name, out var value) && value.GetBoolean();
}

/// <summary>What the Profile tab and the settings do about how profiles start. The editor has them, because they go to the app.</summary>
public sealed record StartCommands
{
	public required Func<ImmutableArray<StoredProfile>> Profiles { get; init; }
	public required Func<AutomationInfo?> Automation { get; init; }

	/// <summary>Changes how the profile starts. That is saved at once, and is no edit to undo or apply.</summary>
	public required Func<Workspace, ActivationDto?, Task> Set { get; init; }

	/// <summary>The programs that run now, and those that profiles name.</summary>
	public required Func<Task<ImmutableArray<ListedProgram>>> Programs { get; init; }

	/// <summary>The first profile goes before the second. With false only this time.</summary>
	public required Func<string, string, bool, Task> Order { get; init; }

	/// <summary>The next time both want to run, the app asks.</summary>
	public required Func<string, string, Task> Forget { get; init; }

	/// <summary>The profile that runs while no program of any profile does. Null: none.</summary>
	public required Func<string?, Task> WhenNoProgramFits { get; init; }

	/// <summary>Programs start and stop the profiles again.</summary>
	public required Func<Task> Automatic { get; init; }

	public required Action ShowSettings { get; init; }

	/// <summary>The app runs on Linux.</summary>
	public Func<bool> IsLinux { get; init; } = static () => false;

	/// <summary>A program as a person on this PC writes it.</summary>
	public string Shown(string program) => ProgramNames.Shown(program, IsLinux());

	/// <summary>The card of a program in a list of them.</summary>
	public CardSubject CardOf(string program, bool isRunning) => new CardSubject.Program(Shown(program), isRunning,
		string.Join(", ", Profiles().Where(profile => profile.Programs.Any(theirs => ProgramNames.CanBeSame(theirs, program))).Select(static profile => profile.Name)));

	/// <summary>The card of an order of two profiles.</summary>
	public CardSubject CardOf(ProfileOrder order)
	{
		var second = Profiles().FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, order.Second))?.Programs ?? [];
		var shared = Profiles().FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, order.First))?.Programs
			.Where(program => second.Any(theirs => ProgramNames.CanBeSame(theirs, program)));
		return new CardSubject.Order(NameOf(order.First), NameOf(order.Second), string.Join(", ", shared?.Select(Shown) ?? []));
	}

	public string NameOf(string profileId) =>
		Profiles().FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, profileId))?.Name ?? profileId;
}

/// <summary>What the page says about a profile that starts with a program.</summary>
public static class StartText
{
	// The words of its fields, for the comparison of versions too.
	public const string ProgramLabel = "Program";
	public const string OutOfFocus = "Out of focus";
	public const string Pause = "Pause until it is back";
	public const string KeepRunning = "Keep running";
	public const string RunsWithEditor = "Keep running while this editor is in focus";

	/// <summary>What the profile does, as the header and the Profile tab say it. "Running" if it just runs.</summary>
	/// <param name="profile">As the app lists it.</param>
	/// <param name="activation">How it starts.</param>
	/// <param name="profiles">All of them, for the name of the one that runs in its place.</param>
	/// <param name="isShort">For where there is little room.</param>
	public static string State(StoredProfile profile, ActivationDto? activation, ImmutableArray<StoredProfile> profiles, bool isShort = false)
	{
		var running = (Find(profiles, profile.Status.Behind) ?? RunsInstead(profiles, profile.Id))?.Name;
		return profile.Status switch
		{
			{ State: ProfileRunState.Running, IsPausedByButton: true } => "Paused",
			{ State: ProfileRunState.Running, IsEditorOnly: true } => "Running for this editor, keys and mouse are not sent",
			{ State: ProfileRunState.Running } => "Running",
			// Its program may well be in focus then.
			{ State: ProfileRunState.Paused, Behind: not null } when running is not null => $"Paused, “{running}” {(profile.Status.IsBehindManual && !isShort ? "was started by hand" : "runs instead")}",
			{ State: ProfileRunState.Paused, Behind: null, Program: { } program } => $"Paused, {program} is not in focus",
			{ State: ProfileRunState.Paused } => "Paused",
			{ State: ProfileRunState.Queued } when running is not null => $"Not running, “{running}” runs instead",
			{ State: ProfileRunState.Queued } => "Not running yet",
			{ State: ProfileRunState.Waiting, Program: { } program } => $"Waiting for {program}",
			{ State: ProfileRunState.Blocked, TakenOutputs: { } outputs } => $"Can’t run: another program uses {outputs}",
			{ State: ProfileRunState.Blocked, ShortReason: { } reason } when isShort => $"Can’t run: {reason}",
			{ State: ProfileRunState.Blocked, Reason: { } reason } => $"Can’t run: {reason}",
			{ State: ProfileRunState.Blocked } => "Can’t run",
			_ when profile.IsRunning => "Running",
			_ when running is not null => $"Not running, “{running}” runs instead",
			_ when activation is { HasPrograms: false } => "No program chosen",
			{ Program: not null } => "Stopped until its program is started again",
			_ => "Not running",
		};
	}

	/// <summary>The color of <see cref="State"/>. The program is in focus and gets nothing: that is no pause.</summary>
	public static string Color(StoredProfile? profile) => profile?.Status.State == ProfileRunState.Blocked ? "bad" : "d";

	/// <summary>What the tooltip adds to that: who has the outputs of a paused profile, what helps a blocked one, and that it goes on somewhere else than where it was. Null if there is nothing to add.</summary>
	/// <param name="profile">As the app lists it.</param>
	/// <param name="profiles">All of them.</param>
	/// <param name="start">The mode that the profile starts in, in words.</param>
	public static string? More(StoredProfile profile, ImmutableArray<StoredProfile> profiles, string start)
	{
		var lent = profile.Status is { LentTo: { } to, LentOutputs: { } outputs } ? $"“{Find(profiles, to)?.Name ?? to}” uses {outputs} until this one goes on." : null;
		var wayOut = profile.Status is { State: ProfileRunState.Blocked } ? profile.Status.WayOut : null;
		// Behind a sentence about something else, "it" would be that.
		var explanation = profile.Status is { State: ProfileRunState.Blocked } ? profile.Status.Explanation : null;
		var again = profile.Status is { State: ProfileRunState.Blocked, TriesAgain: true } blocked
			? $"{(wayOut is null && explanation is null ? "It" : "This profile")} tries again by itself while {blocked.Program ?? "its program"} is in focus." : null;
		var over = profile.Status.StartsOver ? $"This profile goes on in {start}, because its process had to be ended." : null;
		var all = string.Join(' ', new[] { explanation, lent, wayOut, again, over }.Where(static sentence => sentence is not null));
		return all.Length > 0 ? all : null;
	}

	/// <summary>How much of a reason the header says. A text from a device or an extension can be of any length.</summary>
	private const int LongestInHeader = 70;

	/// <summary>What the header says of a profile that can't run.</summary>
	/// <param name="Line">The sentence, or as much of a text as can be read there.</param>
	/// <param name="Short">For where <paramref name="Line"/> doesn't fit. Null if there is no shorter one.</param>
	/// <param name="HasMore">A panel below it has the rest.</param>
	public sealed record Bar(string Line, string? Short, bool HasMore);

	/// <param name="whole">As <see cref="State"/> says it.</param>
	/// <param name="shorter">The same where there is little room. Null if it is no other.</param>
	/// <param name="more">As <see cref="More"/> says it.</param>
	/// <param name="status">What the app says of the profile.</param>
	public static Bar InHeader(string whole, string? shorter, string? more, ProfileRunStatus status)
	{
		var line = string.Join(' ', whole.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
		var isCut = line.Length > LongestInHeader;
		if (isCut)
		{
			// At the end of a word, unless there is none for too long.
			var end = line.LastIndexOf(' ', LongestInHeader);
			line = $"{line[..(end > LongestInHeader / 2 ? end : LongestInHeader)].TrimEnd(',', '.', ':', ';')}…";
		}

		return new(line, shorter, isCut || more is not null || status.Command is not null);
	}

	/// <summary>Adds sentences to a text. It can have a full stop already, if it ends with a reason that another program gave.</summary>
	public static string WithMore(string text, params ReadOnlySpan<string?> more)
	{
		foreach (var sentence in more)
		{
			if (sentence is not null)
			{
				text = $"{text.TrimEnd('.')}. {sentence}";
			}
		}

		return text;
	}

	/// <summary>What pauses a profile, for a tooltip, if that is its own button. It still runs then, and is ready to go on.</summary>
	/// <param name="profile">As the app lists it.</param>
	/// <param name="document">Says what the button is.</param>
	/// <param name="text">What is said otherwise.</param>
	public static string? OrPaused(StoredProfile? profile, ProfileDocument? document, string? text) =>
		profile is { Status: { State: ProfileRunState.Running, IsPausedByButton: true } } && document is not null ? StartMode.PausedNow(document) : text;

	/// <summary><see cref="Word"/> as it is shown behind a name: a profile that its own button pauses is paused too.</summary>
	public static string? Shown(StoredProfile? profile) => profile is { Status: { State: ProfileRunState.Running, IsPausedByButton: true } } ? "paused" : Word(profile);

	/// <summary>"running" or "paused". Null for a profile that only Start gets going.</summary>
	public static string? Word(StoredProfile? profile) => profile switch
	{
		null => null,
		{ Status.State: ProfileRunState.Paused } => "paused",
		// It has its process and can't go on yet, because another program has one of its outputs.
		{ IsRunning: true, Status.State: ProfileRunState.Blocked or ProfileRunState.Queued } => "paused",
		// Without a process too: it goes on by itself, and Stop ends that.
		{ Status: { State: ProfileRunState.Blocked, TriesAgain: true } } => "paused",
		{ IsRunning: true } => "running",
		_ => null,
	};

	/// <summary>The id of the mode that a paused profile comes back in, or starts in if it never ran. Null if it isn't paused, or if nobody knows.</summary>
	/// <param name="start">The id of the mode that it starts in. Null if nobody knows.</param>
	public static string? PausedMode(StoredProfile? profile, string? start) => Word(profile) != "paused" ? null
		: profile!.Status.StartsOver ? start
		// Without a process and without a mode to go on in, it starts.
		: profile.Status.Mode ?? (profile.IsRunning ? null : start);

	private static StoredProfile? Find(ImmutableArray<StoredProfile> profiles, string? profileId) =>
		profileId is null ? null : profiles.FirstOrDefault(profile => ProfileIds.Comparer.Equals(profile.Id, profileId));

	/// <summary>The profile that runs, if it is another one than this. One that is only paused doesn't count.</summary>
	public static StoredProfile? RunsInstead(IEnumerable<StoredProfile> profiles, string profileId) =>
		profiles.FirstOrDefault(other => Word(other) == "running" && !ProfileIds.Comparer.Equals(other.Id, profileId));

	/// <summary>
	/// The program as the user means it: one without an ending is an .exe. Of a whole path, as one copies it, the last folder stays:
	/// the others can be different on each PC.
	/// </summary>
	public static string Program(string typed)
	{
		var name = typed.Trim().Trim('"').Replace('\\', '/');
		if (name.Contains(':') || name.StartsWith('/'))
		{
			name = string.Join('/', name.Split('/', StringSplitOptions.RemoveEmptyEntries).Where(static part => !part.Contains(':')).TakeLast(2));
		}

		if (name.Length > 0 && !ProgramNames.IsValid(name))
		{
			return string.Empty;
		}

		return name.Length == 0 || Path.HasExtension(name) ? name : name + ".exe";
	}

	/// <summary>The question for a program, for "Add program" and for choosing a different one.</summary>
	/// <param name="programs">The programs that run, and those that profiles name.</param>
	/// <param name="has">The programs the profile has already. They aren't offered again.</param>
	/// <param name="choose">Called with the file name.</param>
	/// <param name="isLinux">See <see cref="ProgramNames.Shown"/>.</param>
	public static PickerPage Picker(ImmutableArray<ListedProgram> programs, ImmutableArray<string> has, Action<string> choose, bool isLinux = false) => new()
	{
		Title = "Which program? Choose a running one or type its file name",
		Hint = $"Type the file name, such as Game.exe, or {ProgramNames.Shown("bin/Game.exe", isLinux)} for only the one in that folder",
		Items =
		[
			..programs.Where(program => !has.Any(name => ProgramNames.AreEqual(name, program.Name))).Select(program => new PickerItem
			{
				Text = ProgramNames.Shown(program.Name, isLinux),
				Words = [program.Name],
				Sub = program.IsRunning ? "running" : "used before",
				// There are a hundred programs on any PC, and the game is one of the last that were started.
				OnlyFiltered = false,
				Choose = () =>
				{
					choose(program.Name);
					return null;
				},
			}),
		],
		Create = typed => Program(typed) is { Length: > 0 } name && !programs.Any(program => ProgramNames.AreEqual(program.Name, name)) && !has.Any(other => ProgramNames.AreEqual(other, name))
			?
			[
				new()
				{
					Text = $"Use {ProgramNames.Shown(name, isLinux)}",
					Sub = "a program that is not running",
					IsNew = true,
					Choose = () =>
					{
						choose(name);
						return null;
					},
				},
			]
			: [],
	};
}
