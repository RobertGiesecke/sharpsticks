namespace SharpSticks.InputAbstractions;

/// <summary>What a <see cref="FineAxisRoute"/> does with a value above <see cref="FineAxisOptions.FineAxisScale"/> while its gate is open.</summary>
public enum FineAxisOverflow
{
	/// <summary>
	/// The lever alone decides: while it is pulled only the fine axis moves, and it stops at its end. The coarse axis
	/// rests at center, and takes over at once when the lever is let go.
	/// </summary>
	StopAtEnd,

	/// <summary>The coarse axis takes over, also while the lever is pulled.</summary>
	CoarseTakesOver,
}

/// <summary>
/// Splits one axis value across two output axes so the game keeps full HID
/// integer resolution when a precision curve has shrunk the output. A curve
/// that maps the whole stick onto ±1 % of an axis leaves only about ±164 of
/// the 32767 vJoy steps; the fine axis carries the same value scaled up by
/// <c>1 / FineAxisScale</c> instead, so far more integer steps cover it.
/// <para>
/// Which axis carries the value, with hysteresis:
/// </para>
/// <list type="bullet">
/// <item><b>Gate</b> — the fine axis is eligible only while the largest
/// reading across <see cref="SwitchAxes"/> is at or above
/// <see cref="SwitchThreshold"/>, i.e. while the zoom lever is pulled far
/// enough. An unzoomed stick therefore never touches the fine axis, however
/// small the current value is. Without switch axes the gate is always open.</item>
/// <item><b>Switch</b> — with switch axes the gate alone decides: while it is
/// open, <see cref="FineAxis"/> = <c>value / FineAxisScale</c>, limited to
/// [-1, 1], and <see cref="CoarseAxis"/> rests at center. While it is closed,
/// <see cref="CoarseAxis"/> = <c>value</c> and <see cref="FineAxis"/> rests at
/// center. Without switch axes, or with
/// <see cref="FineAxisOverflow.CoarseTakesOver"/>, the fine axis also gives way
/// to the coarse one as soon as <c>|value| > FineAxisScale</c>.</item>
/// </list>
/// Bind both axes to the same in-game action and give the fine binding an
/// output scale (saturation) of exactly <see cref="FineAxisScale"/>, linear
/// and without a deadzone. Both encodings then mean the same in-game value for
/// everything within <see cref="FineAxisScale"/>, so the hand-off is continuous
/// there whether the game sums its bindings or takes the larger magnitude —
/// only one of the two axes is ever off-center. A larger value that the lever
/// hands over jumps: down to the end of the fine axis when the lever is pulled,
/// and to where the input is when it is let go.
/// </summary>
public sealed record FineAxisOptions
{
	public required OutputAxisBinding CoarseAxis { get; init; }
	public required OutputAxisBinding FineAxis { get; init; }

	/// <summary>
	/// Fraction of the coarse axis' full deflection that a full deflection of
	/// the fine axis moves the game by; must match the fine binding's in-game
	/// scale. Also the value magnitude at which the fine axis is at its end:
	/// what happens to larger ones is up to <see cref="Overflow"/>. (0, 1].
	/// </summary>
	public required double FineAxisScale { get; init; }

	/// <summary>
	/// Gate sources, read like <c>BlendedAxisCurve.ModifierAxes</c>: typically
	/// the same zoom levers, bound <see cref="AxisMode.Unsigned"/> so they read
	/// 0 at rest and 1 fully engaged; the largest reading counts. Empty means
	/// no gate — the value alone decides.
	/// </summary>
	public ImmutableArray<IAxisModifier> SwitchAxes { get; init; } = [];

	/// <summary>
	/// Reading of <see cref="SwitchAxes"/> at or above which the fine axis
	/// becomes eligible; released again below
	/// <c>SwitchThreshold · (1 − Hysteresis)</c>. (0, 1].
	/// </summary>
	public double SwitchThreshold { get; init; } = 0.9;

	/// <summary>
	/// What happens to a value above <see cref="FineAxisScale"/> while the gate is open. Ignored without
	/// <see cref="SwitchAxes"/>: the coarse axis then takes over whatever is set here, or it would never move.
	/// </summary>
	public FineAxisOverflow Overflow { get; init; } = DefaultOverflow;

	/// <summary>The default of <see cref="Overflow"/>. Profiles and their editor go by it too, so it is only decided here.</summary>
	public const FineAxisOverflow DefaultOverflow = FineAxisOverflow.StopAtEnd;

	/// <summary>
	/// Tiny deadzone for the zoomed-in state: while the fine axis is active, a
	/// fine-axis output below this fraction of its range is emitted as exact
	/// center, so stick jitter and rounding cannot keep a barely non-zero rate
	/// alive at high zoom. 0.02 on a 5 % fine axis is 0.1 % of the coarse axis.
	/// [0, 1); 0 disables.
	/// </summary>
	public double FineDeadzone { get; init; }

	/// <summary>
	/// Fraction applied to the switch-over points to keep a value or a lever
	/// hovering at a boundary from flipping axes every frame: the gate is
	/// released only below <c>SwitchThreshold · (1 − Hysteresis)</c>, and where
	/// the value decides too, the fine axis is re-entered only below
	/// <c>FineAxisScale · (1 − Hysteresis)</c>. [0, 1).
	/// </summary>
	public double Hysteresis { get; init; } = 0.1;

	/// <summary>
	/// Applied to the scaled input once per frame before the split — typically
	/// the blended precision curve whose small outputs this feature exists for.
	/// </summary>
	public IAxisModifier? Modifier { get; init; }

	public double Scale { get; init; } = RouteAxisOptions.DefaultScale;
	public double Offset { get; init; }

	/// <inheritdoc cref="RouteAxisOptions.Invert"/>
	public bool Invert { get; init; }
}
