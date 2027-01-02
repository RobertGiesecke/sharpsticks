namespace SharpSticks.InputAbstractions;

/// <summary>
/// A button that is pressed while an axis is between two positions. Make one with
/// <see cref="StateExtensions.InZone(IAxisSource, double, double, double?, ZoneEntry, ZoneSettings?)"/>. Entering the zone is the press, leaving it the release.
/// </summary>
/// <remarks>While the axis is unavailable, the button is too, inverted or not.</remarks>
public sealed record AxisZoneState : IButtonSource
{
	/// <summary>The <see cref="Margin"/> where nobody has set one.</summary>
	public const double DefaultMargin = 0.02;

	/// <summary>The edges are positions in the range that this source reads.</summary>
	public required IAxisSource Axis { get; init; }

	/// <summary>The lower edge, which belongs to the zone.</summary>
	public required double Min { get; init; }

	/// <summary>The upper edge, which belongs to the zone.</summary>
	public required double Max { get; init; }

	/// <summary>
	/// How far outside the axis has to be before the button lets go, so that it doesn't flicker at an edge. In the unit of <see cref="Min"/> and
	/// <see cref="Max"/>, and at most half the way to the end of the axis. Null: that of the <see cref="Settings"/>, which is a part of the whole travel.
	/// </summary>
	[InPlaceOf(nameof(Settings), nameof(ZoneSettings.Margin))]
	public double? Margin { get; init; }

	/// <summary>Named settings that count here. Null: those of the mode, the profile or this PC.</summary>
	public ZoneSettings? Settings { get; init; }

	/// <summary>Pressed outside of the zone instead. With an <see cref="Entry"/>, also in the zone if the axis has come from the other side.</summary>
	public bool Inverted { get; init; }

	/// <inheritdoc cref="ZoneEntry"/>
	public ZoneEntry Entry { get; init; }

	public void FillDevices(ICollection<int> deviceIds) => Axis.FillDevices(deviceIds);
}

/// <summary>
/// A button that each press of another one switches on or off. Make one with <see cref="StateExtensions.Toggled"/>.
/// </summary>
/// <remarks>
/// It starts off. A button that is held already when the profile starts, or when its device comes back, is no
/// press. It stays as it is while the device is away.
/// </remarks>
public sealed record ToggleState : IButtonSource
{
	public required IButtonSource Button { get; init; }

	/// <summary>Pressed while it is switched off, so also until the first press.</summary>
	public bool Inverted { get; init; }

	public void FillDevices(ICollection<int> deviceIds) => Button.FillDevices(deviceIds);
}

/// <summary>
/// A button that is pressed while another one isn't. Make one with <see cref="StateExtensions.Inverted"/>.
/// </summary>
/// <remarks>While the other one is unavailable, this one is too, and so isn't pressed.</remarks>
public sealed record InvertedButton : IButtonSource
{
	public required IButtonSource Button { get; init; }

	public void FillDevices(ICollection<int> deviceIds) => Button.FillDevices(deviceIds);
}

/// <summary>
/// Buttons that are made from other inputs. They work wherever a button does, also in each other:
/// <code>
/// throttle.BindAxis(Axis.Z).InZone(0.9, 1).UseLayer(boost);
/// stick.BindButton(5).Toggled().Inverted().UseLayer(landing);
/// ProcessEvents.For("Game.exe").Focused.Inverted().RouteTo(...);
/// </code>
/// </summary>
public static class StateExtensions
{
	/// <summary>Pressed while the axis is from <paramref name="min"/> to <paramref name="max"/>.</summary>
	/// <param name="axis">The axis, with the range that it reads.</param>
	/// <param name="min">The lower edge.</param>
	/// <param name="max">The upper edge.</param>
	/// <param name="margin">See <see cref="AxisZoneState.Margin"/>.</param>
	/// <param name="entry">From which side it has to come.</param>
	/// <param name="settings">See <see cref="AxisZoneState.Settings"/>.</param>
	public static AxisZoneState InZone(this IAxisSource axis, double min, double max, double? margin = null, ZoneEntry entry = ZoneEntry.Any, ZoneSettings? settings = null) =>
		new() { Axis = axis, Min = min, Max = max, Margin = margin, Entry = entry, Settings = settings };

	/// <summary>The same with only a margin. Extensions that were built before there was more to say call this one.</summary>
	[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
	public static AxisZoneState InZone(this IAxisSource axis, double min, double max, double margin) => axis.InZone(min, max, (double?)margin);

	/// <summary>Pressed while the value is from <paramref name="min"/> to <paramref name="max"/>, in its own unit. Both belong to the zone.</summary>
	/// <remarks>It lets go a little outside, see <see cref="ComparedState.ValueMargin"/>. Whole numbers need no such margin.</remarks>
	/// <param name="value">The value.</param>
	/// <param name="min">The lowest number of the zone.</param>
	/// <param name="max">The highest one. For a single whole number the same.</param>
	public static RangeState InZone(this IComputedValueSource value, double min, double max) => new()
	{
		Value = value, Lower = new() { Number = min, IsIncluded = true }, Upper = new() { Number = max, IsIncluded = true }, IsZone = true,
	};

	/// <summary>
	/// Several zones of the same width side by side. Whole numbers are shared out: if that doesn't come out even, the first zones get one more.
	/// </summary>
	/// <param name="value">The value.</param>
	/// <param name="count">How many. Not more than there are whole numbers.</param>
	/// <param name="from">Where the first one starts. Without it, at the lowest number that the value usually has.</param>
	/// <param name="to">Where the last one ends.</param>
	/// <returns>From the lowest to the highest.</returns>
	public static ImmutableArray<RangeState> InEqualZones(this IComputedValueSource value, int count, double? from = null, double? to = null)
	{
		var start = from ?? value.UsualRange?.From ?? throw new ArgumentException("Nobody knows where this value usually is. Say where the zones start.", nameof(from));
		var end = to ?? value.UsualRange?.To ?? throw new ArgumentException("Nobody knows where this value usually is. Say where the zones end.", nameof(to));
		return [..ValueZones.Share(start, end, count, value.IsWhole).Select(zone => value.InZone(zone.From, zone.To))];
	}

	/// <summary>
	/// Several zones of the same width side by side, such as one for each step of a lever. Each is a state of its own.
	/// </summary>
	/// <param name="axis">The axis, with the range that it reads.</param>
	/// <param name="count">How many.</param>
	/// <param name="from">Where the first one starts. Without it, at the lowest value that the axis reads.</param>
	/// <param name="to">Where the last one ends.</param>
	/// <param name="margin">See <see cref="AxisZoneState.Margin"/>.</param>
	/// <returns>From the lowest to the highest.</returns>
	public static ImmutableArray<AxisZoneState> InEqualZones(this IAxisSource axis, int count, double? from = null, double to = 1.0, double? margin = null)
	{
		ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
		var start = from ?? AxisArithmetic.Lowest(axis);
		return [..Enumerable.Range(0, count).Select(index => axis.InZone(Edge(index), Edge(index + 1), margin))];

		double Edge(int index) => index == count ? to : start + (to - start) * index / count;
	}

	/// <summary>Each press switches it on or off.</summary>
	public static ToggleState Toggled(this IButtonSource button) => new() { Button = button };

	/// <summary>Pressed while <paramref name="source"/> isn't. Twice gives the source itself again.</summary>
	public static IButtonSource Inverted(this IButtonSource source) => source switch
	{
		// It stays the one with the name, in a profile and in messages.
		not InvertedButton when DeclaredNames.Find(source) is not null => new InvertedButton { Button = source },
		AxisZoneState zone when DeclaredNames.IsListed(zone) => (zone with { Inverted = !zone.Inverted }).ListedAsState(),
		AxisZoneState zone => zone with { Inverted = !zone.Inverted },
		ToggleState toggle => toggle with { Inverted = !toggle.Inverted },
		InvertedButton inverted => inverted.Button,
		CombinedState combined => combined with { Kind = CombinedState.Opposite(combined.Kind) },
		ComparedState compared => compared with { Sign = ComparedState.Opposite(compared.Sign) },
		_ => new InvertedButton { Button = source },
	};
}
