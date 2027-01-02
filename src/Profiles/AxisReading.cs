namespace SharpSticks.Profiles;

/// <summary>An end of an axis' travel.</summary>
public enum AxisEnd
{
	Low,
	High,
}

/// <summary>An axis that a route reads directly, not inside a modifier.</summary>
public sealed record RouteAxisSource
{
	/// <summary>Where it is in the route: <c>source</c>, <c>first.source</c> or <c>second.source</c>.</summary>
	public required string Path { get; init; }

	public required DeviceAxisSourceDto Source { get; init; }

	/// <summary>
	/// The route has settings outside the source that depend on the range: a scale, an offset, or zones.
	/// For a merged route these are the settings of this input only.
	/// </summary>
	public required bool HasRouteSettings { get; init; }
}

/// <summary>How a source reads its axis, from where the axis rests and what the source says about it.</summary>
public readonly record struct AxisReading
{
	/// <summary>The end where the axis rests, or null if it rests elsewhere or the profile doesn't say.</summary>
	public AxisEnd? RestsAt { get; private init; }

	/// <summary>Whether the reading starts from the axis' own, stated or not. False: from the raw travel.</summary>
	public bool FollowsAxis { get; private init; }

	/// <summary>
	/// The axis rests at an end, the route has settings of its own, and nothing says what they start
	/// from. An error in a profile. The other values are those of the raw travel then.
	/// </summary>
	public bool IsChoiceMissing { get; private init; }

	/// <summary>The range that is really read.</summary>
	public AxisMode Mode { get; private init; }

	/// <summary>Whether the travel is really reversed, by the axis or by the route, but not by both.</summary>
	public bool Invert { get; private init; }

	/// <summary>
	/// Whether both give the same value wherever the axis is, or neither can be built. Where it rests is no difference by
	/// itself: the raw travel stays the same, and so does an axis that rests at no end before and after.
	/// </summary>
	public bool GivesTheSameAs(AxisReading other) => (Mode, Invert, IsChoiceMissing) == (other.Mode, other.Invert, other.IsChoiceMissing);

	/// <summary>The reading of an axis that a route reads directly.</summary>
	/// <param name="devices">The devices of the profile, from its own file or a shared one.</param>
	/// <param name="source">The source.</param>
	/// <param name="hasRouteSettings">See <see cref="RouteAxisSource.HasRouteSettings"/>.</param>
	public static AxisReading Of(ImmutableSortedDictionary<string, DeviceDto>? devices, DeviceAxisSourceDto source, bool hasRouteSettings)
	{
		var end = RestingEnd(devices, source);
		var hasSettings = hasRouteSettings || HasSettings(source);
		return Create(source, end, source.Base is null ? !hasSettings : source.Base == AxisBase.Axis)
			with { IsChoiceMissing = end is not null && source.Base is null && hasSettings };
	}

	/// <summary>
	/// The reading of an axis inside a modifier or a custom type, such as the lever of a blended curve. The
	/// rule is that of a route's source. What the modifier does with the value is no setting of the source,
	/// except for the threshold of a fine axis: see <see cref="SwitchAxesOf"/>.
	/// </summary>
	public static AxisReading InModifier(ImmutableSortedDictionary<string, DeviceDto>? devices, DeviceAxisSourceDto source) =>
		Of(devices, source, hasRouteSettings: false);

	private static AxisReading Create(DeviceAxisSourceDto source, AxisEnd? end, bool followsAxis)
	{
		var invert = source.Invert ?? false;
		return followsAxis && end is not null
			? new() { RestsAt = end, FollowsAxis = true, Mode = AxisMode.Unsigned, Invert = invert != (end == AxisEnd.High) }
			: new() { RestsAt = end, FollowsAxis = followsAxis, Mode = source.Mode ?? AxisMode.Signed, Invert = invert };
	}

	/// <summary>The end where the axis of the source rests, if the profile says that it rests at one.</summary>
	public static AxisEnd? RestingEnd(ImmutableSortedDictionary<string, DeviceDto>? devices, DeviceAxisSourceDto source) =>
		devices is not null && devices.TryGetValue(source.Device, out var device) ? RestingEnd(device, source.Axis) : null;

	public static AxisEnd? RestingEnd(DeviceDto device, Axis axis) => RestingEnd(Entry(device, axis)?.Neutral);

	/// <summary>
	/// Only what the profile says counts, never a guess from the kind of axis: an imported script would
	/// change what it does otherwise.
	/// </summary>
	public static AxisEnd? RestingEnd(NeutralDto? neutral) => neutral switch
	{
		// There is no travel beyond the ends, so an axis that rests exactly there has no center either.
		{ Kind: NeutralKind.Min } or { Kind: NeutralKind.Value, Value: <= -1.0 } => AxisEnd.Low,
		{ Kind: NeutralKind.Max } or { Kind: NeutralKind.Value, Value: >= 1.0 } => AxisEnd.High,
		_ => null,
	};

	internal static DeviceAxisDto? Entry(DeviceDto device, Axis axis)
	{
		foreach (var (name, entry) in device.Axes ?? ImmutableSortedDictionary<string, DeviceAxisDto>.Empty)
		{
			if (ControlNames.TryParseAxis(name, out var known) && known == axis)
			{
				return entry;
			}
		}

		return null;
	}

	/// <summary>The device axes that a route reads directly. Those inside modifiers are not among them.</summary>
	public static ImmutableArray<RouteAxisSource> SourcesOf(RouteDto route)
	{
		return route switch
		{
			AxisRouteDto axis => One("source", axis.Source, HasSettings(axis.Scale, axis.Offset)),
			// The edges of zones are positions in the range.
			ZonesRouteDto zones => One("source", zones.Source, true),
			// A step is a part of the whole travel, whichever range that is.
			StepsRouteDto steps => One("source", steps.Source, false),
			AxisToMouseRouteDto mouse => One("source", mouse.Source, false),
			AxisToScrollRouteDto scroll => One("source", scroll.Source, false),
			FineAxisRouteDto fine => One("source", fine.Source, HasSettings(fine.Scale, fine.Offset)),
			// Its input minimum and maximum are positions in the range the route reads, as the edges of zones are.
			AbsoluteRelativeRouteDto relative => One("source", relative.Source, relative.SourceInputMinimum is not null || relative.SourceInputMaximum is not null),
			SplitAxisRouteDto split => One("source", split.Source, split.HasPositions),
			MergedAxisRouteDto merged =>
			[
				..One("first.source", merged.First.Source, HasSettings(merged.First.Scale, merged.First.Offset)),
				..One("second.source", merged.Second.Source, HasSettings(merged.Second.Scale, merged.Second.Offset)),
			],
			_ => [],
		};

		static ImmutableArray<RouteAxisSource> One(string path, AxisSourceDto source, bool hasRouteSettings) =>
			source is DeviceAxisSourceDto axis ? [new() { Path = path, Source = axis, HasRouteSettings = hasRouteSettings }] : [];
	}

	/// <summary>
	/// The axes that switch a fine axis on. A stated threshold is a position in their range, as the edges of
	/// zones are. An entry of the shared modifiers doesn't know of the threshold, so those are left out.
	/// </summary>
	public static ImmutableArray<RouteAxisSource> SwitchAxesOf(FineAxisRouteDto route)
	{
		var found = ImmutableArray.CreateBuilder<RouteAxisSource>();
		var axes = route.SwitchAxes.OrEmpty();
		for (var index = 0; index < axes.Length; index++)
		{
			if (axes[index] is AxisValueDto { Source: DeviceAxisSourceDto source })
			{
				found.Add(new() { Path = $"switchAxes[{index}].source", Source = source, HasRouteSettings = route.SwitchThreshold is not null });
			}
		}

		return found.ToImmutable();
	}

	/// <summary>
	/// The part of the travel, from where the axis rests, in which a blend can't follow its lever: the lever
	/// ignores where the axis rests and reads -1 to 1, and a blend only uses what is above 0.
	/// </summary>
	/// <returns>From 0 at rest to 1 at the other end. Null if the whole travel counts, or if nobody said where the axis rests.</returns>
	public (double From, double To)? DeadPartOfLever => this is { RestsAt: { } end, FollowsAxis: false, IsChoiceMissing: false, Mode: AxisMode.Signed }
		? Invert == (end == AxisEnd.High) ? (0.0, 0.5) : (0.5, 1.0)
		: null;

	// A value that changes nothing in any range is no setting. A stated mode always is one, because it names the range.
	private static bool HasSettings(DeviceAxisSourceDto source) =>
		source.Mode is not null || source.Invert == true || source.Deadzone is not (null or 0.0);

	internal static bool HasSettings(double? scale, double? offset) =>
		scale is not (null or RouteAxisOptions.DefaultScale) || offset is not (null or 0.0);
}
