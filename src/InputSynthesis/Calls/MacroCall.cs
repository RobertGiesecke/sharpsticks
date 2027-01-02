namespace SharpSticks.InputSynthesis.Calls;

/// <summary>
/// Something that a step of a macro asks for and that isn't done by the frame loop: a sound, a text that is spoken, a program, another
/// profile. An <see cref="IMacroHost"/> does it.
/// </summary>
public abstract record MacroCall;

/// <summary>Plays a sound file.</summary>
public sealed record PlaySoundCall : MacroCall
{
	/// <summary>The path of the file. WAV everywhere, and what the system can read besides.</summary>
	public required string File { get; init; }

	/// <summary>From 0 to 1. 1 is as loud as the file is.</summary>
	public double Volume { get; init; } = 1.0;
}

/// <summary>Says a text.</summary>
public sealed record SpeakCall : MacroCall
{
	public required string Text { get; init; }

	/// <summary>The name of a voice of this PC, or a part of it. Null, or one that isn't there: the usual one of the system.</summary>
	public string? Voice { get; init; }

	/// <summary>1 is the usual speed of the voice, 2 twice as fast.</summary>
	public double Speed { get; init; } = 1.0;

	/// <summary>From 0 to 1.</summary>
	public double Volume { get; init; } = 1.0;
}

/// <summary>Starts a program, without a shell in between.</summary>
public sealed record StartProgramCall : MacroCall
{
	/// <summary>The path of the program.</summary>
	public required string Program { get; init; }

	/// <summary>What comes after the program in a command, with quotes around what contains spaces.</summary>
	public string Arguments { get; init; } = string.Empty;

	/// <summary>Where the program starts. Null: in its own folder.</summary>
	public string? Folder { get; init; }

	/// <summary>The whole command, for somebody who has to allow it.</summary>
	public string Command => (Program.Contains(' ') ? $"\"{Program}\"" : Program) + (Arguments.Length > 0 ? $" {Arguments}" : string.Empty);
}

/// <summary>Starts another profile in place of this one. Only the app knows profiles.</summary>
public sealed record StartProfileCall : MacroCall
{
	/// <summary>What the app calls it.</summary>
	public required string Profile { get; init; }
}

/// <summary>Ends this profile. A script ends too.</summary>
public sealed record StopProfileCall : MacroCall;