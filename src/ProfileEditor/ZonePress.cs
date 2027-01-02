using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Whether a zone presses its output now. A tap begins when the axis gets to where the zone does something, and is over after
/// its time, wherever the axis is then. The running profile only says whether any of the zones of a route presses. Where that
/// doesn't tell which one, the tap is followed here, as the runtime does it.
/// </summary>
public sealed class ZonePress
{
	/// <summary>A tap can be too short to see.</summary>
	private static readonly TimeSpan ShowFor = TimeSpan.FromMilliseconds(200);

	private readonly ZoneSides _Sides = new();
	private (ZoneDto Zone, bool IsLive)? _Known;
	private bool _WasThere;
	private long? _TappedAt;
	private long? _ShownAt;

	/// <summary>What counts for a zone that says nothing itself.</summary>
	private static double UsualOf(ZoneDto zone, Workspace? work) => work is null ? SettingFields.Tap.Usual!.Value
		: SharedSettingLevels.Number(work, SharedValue.Of(SharedSettingTypes.Zones, "pulseMs") with { Mode = work.Layer.Id, Named = zone.Settings });

	/// <param name="route">The route of the zone.</param>
	/// <param name="zone">The zone.</param>
	/// <param name="value">Where the axis is, see <see cref="LiveZones"/>.</param>
	/// <param name="sample">The values of the route. Null if the axis is only simulated.</param>
	/// <param name="values">Knows the time, and which state of the profile the values are from.</param>
	/// <param name="again">When to ask again without a new value. Null if nothing changes by itself.</param>
	public bool Read(ZonesRouteDto route, ZoneDto zone, double value, LiveSample? sample, LiveValues? values, out TimeSpan? again)
	{
		again = null;
		_Sides.Follow(sample is not null);
		var isThere = _Sides.Counts(zone.Id, zone.From, zone.Min, LiveZones.IsInside(zone, value), value, Counts(route, zone, value, sample, values)) != (zone.Inverted ?? false);
		if (!ZoneHow.IsTap(zone))
		{
			return isThere;
		}

		if (values is null)
		{
			return false;
		}

		// While the mode doesn't use the route, the zone waits as if the axis wasn't there. It taps when the mode comes back.
		isThere &= sample is not { Active: false };
		if (_Known != (zone, sample is not null))
		{
			// Another edge or another source of the value moves no axis.
			_Known = (zone, sample is not null);
			(_WasThere, _TappedAt, _ShownAt) = (isThere, null, null);
		}

		var clock = values.Clock;
		var length = TimeSpan.FromMilliseconds(zone.PulseMs ?? UsualOf(zone, values.Work));
		var left = Left(_TappedAt, length);
		if (isThere && !_WasThere && left <= TimeSpan.Zero)
		{
			(_TappedAt, left) = (clock.GetTimestamp(), length);
		}

		_WasThere = isThere;
		var isPressed = Reported() ?? left > TimeSpan.Zero;
		if (isPressed)
		{
			_ShownAt ??= clock.GetTimestamp();
		}

		var toShow = Left(_ShownAt, ShowFor);
		if (!isPressed && toShow <= TimeSpan.Zero)
		{
			_ShownAt = null;
			return false;
		}

		// What the profile says can end a tap before its time is over here, so this never waits for all of a long one.
		var next = toShow > TimeSpan.Zero ? toShow : left;
		again = next > TimeSpan.Zero ? next < ShowFor ? next : ShowFor : null;
		return true;

		TimeSpan Left(long? since, TimeSpan time) => since is { } start ? time - clock.GetElapsedTime(start) : TimeSpan.Zero;

		bool? Reported() => Says(route, zone, value, sample, values);
	}

	/// <summary>Whether a zone that only counts from one side counts while the axis is in it, as the running profile says it.</summary>
	/// <returns>Null if that says nothing of it. Of a zone that taps, it only says when the tap is.</returns>
	internal static bool? Counts(ZonesRouteDto route, ZoneDto zone, double value, LiveSample? sample, LiveValues? values) =>
		zone is { From: not null, Target: not null } && !ZoneHow.IsTap(zone) && Says(route, zone, value, sample, values) is { } isPressed ? isPressed != (zone.Inverted ?? false) : null;

	// Null if the profile doesn't say it of this zone.
	private static bool? Says(ZonesRouteDto route, ZoneDto zone, double value, LiveSample? sample, LiveValues? values)
	{
		if (sample is not { Output: { } output } || values?.Work is not { } work || LivePreview.For(work, route, values) is not null)
		{
			return null;
		}

		if (output == 0.0)
		{
			return false;
		}

		var isOnlyOne = true;
		foreach (var other in route.Zones)
		{
			if (other.Target is not null && other.Id != zone.Id)
			{
				isOnlyOne &= !ZoneHow.IsTap(other) && !LiveZones.IsActive(other, value);
			}
		}

		return isOnlyOne ? true : null;
	}
}
