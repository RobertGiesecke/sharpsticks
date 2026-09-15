namespace SharpSticks.InputAbstractions;

/// <summary>
/// Splits one axis value across two output axes so the game keeps full HID
/// integer resolution near center. A precision curve that maps the whole stick
/// onto ±1 % of an axis leaves only about ±164 of the 32767 vJoy steps; the
/// fine axis carries the same value scaled up by <c>1 / FineAxisScale</c>
/// instead, so the full integer range covers it again.
/// <list type="bullet">
/// <item><c>|value| ≤ FineAxisScale</c>: <see cref="FineAxis"/> = <c>value / FineAxisScale</c>, <see cref="CoarseAxis"/> rests at center.</item>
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
	/// scale. Also the value magnitude below which the fine axis takes over.
	/// (0, 1].
	/// </summary>
	public required double FineAxisScale { get; init; }

	/// <summary>
	/// Fraction of <see cref="FineAxisScale"/> the magnitude must drop below
	/// before the fine axis takes over again after the coarse axis was active
	/// (leaving happens at <see cref="FineAxisScale"/> itself). Keeps a value
	/// hovering at the boundary from flipping axes every frame. [0, 1).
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
