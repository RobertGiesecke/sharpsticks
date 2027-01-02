using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// From where an axis came into the zones that only count from one side, as far as the page has seen it. As in the library: an axis that was in the
/// zone from the first moment came from nowhere, so the zone doesn't count until the axis has left it and comes in again.
/// </summary>
internal sealed class ZoneSides
{
	private readonly Dictionary<string, ComesFrom> _CameFrom = [];
	private bool? _IsLive;

	/// <summary>Another source of the position moves no axis, so nothing that was seen before says anything about it.</summary>
	public void Follow(bool isLive)
	{
		if (_IsLive != isLive)
		{
			_IsLive = isLive;
			_CameFrom.Clear();
		}
	}

	/// <summary>Whether the axis is in a zone that counts now.</summary>
	/// <param name="id">Of the zone.</param>
	/// <param name="from">Its side. Null for both.</param>
	/// <param name="min">Its lower edge.</param>
	/// <param name="isInside">Whether the axis is between its edges.</param>
	/// <param name="value">Where the axis is.</param>
	/// <param name="said">What the running profile says of it, which knows better. Null if it says nothing.</param>
	public bool Counts(string id, ComesFrom? from, double min, bool isInside, double value, bool? said = null)
	{
		if (from is not { } side)
		{
			return isInside;
		}

		if (!isInside)
		{
			_CameFrom[id] = value < min ? ComesFrom.Below : ComesFrom.Above;
			return false;
		}

		return said ?? (_CameFrom.TryGetValue(id, out var came) && came == side);
	}

	/// <param name="said">See <see cref="Counts(string, ComesFrom?, double, bool, double, bool?)"/>.</param>
	public bool Counts(BarZone zone, double value, bool? said) => Counts(zone.Id, zone.From, zone.Min, zone.IsInside(value), value, said);
}
