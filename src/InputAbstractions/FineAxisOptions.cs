namespace SharpSticks.InputAbstractions;

/// <summary>
/// Splits one axis value across two output axes so the game keeps full HID
/// integer resolution when a precision curve has shrunk the output. A curve
/// that maps the whole stick onto ±1 % of an axis leaves only about ±164 of
/// the 32767 vJoy steps; the fine axis carries the same value scaled up by
/// <c>1 / FineAxisScale</c> instead, so the full integer range covers it again.
/// <para>
/// The split is gated by the output the stick can currently reach: every frame
/// <see cref="Modifier"/> is probed at both full deflections (side-effect free)
/// and the fine axis is only used while that reachable range fits within
/// <see cref="FineAxisScale"/>. An unzoomed normal curve therefore never
/// touches the fine axis, however small the current value is; without a
/// <see cref="Modifier"/> there is nothing that could shrink, so the value alone
/// decides.
/// </para>
/// <list type="bullet">
/// <item>gate open and <c>|value| ≤ FineAxisScale</c>: <see cref="FineAxis"/> = <c>value / FineAxisScale</c>, <see cref="CoarseAxis"/> rests at center.</item>
/// <item>otherwise: <see cref="CoarseAxis"/> = <c>value</c>, <see cref="FineAxis"/> rests at center.</item>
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
	/// scale. Also the reachable output range below which the fine axis takes
	/// over, so choose it a little above the precision curve's <c>Max</c>: with a
	/// 1 % precision curve, 2 % switches shortly before the lever is fully
	/// pulled and still maps the stick onto half of the fine axis. (0, 1].
	/// </summary>
	public required double FineAxisScale { get; init; }

	/// <summary>
	/// Fraction applied to both switch-over points to keep a value or a lever
	/// hovering at a boundary from flipping axes every frame: the fine axis is
	/// re-entered only below <c>FineAxisScale · (1 − Hysteresis)</c>, and the
	/// gate is released only once the reachable range exceeds
	/// <c>FineAxisScale · (1 + Hysteresis)</c>. [0, 1).
	/// </summary>
	public double Hysteresis { get; init; } = 0.1;

	/// <summary>
	/// Applied to the scaled input once per frame before the split — typically
	/// the blended precision curve whose small outputs this feature exists for.
	/// Its reachable range is probed at inputs ±1, the normalized full
	/// deflections.
	/// </summary>
	public IAxisModifier? Modifier { get; init; }

	public double Scale { get; init; } = RouteAxisOptions.DefaultScale;
	public double Offset { get; init; }

	/// <inheritdoc cref="RouteAxisOptions.Invert"/>
	public bool Invert { get; init; }
}
