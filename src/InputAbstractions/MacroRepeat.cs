namespace SharpSticks.InputAbstractions;

/// <summary>How often the steps of a press run.</summary>
public enum MacroRepeatKind
{
	/// <summary>One time for each press.</summary>
	Once,

	/// <summary><see cref="MacroRepeat.Count"/> times for each press.</summary>
	Count,

	/// <summary>Again and again until the button is let go. One that has begun is finished.</summary>
	WhileHeld,

	/// <summary>Again and again until the button is pressed a second time. One that has begun is finished.</summary>
	UntilPressedAgain,
}

/// <summary>
/// Whether a macro does its steps again, such as <c>MacroRepeat.WhileHeld()</c>. Only those of the press. Those of the release run once, when the
/// repeating is over.
/// </summary>
/// <remarks>
/// <para>In a chain (<see cref="Macros.WaitForNextPress"/>), the part that a press runs is repeated, not the whole chain.</para>
/// <para>
/// With <see cref="MacroReentry.CancelAndRestart"/>, the button ends the repeating at once, in the middle of the steps, and with all others after
/// the last step. A change of the mode or a pause always ends it at once.
/// </para>
/// </remarks>
public sealed record MacroRepeat
{
	/// <summary>What every macro does that says nothing else.</summary>
	public static readonly MacroRepeat Once = new();

	public MacroRepeatKind Kind { get; init; }

	/// <summary>Only for <see cref="MacroRepeatKind.Count"/>: how often in all, so 1 is once.</summary>
	public int Count { get; init; } = 1;

	/// <summary>Named times that count here. Null: those of the mode, the profile or this PC.</summary>
	public MacroTimes? Follows { get; init; }

	/// <summary>The pause from the last step to the first one, only here. There is always at least one frame in between.</summary>
	[Duration, InPlaceOf(nameof(Follows), nameof(MacroTimes.PauseMs))]
	public double? PauseMs { get; init; }

	/// <param name="count">How often in all.</param>
	/// <param name="pause">Null: <see cref="MacroTimes.PauseMs"/>.</param>
	public static MacroRepeat Times(int count, TimeSpan? pause = null) =>
		new() { Kind = MacroRepeatKind.Count, Count = count, PauseMs = pause?.TotalMilliseconds };

	/// <inheritdoc cref="MacroRepeatKind.WhileHeld"/>
	/// <param name="pause">Null: <see cref="MacroTimes.PauseMs"/>.</param>
	public static MacroRepeat WhileHeld(TimeSpan? pause = null) => new() { Kind = MacroRepeatKind.WhileHeld, PauseMs = pause?.TotalMilliseconds };

	/// <inheritdoc cref="MacroRepeatKind.UntilPressedAgain"/>
	/// <param name="pause">Null: <see cref="MacroTimes.PauseMs"/>.</param>
	public static MacroRepeat UntilPressedAgain(TimeSpan? pause = null) =>
		new() { Kind = MacroRepeatKind.UntilPressedAgain, PauseMs = pause?.TotalMilliseconds };
}