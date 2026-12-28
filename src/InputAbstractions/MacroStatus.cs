namespace SharpSticks.InputAbstractions;

public enum MacroStatusKind
{
	Done,
	RunAgainNextFrame,
	WaitUntil,
}

/// <summary>
/// Return value of <see cref="IRuntimeMacroAction.Step"/>. A struct so action stepping
/// is allocation-free. <see cref="DeadlineTicks"/> is only meaningful when
/// <see cref="Kind"/> is <see cref="MacroStatusKind.WaitUntil"/>.
/// </summary>
public readonly record struct MacroStatus
{
	public MacroStatusKind Kind { get; }
	public long DeadlineTicks { get; }

	private MacroStatus(MacroStatusKind kind, long deadlineTicks)
	{
		Kind = kind;
		DeadlineTicks = deadlineTicks;
	}

	public static MacroStatus Done { get; } = new(MacroStatusKind.Done, 0);

	/// <summary>
	/// Calls the same step again in the next frame. That comes with the next input, or after the runtime's
	/// update interval (4 ms unless the profile sets another) if there is none.
	/// </summary>
	public static MacroStatus RunAgainNextFrame { get; } = new(MacroStatusKind.RunAgainNextFrame, 0);

	/// <summary>Finishes the step. The one after it runs at that time.</summary>
	public static MacroStatus WaitUntil(long deadlineTicks) => new(MacroStatusKind.WaitUntil, deadlineTicks);
}
