namespace SharpSticks.InputAbstractions;

/// <summary>
/// Splits one axis value across two output axes so the game keeps full HID
/// integer resolution when a precision curve has shrunk the output. A curve
/// that maps the whole stick onto ±1 % of an axis leaves only about ±164 of
/// the 32767 vJoy steps; the fine axis carries the same value scaled up by
/// <c>1 / FineAxisScale</c> instead, so far more integer steps cover it.
/// <para>
/// Two conditions, both with hysteresis:
/// </para>
/// <list type="bullet">
/// <item><b>Gate</b> — the fine axis is eligible only while the largest
/// reading across <see cref="SwitchAxes"/> is at or above
/// <see cref="SwitchThreshold"/>, i.e. while the zoom lever is pulled far
/// enough. An unzoomed stick therefore never touches the fine axis, however
/// small the current value is. Without switch axes the gate is always open.</item>
/// <item><b>Switch</b> — while eligible and <c>|value| ≤ FineAxisScale</c>:
/// <see cref="FineAxis"/> = <c>value / FineAxisScale</c>, <see cref="CoarseAxis"/>
/// rests at center. Otherwise <see cref="CoarseAxis"/> = <c>value</c> and
/// <see cref="FineAxis"/> rests at center.</item>
/// </list>
/// Bind both axes to the same in-game action and give the fine binding an
/// output scale (saturation) of exactly <see cref="FineAxisScale"/>, linear
/// and without a deadzone. Both encodings then mean the same in-game value, so
/// the hand-off is continuous whether the game sums its bindings or takes the
/// larger magnitude — only one of the two axes is ever off-center.
/// </summary>
public sealed record FineAxisOptions
{
	public required OutputAxisBinding CoarseAxis { get; init; }
	public required OutputAxisBinding FineAxis { get; init; }

	/// <summary>
	/// Fraction of the coarse axis' full deflection that a full deflection of
	/// the fine axis moves the game by; must match the fine binding's in-game
	/// scale. Also the value magnitude up to which the fine axis carries the
	/// value once the gate is open. (0, 1].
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
	/// Tiny deadzone for the zoomed-in state: while the fine axis is active, a
	/// fine-axis output below this fraction of its range is emitted as exact
	/// center, so stick jitter and rounding cannot keep a barely non-zero rate
	/// alive at high zoom. 0.02 on a 5 % fine axis is 0.1 % of the coarse axis.
	/// [0, 1); 0 disables.
	/// </summary>
	public double FineDeadzone { get; init; }

	/// <summary>
	/// Fraction applied to both switch-over points to keep a value or a lever
	/// hovering at a boundary from flipping axes every frame: the fine axis is
	/// re-entered only below <c>FineAxisScale · (1 − Hysteresis)</c>, and the
	/// gate is released only below <c>SwitchThreshold · (1 − Hysteresis)</c>.
	/// [0, 1).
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
