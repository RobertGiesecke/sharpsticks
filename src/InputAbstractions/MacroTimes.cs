using System.ComponentModel;

namespace SharpSticks.InputAbstractions;

/// <summary>The times that all macros have in common.</summary>
[DeriveConfig("macroTimes"), DisplayName("Macros")]
public sealed record MacroTimes : SharedSettings<MacroTimes>
{
	/// <summary>How long a macro that repeats waits before it starts again.</summary>
	[Duration, DisplayName("Pause between repeats")]
	public double PauseMs { get; init; } = 100;

	/// <summary>How long a step that presses and lets go holds a key or a button.</summary>
	[Duration, DisplayName("Hold a key for")]
	public double HeldMs { get; init; } = 15;
}