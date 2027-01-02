namespace SharpSticks.Profiles;

/// <summary>How a button has to be pressed for a <see cref="PressSourceDto"/>.</summary>
public enum PressHow
{
	/// <summary>Let go again within the time. That is known only then, so it gives a pulse.</summary>
	Tapped,

	/// <summary>On from when it was held for the time, until it is let go.</summary>
	HeldFor,

	/// <summary>A second press within the time. On while that one is held.</summary>
	PressedTwice,

	/// <summary>Tapped, and no second press followed within the time. It gives a pulse, that much later.</summary>
	PressedOnce,

	/// <summary>On and off with each press.</summary>
	Toggled,

	/// <summary>A tap switches it. Held longer than the time, it is on until it is let go.</summary>
	ToggledOrHeld,
}

/// <summary>
/// A way to press a button, around any button: one of a device, a key, a state, also an expression. It can be wherever a button can be.
/// A profile with one has <see cref="ProfileDocument.GapsFormatVersion"/>.
/// </summary>
public sealed record PressSourceDto : ButtonSourceDto
{
	internal const string Kind = "press";

	public required PressHow How { get; init; }
	public required ButtonSourceDto Source { get; init; }

	/// <summary>How long a tap may last, how long it has to be held, or how soon the second press has to follow. Not set: what the shared settings say.</summary>
	public double? Ms { get; init; }

	/// <summary>How long the pulse is, only for those that give one. Not set: what the shared settings say.</summary>
	public double? PulseMs { get; init; }

	/// <summary>The id of named settings of the type <see cref="SharedSettingTypes.Taps"/>, see <see cref="ProfileDocument.NamedSettings"/>.</summary>
	public string? Settings { get; init; }

	/// <summary>Whether <see cref="Ms"/> means anything.</summary>
	public static bool HasTime(PressHow how) => how != PressHow.Toggled;

	/// <summary>Whether <see cref="PulseMs"/> means anything.</summary>
	public static bool HasPulse(PressHow how) => how is PressHow.Tapped or PressHow.PressedOnce;
}
