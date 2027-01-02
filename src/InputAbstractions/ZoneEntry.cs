namespace SharpSticks.InputAbstractions;

/// <summary>
/// From which side an axis has to come into a zone for it to count. An axis that is in it already at the start, or when its device comes back, has
/// come from nowhere, so it has to leave first.
/// </summary>
public enum ZoneEntry
{
	Any,

	/// <summary>Only when the axis comes from below the zone.</summary>
	FromBelow,

	/// <summary>Only when the axis comes from above the zone.</summary>
	FromAbove,
}

/// <summary>On which side of a zone an axis was last. For one with a <see cref="ZoneEntry"/>.</summary>
internal struct ZoneSide
{
	/// <summary>-1 below, 1 above. 0 as long as nobody knows.</summary>
	private sbyte _Side;

	/// <summary>Nobody knows anymore.</summary>
	public void Forget() => _Side = 0;

	/// <param name="value">Where the axis is, outside of the zone.</param>
	/// <param name="low">The lower edge.</param>
	/// <param name="high">The upper edge.</param>
	/// <param name="lowMargin">So far past an edge it has really left. Otherwise one that trembles at the far edge would come in from there.</param>
	/// <param name="highMargin">The same for the upper edge.</param>
	public void Leave(double value, double low, double high, double lowMargin, double highMargin)
	{
		// Before the first time, every place outside says something.
		if (_Side == 0 ? value < low : value < low - lowMargin)
		{
			_Side = -1;
		}
		else if (_Side == 0 ? value >= high : value > high + highMargin)
		{
			_Side = 1;
		}
	}

	public readonly bool Allows(ZoneEntry entry) => entry switch
	{
		ZoneEntry.FromBelow => _Side < 0,
		ZoneEntry.FromAbove => _Side > 0,
		_ => true,
	};

	/// <summary>How far past an edge an axis can really get: half the way to its end. At the end itself there is nothing to leave.</summary>
	public static double MostMargin(double toEnd) => toEnd > 0.0 ? toEnd / 2.0 : double.PositiveInfinity;
}
