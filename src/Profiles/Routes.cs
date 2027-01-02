using System.Text.Json;

namespace SharpSticks.Profiles;

[JsonPolymorphic(TypeDiscriminatorPropertyName = ProfileJson.Discriminator)]
[JsonDerivedType(typeof(ButtonRouteDto), "button")]
[JsonDerivedType(typeof(AxisRouteDto), "axis")]
[JsonDerivedType(typeof(ZonesRouteDto), "zones")]
[JsonDerivedType(typeof(AxisToMouseRouteDto), "axisToMouse")]
[JsonDerivedType(typeof(AxisToScrollRouteDto), "axisToScroll")]
[JsonDerivedType(typeof(MacroRouteDto), "macro")]
[JsonDerivedType(typeof(MergedAxisRouteDto), "mergedAxis")]
[JsonDerivedType(typeof(FineAxisRouteDto), "fineAxis")]
[JsonDerivedType(typeof(AbsoluteRelativeRouteDto), "absoluteRelative")]
[JsonDerivedType(typeof(SplitAxisRouteDto), "split")]
[JsonDerivedType(typeof(StepsRouteDto), StepsRouteDto.Kind)]
[JsonDerivedType(typeof(UnsupportedRouteDto), UnsupportedKind.Discriminator)]
public abstract record RouteDto
{
	public required string Id { get; init; }
	public required string Layer { get; init; }

	/// <summary>
	/// The inherited routes this one hides, by the ids of the routes or of single zones. Not set: the
	/// layer hides those of the same input, unless it says otherwise. Empty: hides nothing by its input.
	/// </summary>
	public ImmutableArray<string>? Replaces { get; init; }
}

/// <summary>
/// A route that is called like its output. All kinds had names of their own once: files from then still load, but only
/// a macro keeps its name.
/// </summary>
public abstract record NamelessRouteDto : RouteDto
{
	[JsonInclude, JsonPropertyName("name")]
	internal JsonElement? OldName
	{
		get => null;
		set { }
	}
}

public sealed record ButtonRouteDto : NamelessRouteDto
{
	public required ButtonSourceDto Source { get; init; }
	public required ButtonTargetDto Target { get; init; }
}

public sealed record AxisRouteDto : NamelessRouteDto
{
	public required AxisSourceDto Source { get; init; }
	public required AxisTargetDto Target { get; init; }
	public double? Scale { get; init; }
	public double? Offset { get; init; }
	public ModifierDto? Modifier { get; init; }
}

/// <summary>Presses something while an axis is within a range.</summary>
public sealed record ZonesRouteDto : NamelessRouteDto
{
	public required AxisSourceDto Source { get; init; }
	public required ImmutableArray<ZoneDto> Zones { get; init; }

	/// <summary>The zones that press something. Each is a route of its own in the runtime; the others are none.</summary>
	internal ImmutableArray<ZoneDto> Bound => [..Zones.OrEmpty().Where(static zone => zone.Target is not null)];
}

[SettingsOf(typeof(AxisZoneRoute))]
public sealed record ZoneDto
{
	public required string Id { get; init; }

	[AdvancedSetting]
	public string? Name { get; init; }

	public required double Min { get; init; }
	public required double Max { get; init; }

	/// <summary>What the zone presses. Null: nothing yet.</summary>
	public ButtonTargetDto? Target { get; init; }

	/// <summary>
	/// The id of the state (<see cref="ProfileDocument.Computed"/>) that has the same edges. The editor moves both together.
	/// <see cref="Min"/> and <see cref="Max"/> count all the same, also if there is no such state.
	/// </summary>
	public string? State { get; init; }

	public bool? IncludeMax { get; init; }

	/// <summary>Active outside the range instead of inside.</summary>
	public bool? Inverted { get; init; }

	/// <summary>Only when the axis comes into the zone from there. Null: from anywhere. Such a profile has <see cref="ProfileDocument.GapsFormatVersion"/>.</summary>
	[AdvancedSetting]
	public ComesFrom? From { get; init; }

	public AxisZoneTriggerMode? Mode { get; init; }
	public double? PulseMs { get; init; }

	/// <summary>The id of named settings of the type <see cref="SharedSettingTypes.Zones"/>.</summary>
	[AdvancedSetting]
	public string? Settings { get; init; }
}

public sealed record AxisToMouseRouteDto : NamelessRouteDto
{
	public required AxisSourceDto Source { get; init; }
	public required MouseDirection Direction { get; init; }

	/// <summary>Pixels per second at full deflection.</summary>
	public double? Sensitivity { get; init; }

	public ModifierDto? Modifier { get; init; }
}

public sealed record AxisToScrollRouteDto : NamelessRouteDto
{
	public required AxisSourceDto Source { get; init; }
	public required ScrollAxis Axis { get; init; }
	public MouseScrollUnit? Unit { get; init; }

	/// <summary>Notches per second at full deflection.</summary>
	public double? Sensitivity { get; init; }

	public ModifierDto? Modifier { get; init; }
}

public sealed record MacroRouteDto : RouteDto
{
	/// <summary>What the route is for, in the user's words. One of only spaces is none.</summary>
	public string? Name
	{
		get;
		init => field = string.IsNullOrWhiteSpace(value) ? null : value;
	}

	public required ButtonSourceDto Source { get; init; }
	public ImmutableArray<MacroActionDto>? OnPress { get; init; }
	public ImmutableArray<MacroActionDto>? OnRelease { get; init; }
	public MacroReentry? Reentry { get; init; }

	/// <summary>How often the steps for pressing run. Null: once.</summary>
	public MacroRepeatDto? Repeat { get; init; }

	/// <summary>While this macro runs, no other one starts.</summary>
	public bool? OthersWait { get; init; }
}

public sealed record MergedAxisRouteDto : NamelessRouteDto
{
	public required MergedInputDto First { get; init; }
	public required MergedInputDto Second { get; init; }
	public required AxisTargetDto Target { get; init; }
	public MergeMode? Mode { get; init; }

	/// <inheritdoc cref="MergeAxesOptions.Modifier"/>
	/// <remarks>A profile with one has <see cref="ProfileDocument.GapsFormatVersion"/>.</remarks>
	public ModifierDto? Modifier { get; init; }
}

public sealed record MergedInputDto
{
	public required AxisSourceDto Source { get; init; }
	public double? Scale { get; init; }
	public double? Offset { get; init; }
	public ModifierDto? Modifier { get; init; }
}

/// <summary>
/// The two halves of an axis move one output each. A profile with one has <see cref="ProfileDocument.SplitFormatVersion"/>.
/// </summary>
/// <inheritdoc cref="SplitAxisOptions"/>
public sealed record SplitAxisRouteDto : NamelessRouteDto
{
	/// <summary>What the halves are called in the path of a problem or of a tuned curve.</summary>
	public const string LowerPath = "lower";

	/// <inheritdoc cref="LowerPath"/>
	public const string UpperPath = "upper";

	public required AxisSourceDto Source { get; init; }
	public required SplitHalfDto Lower { get; init; }
	public required SplitHalfDto Upper { get; init; }

	/// <summary>Not set: in the middle of the range in which the input is read.</summary>
	public double? SplitAt { get; init; }

	public double? Gap { get; init; }

	/// <summary>Not set: <see cref="SplitTravel.Whole"/>.</summary>
	public SplitTravel? Travel { get; init; }

	/// <summary>Both are positions in the range in which the input is read, as the edges of zones are.</summary>
	internal bool HasPositions => SplitAt is not null || Gap is not (null or 0.0);
}

public sealed record SplitHalfDto
{
	/// <summary>What the half moves. Null: nothing yet.</summary>
	public AxisTargetDto? Target { get; init; }

	public bool? Invert { get; init; }
	public ModifierDto? Modifier { get; init; }
}

/// <inheritdoc cref="FineAxisOptions"/>
public sealed record FineAxisRouteDto : NamelessRouteDto
{
	public required AxisSourceDto Source { get; init; }
	public required AxisTargetDto Coarse { get; init; }
	public required AxisTargetDto Fine { get; init; }
	public required double FineScale { get; init; }
	public ImmutableArray<ModifierDto>? SwitchAxes { get; init; }
	public double? SwitchThreshold { get; init; }

	/// <summary>Not set: <see cref="FineAxisOptions.DefaultOverflow"/>.</summary>
	public FineAxisOverflow? Overflow { get; init; }

	public double? FineDeadzone { get; init; }
	public double? Hysteresis { get; init; }
	public double? Scale { get; init; }
	public double? Offset { get; init; }
	public ModifierDto? Modifier { get; init; }
}

/// <inheritdoc cref="AbsoluteRelativeAxisOptions"/>
public sealed record AbsoluteRelativeRouteDto : NamelessRouteDto
{
	public required AxisSourceDto Source { get; init; }
	public required AxisTargetDto Increase { get; init; }
	public required AxisTargetDto Decrease { get; init; }

	public double? SourceInputMinimum { get; init; }
	public double? SourceInputMaximum { get; init; }
	public bool? ResetWhileInputAtMinimum { get; init; }
	public double? ResumeDelayAfterMinimumMs { get; init; }
	public double? IncreaseRestPosition { get; init; }
	public double? DecreaseRestPosition { get; init; }
	public double? Minimum { get; init; }
	public double? Maximum { get; init; }
	public double? InitialValue { get; init; }
	public double? Gain { get; init; }
	public double? TargetVelocityFeedForward { get; init; }
	public double? TargetVelocitySmoothingMs { get; init; }
	public double? TargetVelocityDeadband { get; init; }
	public double? TargetPositionSmoothingMs { get; init; }
	public bool? SuppressOpposingPulseUntilSourceReverses { get; init; }
	public double? DirectionReversalBoostMs { get; init; }
	public double? IncreaseResponseDeadzone { get; init; }
	public double? DecreaseResponseDeadzone { get; init; }
	public double? IncreaseResponseExponent { get; init; }
	public double? DecreaseResponseExponent { get; init; }
	public double? IncreaseResponseMs { get; init; }
	public double? DecreaseResponseMs { get; init; }
	public double? MaxOutput { get; init; }
	public double? MinOutput { get; init; }
	public double? ErrorTolerance { get; init; }
	public double? IncreaseEdgeHoldMs { get; init; }
	public double? DecreaseEdgeHoldMs { get; init; }
	public double? OutputRiseMs { get; init; }
	public double? OutputFallMs { get; init; }
	public double? IncreaseTimeToFullMs { get; init; }
	public double? DecreaseTimeToFullMs { get; init; }
}

/// <summary>A route that could not be written when a script was exported, or that an importer couldn't take over. Shown, but never run.</summary>
public sealed record UnsupportedRouteDto : NamelessRouteDto, IUnsupportedDto
{
	public required string Description { get; init; }
	public string? Reason { get; init; }

	/// <inheritdoc cref="IUnsupportedDto.Why"/>
	public string? Why { get; init; }

	/// <summary>The input that it belongs to, if the importer knows it. At most one of the two.</summary>
	public AxisSourceDto? Axis { get; init; }

	/// <inheritdoc cref="Axis"/>
	public ButtonSourceDto? Button { get; init; }
}
