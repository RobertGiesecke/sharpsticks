namespace SharpSticks.InputAbstractions;

/// <summary>What a button has to do so that a <see cref="PressState"/> counts it.</summary>
public enum PressKind
{
	/// <summary>Let go again within the time. It is known only then, so it is on for a moment, see <see cref="PressState.PulseMs"/>.</summary>
	Tapped,

	/// <summary>Held for the time. On from then until it is let go.</summary>
	HeldFor,

	/// <summary>Pressed a second time within the time, from press to press. On while the second press is held.</summary>
	PressedTwice,

	/// <summary>
	/// Tapped, and no second press followed within the time from the press on. So it comes later than a tap. On for a moment, as a tap is.
	/// How long the tap itself may last is not the time here, but <see cref="TapTimes.LongestMs"/>.
	/// </summary>
	PressedOnce,

	/// <summary>On while it is held. A tap also switches it: after one it stays on, until the next time that the button is let go.</summary>
	ToggledOrHeld,

	/// <summary>
	/// Pressed while something else is on, see <see cref="PressState.While"/>. That only decides at the press. Then it is on until the button is
	/// let go, whatever the other one does. A press without it counts for nothing, also if it comes on later.
	/// </summary>
	PressedWhile,
}

/// <summary>
/// A button that counts another one in a certain way, such as only when it is tapped. Make one with <see cref="PressExtensions.Tapped"/>,
/// <see cref="PressExtensions.HeldFor"/>, <see cref="PressExtensions.PressedTwice"/>, <see cref="PressExtensions.PressedOnce"/>,
/// <see cref="PressExtensions.ToggledOrHeld"/> or <see cref="PressExtensions.PressedWhile"/>. For one that each press switches, there is <see cref="StateExtensions.Toggled"/>.
/// </summary>
/// <remarks>
/// <para>
/// It changes nothing for others that read the same button. With the usual times, each press is either tapped or held longer, and a tap is
/// either pressed once or one of two presses, never both and never neither. With other times there can be a gap or an overlap. If the button changes just as the time ends, it still was within the time.
/// </para>
/// <para>
/// Layers don't matter to it: a press that began in one layer goes on in the next, and whatever uses it there gets it.
/// </para>
/// <para>
/// A press that hasn't counted yet is forgotten when the setup pauses, and when the device goes away. Nothing comes of it later. A button that is held
/// already at the start, after a pause or when its device comes back is no press. What is on because the button is held is on again after
/// a pause if the button still is, but not after its device was away. What <see cref="PressKind.ToggledOrHeld"/> has switched on stays on through both.
/// </para>
/// <para>
/// When a changed setup takes the place of this one in the same process, a press that is going on goes on there.
/// </para>
/// <para>
/// A press keeps the times that counted when it began, also if the layer or the setup that it ends in has others.
/// </para>
/// </remarks>
public sealed record PressState : IButtonSource
{
	public required IButtonSource Button { get; init; }
	public required PressKind Kind { get; init; }

	/// <summary>The times to use. Null: those of the layer, the setup or the PC, and otherwise the usual ones.</summary>
	public TapTimes? Times { get; init; }

	/// <summary>The time that decides, only for this one and from the press on. At least 1. Null: as <see cref="Times"/> says, see <see cref="TimeOf"/>.</summary>
	public double? Ms { get; init; }

	/// <summary>
	/// How long it is on, only for <see cref="PressKind.Tapped"/> and <see cref="PressKind.PressedOnce"/>. At least 1. Null: as <see cref="Times"/> says.
	/// If the next tap comes before that is over, it follows after a break of the same length, so that a game sees both. No more than one waits.
	/// </summary>
	public double? PulseMs { get; init; }

	/// <summary>
	/// What has to be on at the press, only for <see cref="PressKind.PressedWhile"/>: a button, a layer, a comparison or a combination. If both change in
	/// the same frame, it counts as it is after that. One whose device is away counts as off.
	/// </summary>
	public IButtonSource? While { get; init; }

	/// <summary>Whether it is only on for a moment, so that <see cref="PulseMs"/> counts.</summary>
	public static bool IsPulse(PressKind kind) => kind is PressKind.Tapped or PressKind.PressedOnce;

	/// <summary>Which of the shared times <see cref="Ms"/> stands in for.</summary>
	public static double TimeOf(PressKind kind, TapTimes times) => kind switch
	{
		PressKind.HeldFor => times.HeldMs,
		PressKind.PressedTwice or PressKind.PressedOnce => times.SecondPressMs,
		_ => times.LongestMs,
	};

	public void FillDevices(ICollection<int> deviceIds)
	{
		Button.FillDevices(deviceIds);
		While?.FillDevices(deviceIds);
	}
}

/// <summary>
/// The ways to press a button. They work with everything that is a button, such as a direction of a hat, a key, a zone or a combination:
/// <code>
/// trigger.Tapped().RouteTo(...);
/// trigger.HeldFor(500).RouteTo(...);
/// Keyboard.Key(NamedKey.F9).PressedTwice().UseLayer(landing);
/// </code>
/// </summary>
public static class PressExtensions
{
	/// <summary>Pressed for a moment when the button was let go again within the time. See <see cref="PressKind.Tapped"/>.</summary>
	/// <param name="button">Any button.</param>
	/// <param name="ms">See <see cref="PressState.Ms"/>.</param>
	/// <param name="pulseMs">See <see cref="PressState.PulseMs"/>.</param>
	/// <param name="times">See <see cref="PressState.Times"/>.</param>
	public static PressState Tapped(this IButtonSource button, double? ms = null, double? pulseMs = null, TapTimes? times = null) =>
		new() { Button = button, Kind = PressKind.Tapped, Ms = ms, PulseMs = pulseMs, Times = times };

	/// <summary>Pressed from when the button has been held for the time until it is let go. See <see cref="PressKind.HeldFor"/>.</summary>
	/// <param name="button">Any button.</param>
	/// <param name="ms">See <see cref="PressState.Ms"/>.</param>
	/// <param name="times">See <see cref="PressState.Times"/>.</param>
	public static PressState HeldFor(this IButtonSource button, double? ms = null, TapTimes? times = null) =>
		new() { Button = button, Kind = PressKind.HeldFor, Ms = ms, Times = times };

	/// <summary>Pressed while the second of two quick presses is held. See <see cref="PressKind.PressedTwice"/>.</summary>
	/// <inheritdoc cref="HeldFor"/>
	public static PressState PressedTwice(this IButtonSource button, double? ms = null, TapTimes? times = null) =>
		new() { Button = button, Kind = PressKind.PressedTwice, Ms = ms, Times = times };

	/// <summary>Pressed for a moment when the button was tapped and no second press followed. It waits for that, so it comes late by the time. See <see cref="PressKind.PressedOnce"/>.</summary>
	/// <inheritdoc cref="Tapped"/>
	public static PressState PressedOnce(this IButtonSource button, double? ms = null, double? pulseMs = null, TapTimes? times = null) =>
		new() { Button = button, Kind = PressKind.PressedOnce, Ms = ms, PulseMs = pulseMs, Times = times };

	/// <summary>Pressed while the button is, and a tap switches it on until the next one. See <see cref="PressKind.ToggledOrHeld"/>.</summary>
	/// <inheritdoc cref="HeldFor"/>
	public static PressState ToggledOrHeld(this IButtonSource button, double? ms = null, TapTimes? times = null) =>
		new() { Button = button, Kind = PressKind.ToggledOrHeld, Ms = ms, Times = times };

	/// <summary>
	/// Pressed while the button is, if the condition was on when it was pressed. For a button with Shift:
	/// <code>
	/// trigger.PressedWhile(shift).RouteTo(...);
	/// trigger.PressedWhile(!shift).RouteTo(...);
	/// </code>
	/// Letting go of Shift first doesn't let go of the output, and pressing it later doesn't press anything. In <c>trigger &amp; shift</c>, both count all the time.
	/// See <see cref="PressKind.PressedWhile"/>.
	/// </summary>
	/// <param name="button">Any button.</param>
	/// <param name="condition">See <see cref="PressState.While"/>.</param>
	public static PressState PressedWhile(this IButtonSource button, IButtonSource condition) =>
		new() { Button = button, Kind = PressKind.PressedWhile, While = condition };
}
