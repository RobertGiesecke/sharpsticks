using System.ComponentModel;

namespace SharpSticks.InputAbstractions;

/// <summary>How long a tap, a longer press and the pause between two presses are.</summary>
/// <remarks>Everything that counts taps should follow these, also in an extension. Then one setting of the user is enough for all.</remarks>
[DeriveConfig("tapTimes"), DisplayName("Taps")]
public sealed record TapTimes : SharedSettings<TapTimes>
{
	/// <summary>A press that is let go within this time is a tap.</summary>
	[Duration, DisplayName("Longest tap")]
	public double LongestMs { get; init; } = 300;

	/// <summary>A press that lasts this long counts as held longer.</summary>
	[Duration, DisplayName("Held longer after")]
	public double HeldMs { get; init; } = 300;

	/// <summary>A second press within this time after the first one makes it pressed twice.</summary>
	[Duration, DisplayName("Time for the second press")]
	public double SecondPressMs { get; init; } = 300;

	/// <summary>How long a tap is sent. It is over when it is known, so it can't be sent for as long as it was.</summary>
	[Duration, DisplayName("Pulse")]
	public double PulseMs { get; init; } = 50;
}