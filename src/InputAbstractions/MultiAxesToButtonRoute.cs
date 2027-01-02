namespace SharpSticks.InputAbstractions;

public sealed record MultiAxesToButtonRoute : ICombinedRoute, IConfigurableRoute
{
	public required ImmutableArray<AxisBinding> Sources { get; init; }

	public required ButtonTarget Target { get; init; }
	public required double Min { get; init; }
	public required double Max { get; init; }
	/// <summary>
	/// If <c>true</c> the zone is <c>[Min, Max]</c>; otherwise <c>[Min, Max)</c>.
	/// Defaults to <c>true</c> — single-range API uses closed bounds, while
	/// the even-split helper sets this to <c>false</c> on all but the last zone.
	/// </summary>
	public bool IncludeMax { get; init; } = true;

	public AxisZoneTriggerMode Mode { get; init; } = AxisZoneTriggerMode.Hold;

	/// <summary>Only used when <see cref="Mode"/> is <see cref="AxisZoneTriggerMode.Pulse"/>. Null: that of the <see cref="Settings"/>.</summary>
	public TimeSpan? PulseDuration { get; init; }

	/// <inheritdoc cref="ZoneEntry"/>
	public ZoneEntry Entry { get; init; }

	/// <summary>Named settings that count here. Null: those of the mode, the profile or this PC.</summary>
	public ZoneSettings? Settings { get; init; }

	/// <summary>Assert while an axis is <em>outside</em> the zone instead of inside.</summary>
	public bool Inverted { get; init; }

	public IEnumerable<IRoute> GetRoutes()
	{
		return Sources.Select(s => new AxisZoneRoute
		{
			Source = s,
			Target = Target,
			Min = Min,
			Max = Max,
			IncludeMax = IncludeMax,
			Mode = Mode,
			PulseDuration = PulseDuration,
			Inverted = Inverted,
			Entry = Entry,
			Settings = Settings,
		});
	}
}