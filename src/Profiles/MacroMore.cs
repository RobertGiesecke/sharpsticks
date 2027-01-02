namespace SharpSticks.Profiles;

// More that a macro can do. A profile with one of these has ProfileDocument.GapsFormatVersion.

/// <summary>How often the steps of a macro run. One without this runs them once.</summary>
public enum MacroRepeatKind
{
	/// <summary>As often as <see cref="MacroRepeatDto.Times"/> says.</summary>
	Times,
	WhileHeld,
	UntilPressedAgain,
}

public sealed record MacroRepeatDto
{
	public required MacroRepeatKind How { get; init; }

	/// <summary>At least 2, only for <see cref="MacroRepeatKind.Times"/>.</summary>
	public int? Times { get; init; }

	/// <summary>From the end of one run to the start of the next. Not set: what the shared settings say.</summary>
	public double? PauseMs { get; init; }

	/// <summary>The id of named settings of the type <see cref="SharedSettingTypes.Macros"/>.</summary>
	public string? Settings { get; init; }
}

/// <summary>
/// The steps after this one run with the next press of the same button. After the last ones it starts over. Only in the steps for pressing.
/// </summary>
public sealed record WaitForPressDto : MacroActionDto
{
	internal const string Kind = "waitForPress";

	/// <summary>The next press starts over if it comes later than this. Not set: it goes on however late it is.</summary>
	public double? StartOverAfterMs { get; init; }
}

/// <summary>Waits until the button that started the macro is let go, which it can be already. Only in the steps for pressing.</summary>
public sealed record WaitForReleaseDto : MacroActionDto
{
	internal const string Kind = "waitForRelease";
}

/// <summary>Waits as long as a key is usually held, between pressing and releasing something. The shared settings say how long that is.</summary>
public sealed record WaitHeldDto : MacroActionDto
{
	internal const string Kind = "waitHeld";
}

/// <summary>Moves an axis of an output. A route of the same axis takes over again when its input moves.</summary>
public sealed record MoveAxisDto : MacroActionDto
{
	internal const string Kind = "moveAxis";

	public required string Output { get; init; }
	public required Axis Axis { get; init; }

	/// <summary>From -1 to 1.</summary>
	public required double To { get; init; }

	/// <summary>How long the way takes. Not set: it is there at once. The next step doesn't wait for it.</summary>
	public double? OverMs { get; init; }
}

public sealed record PlaySoundDto : MacroActionDto
{
	internal const string Kind = "playSound";

	/// <summary>The name of a file that is kept beside the profile, without a folder.</summary>
	public required string File { get; init; }

	/// <summary>From 0 to 1. Not set: as loud as the file is.</summary>
	public double? Volume { get; init; }

	/// <summary>The next step waits until it is over.</summary>
	public bool? WaitForEnd { get; init; }
}

public sealed record SayDto : MacroActionDto
{
	internal const string Kind = "say";

	/// <summary>Not set: the name of the mode that the step is in, whatever it is called later. So only a mode can leave it out.</summary>
	public string? Text { get; init; }

	/// <summary>As the system calls it. Not set, or not on this PC: the usual one.</summary>
	public string? Voice { get; init; }

	/// <summary>1 is the usual speed, 2 is twice as fast.</summary>
	public double? Speed { get; init; }

	/// <inheritdoc cref="PlaySoundDto.WaitForEnd"/>
	public bool? WaitForEnd { get; init; }
}

/// <summary>Starts a program. Each PC asks its user first, and until then it does nothing.</summary>
public sealed record StartProgramDto : MacroActionDto
{
	internal const string Kind = "startProgram";

	/// <summary>Its whole path. Nothing is searched for, so that it is always the program that was allowed.</summary>
	public required string Program { get; init; }

	public string? Arguments { get; init; }
	public string? WorkingFolder { get; init; }
}

/// <summary>Ends this profile and starts another one.</summary>
public sealed record StartProfileDto : MacroActionDto
{
	internal const string Kind = "startProfile";

	/// <summary>The <see cref="ProfileDocument.Id"/> of the other one.</summary>
	public required string Profile { get; init; }
}

/// <summary>Ends this profile.</summary>
public sealed record StopProfileDto : MacroActionDto
{
	internal const string Kind = "stopProfile";
}

/// <summary>Moves the mouse at the same speed for as long as the button is held.</summary>
public sealed record MouseMoveTargetDto : ButtonTargetDto
{
	internal const string Kind = "mouseMove";

	/// <summary>In degrees, clockwise: 0 is up, 90 is right.</summary>
	public required double Direction { get; init; }

	/// <summary>Pixels per second.</summary>
	public required double Speed { get; init; }
}
