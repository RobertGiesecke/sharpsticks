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
/// <item><b>Gate</b> — every frame <see cref="Modifier"/> is probed at both
/// full deflections (side-effect free) and the fine axis is eligible only while
/// that reachable output is at or below <see cref="SwitchReach"/>. An unzoomed
/// normal curve therefore never touches the fine axis, however small the
/// current value is. Without a <see cref="Modifier"/> nothing could shrink, so
/// the gate is always open.</item>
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
	/// Reachable output (the <see cref="Modifier"/> probed at inputs ±1) at or
	/// below which the fine axis becomes eligible. With a blend from a full
	/// normal curve to a 1 % precision curve, 0.1 opens the gate at about 91 %
	/// lever pull. Choose it well above <see cref="FineAxisScale"/> when small
	/// deflections at high zoom should already switch. (0, 1].
	/// </summary>
	public double SwitchReach { get; init; } = 0.1;

	/// <summary>
	/// Fraction applied to both switch-over points to keep a value or a lever
	/// hovering at a boundary from flipping axes every frame: the fine axis is
	/// re-entered only below <c>FineAxisScale · (1 − Hysteresis)</c>, and the
	/// gate is released only once the reachable output exceeds
	/// <c>SwitchReach · (1 + Hysteresis)</c>. [0, 1).
	/// </summary>
	public double Hysteresis { get; init; } = 0.1;

	/// <summary>
	/// Applied to the scaled input once per frame before the split — typically
	/// the blended precision curve whose small outputs this feature exists for.
	/// Its reachable output is probed at inputs ±1, the normalized full
	/// deflections.
	/// </summary>
	public IAxisModifier? Modifier { get; init; }

	public double Scale { get; init; } = RouteAxisOptions.DefaultScale;
	public double Offset { get; init; }

	/// <inheritdoc cref="RouteAxisOptions.Invert"/>
	public bool Invert { get; init; }
}
