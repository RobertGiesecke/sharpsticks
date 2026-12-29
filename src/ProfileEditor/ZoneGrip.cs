namespace SharpSticks.ProfileEditor;

/// <summary>Where the square is that resizes the selected zone of a picture. It never covers another zone, so a click on that one selects it.</summary>
public static class ZoneGrip
{
	private const double Side = 9.0;
	private const double LeastSide = 4.0;

	/// <summary>How far from the corner it can be. Any further, it would not look like a part of the zone.</summary>
	private const int Farthest = 6;

	/// <summary>
	/// Outside of the lower right corner, or there would be nothing left of a small zone to move it by. If other zones are all
	/// around, it is in the corner of the zone itself, and smaller.
	/// </summary>
	/// <param name="zone">The selected zone, in pixels.</param>
	/// <param name="others">All other zones of the picture.</param>
	public static LabelRect Place(LabelRect zone, IReadOnlyCollection<LabelRect> others)
	{
		LabelRect? best = null;
		var least = double.MaxValue;
		for (var x = 0; x <= Farthest; x++)
		{
			for (var y = 0; y <= Farthest; y++)
			{
				var tried = new LabelRect(zone.Right + x, zone.Bottom + y, Side, Side);
				if (x * x + y * y < least && !others.Any(other => other.Overlaps(tried)))
				{
					(best, least) = (tried, x * x + y * y);
				}
			}
		}

		var side = Math.Clamp(Math.Min(zone.Width, zone.Height) / 2.0, LeastSide, Side);
		return best ?? new(zone.Right - side, zone.Bottom - side, side, side);
	}
}
