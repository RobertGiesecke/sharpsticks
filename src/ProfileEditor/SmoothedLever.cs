namespace SharpSticks.ProfileEditor;

/// <summary>
/// The lever of a blend after "Smooth lever", worked out as the library does it. The running profile only reports how much of
/// the precision side applies, and a curve that is flat somewhere doesn't say from which lever that comes.
/// </summary>
public sealed class SmoothedLever(TimeProvider clock)
{
	// Far less than a pixel of the graph.
	private const double Visible = 0.0005;

	private double _Raw = double.NaN;
	private double _Value = double.NaN;
	private long _MovedAt;

	/// <summary>It hasn't arrived yet, so it is elsewhere a moment later.</summary>
	public bool IsMoving => Math.Abs(_Value - _Raw) > 0.0;

	/// <summary>The lever is there from now on. Until now it was where it was the last time.</summary>
	/// <param name="raw">What the blend reads from it. NaN if that isn't known.</param>
	/// <param name="smoothingMs">After this time about a third of the way is left.</param>
	/// <returns>Where it counts as being now.</returns>
	public double Move(double raw, double smoothingMs)
	{
		var now = clock.GetTimestamp();
		var value = smoothingMs > 0.0 ? _Raw + (_Value - _Raw) * Math.Exp(-clock.GetElapsedTime(_MovedAt, now).TotalMilliseconds / smoothingMs) : raw;
		(_Raw, _MovedAt) = (raw, now);
		// Also from and to a place that isn't known: there is no way between the two.
		return _Value = Math.Abs(value - raw) >= Visible ? value : raw;
	}
}