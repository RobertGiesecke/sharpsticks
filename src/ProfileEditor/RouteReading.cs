using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>One axis that a route reads, and how.</summary>
/// <param name="HasChoice">
/// Whether "Reads" is shown. The axis rests at an end, and the route has settings of its own that apply to
/// one or the other. A route without a "Range" field also shows it once it says how it reads the axis,
/// because it has no other place to change that.
/// </param>
public sealed record AxisUse(RouteAxisSource Input, AxisReading Reading, bool HasChoice)
{
	/// <summary>The element where it is chosen.</summary>
	public string FieldId => FieldPrefix + Input.Path;

	/// <summary>The path of the input of a route that has only one.</summary>
	public const string Main = "source";

	private const string FieldPrefix = "reads-";
	private const string Missing = "source.base.missing";

	/// <summary>The element where a problem is fixed, if that is a missing choice.</summary>
	public static string? FieldOf(ProfileProblem problem)
	{
		if (problem.Code != Missing)
		{
			return null;
		}

		// The path is that of the property: "routes[3].first.source.base".
		var (start, end) = (problem.Path.IndexOf('.') + 1, problem.Path.LastIndexOf('.'));
		return end > start ? FieldPrefix + problem.Path[start..end] : null;
	}
}

/// <summary>
/// How routes read an axis that rests at an end. The page asks here for the range and the direction of
/// a source instead of looking at the source, and only this class reads or writes the stored choice.
/// </summary>
public static class RouteReading
{
	public static ImmutableArray<AxisUse> Uses(ProfileDocument document, RouteDto route) =>
		[..AxisReading.SourcesOf(route).Select(input => Use(document, input, hasRange: RouteModifier.Source(route) is not null))];

	private static AxisUse Use(ProfileDocument document, RouteAxisSource input, bool hasRange)
	{
		var reading = AxisReading.Of(document.Devices, input.Source, input.HasRouteSettings);
		var hasSettings = AxisReading.Of(document.Devices, input.Source with { Base = null }, input.HasRouteSettings).IsChoiceMissing;
		return new(input, reading, hasSettings || !hasRange && reading.RestsAt is not null && input.Source.Base is not null);
	}

	/// <summary>The input of the route with the range and direction that the running profile uses. Null if it has none or two.</summary>
	public static AxisSourceDto? Source(ProfileDocument document, RouteDto route)
	{
		var source = (route as ZonesRouteDto)?.Source ?? (route as AbsoluteRelativeRouteDto)?.Source ?? RouteModifier.Source(route);
		return source is DeviceAxisSourceDto axis && Uses(document, route) is [var use] ? As(axis, use.Reading) : source;
	}

	/// <summary>The same for an axis inside a modifier, such as the lever of a blend.</summary>
	public static AxisSourceDto InModifier(ProfileDocument document, AxisSourceDto source) =>
		source is DeviceAxisSourceDto axis ? As(axis, AxisReading.InModifier(document.Devices, axis)) : source;

	private static DeviceAxisSourceDto As(DeviceAxisSourceDto source, AxisReading reading) =>
		source with { Base = null, Mode = reading.Mode, Invert = reading.Invert };

	/// <summary>
	/// Says what the route's settings apply to. Those that are positions in the range, such as the edges of
	/// zones, change with it, so that they stay where they are on the device. Scale and offset are the
	/// user's numbers and stay as they are.
	/// </summary>
	/// <param name="path">See <see cref="RouteAxisSource.Path"/>.</param>
	public static ProfileDocument Choose(ProfileDocument document, string routeId, string path, AxisBase choice) =>
		RouteModifier.Replace(document, routeId, route =>
		{
			var changed = WithSource(route, path, source => choice == AxisBase.Axis
				? source with { Base = choice, Mode = null }
				: source with { Base = choice });
			return MovePositions(document, route, changed);
		});

	/// <summary>
	/// Gives the route a range of its own. That is a range of the raw travel, so an axis that rests at an end
	/// is ignored then.
	/// </summary>
	public static RouteDto WithRange(ProfileDocument document, RouteDto route, AxisMode? mode) => WithSource(route, AxisUse.Main, source =>
		source with { Mode = mode, Base = AxisReading.RestingEnd(document.Devices, source) is null ? null : AxisBase.Raw });

	/// <summary>Takes the range from where the axis rests. A route without other settings then says nothing about it.</summary>
	public static RouteDto WithRangeOfAxis(ProfileDocument document, RouteDto route) =>
		WithChoice(document, null, WithSource(route, AxisUse.Main, static source => source with { Mode = null, Base = null }));

	/// <summary>
	/// The one axis that moves a blend, as the running profile reads it. Null if the blend has several, or
	/// something between the axis and its share.
	/// </summary>
	public static AxisSourceDto? Lever(ProfileDocument document, BlendedCurveDto blend) =>
		blend.Factors.OrEmpty() is [AxisValueDto { Modifier: null, Source: DeviceAxisSourceDto source }] ? InModifier(document, source) : null;

	/// <summary>Whether a route that is the same in both profiles reads its axes in another way, because of where they rest.</summary>
	public static bool IsReadOtherwise(ProfileDocument document, ProfileDocument other, RouteDto route)
	{
		return !ReferenceEquals(document.Devices, other.Devices)
		       && (!Uses(document, route).Select(static use => use.Reading).SequenceEqual(Uses(other, route).Select(static use => use.Reading))
		           || !Equals(LeverIn(document), LeverIn(other)));

		AxisSourceDto? LeverIn(ProfileDocument profile) =>
			DetailsShape.Of(profile, RouteModifier.Get(route))?.Blend is { } blend ? Lever(profile, blend) : null;
	}

	/// <summary>
	/// The first setting that the user gives to a route is meant for what the route has read until then: the
	/// axis from the end where it rests. That goes into the profile with it, so that nothing has to be asked.
	/// </summary>
	/// <param name="before">Null for a new route.</param>
	public static RouteDto WithChoice(ProfileDocument document, RouteDto? before, RouteDto after)
	{
		if (before is not null && Uses(document, before).Any(static use => use.Reading.IsChoiceMissing))
		{
			return after;
		}

		foreach (var use in Uses(document, after).Where(static use => use.Reading.IsChoiceMissing))
		{
			after = WithSource(after, use.Input.Path, static source => source with { Base = AxisBase.Axis, Mode = null });
		}

		return after;
	}

	/// <summary>
	/// The settings of an input on another axis. If that one rests at an end, they apply to what it reads as,
	/// unless the route has ignored that before.
	/// </summary>
	/// <param name="mode">The range for an axis that doesn't.</param>
	public static DeviceAxisSourceDto Moved(ProfileDocument document, DeviceAxisSourceDto before, DeviceAxisSourceDto axis, AxisMode? mode)
	{
		var moved = before with { Device = axis.Device, Axis = axis.Axis };
		return AxisReading.RestingEnd(document.Devices, moved) is null ? moved with { Base = null, Mode = mode }
			: before.Base is AxisBase.Raw ? moved
			: moved with { Base = null, Mode = null };
	}

	/// <summary>
	/// The axis for a lever between two curves, from 0 to 1. In a modifier the raw travel is what counts
	/// unless the source says otherwise, so this one always says it.
	/// </summary>
	public static DeviceAxisSourceDto Lever(ProfileDocument document, DeviceAxisSourceDto axis) =>
		AxisReading.RestingEnd(document.Devices, axis) is not null
			? axis with { Base = AxisBase.Axis }
			: axis with { Mode = AxisMode.Unsigned, Invert = PickerRoutes.KnownRange(document, axis)?.Invert };

	/// <summary>
	/// The changed route with its positions in the range (the edges of zones, the input limits of an
	/// absolute-relative route) where they were on the device, if it reads another range now.
	/// </summary>
	public static RouteDto MovePositions(ProfileDocument document, RouteDto before, RouteDto after)
	{
		if (Source(document, before) is not DeviceAxisSourceDto old || Source(document, after) is not DeviceAxisSourceDto now
		    || (old.Mode, old.Invert) == (now.Mode, now.Invert))
		{
			return after;
		}

		switch (after)
		{
			case ZonesRouteDto zones:
				return zones with
				{
					Zones =
					[
						..zones.Zones.OrEmpty().Select(zone =>
						{
							var (from, to) = Move(zone.Min, zone.Max);
							return zone with { Min = from, Max = to };
						}),
					],
				};
			case AbsoluteRelativeRouteDto relative:
				var usual = new AbsoluteRelativeAxisOptions { IncreaseAxis = default!, DecreaseAxis = default! };
				var (low, high) = Move(relative.SourceInputMinimum ?? usual.SourceInputMinimum, relative.SourceInputMaximum ?? usual.SourceInputMaximum);
				return relative with
				{
					// The library's usual value stays out of the file.
					SourceInputMinimum = low == usual.SourceInputMinimum ? null : low,
					SourceInputMaximum = high == usual.SourceInputMaximum ? null : high,
				};
			default:
				return after;
		}

		// A range the other way round swaps the two ends.
		(double From, double To) Move(double from, double to)
		{
			(from, to) = (MoveOne(from), MoveOne(to));
			return from <= to ? (from, to) : (to, from);
		}

		double MoveOne(double position) => Math.Round(AxisMath.Normalize(DetailsInput.Raw(position, old), now), 4);
	}

	/// <summary>How many routes read this axis and still need the choice.</summary>
	public static int CountMissing(ProfileDocument document, string device, Axis axis) =>
		document.Routes.OrEmpty().Count(route => Uses(document, route).Any(use => use.Reading.IsChoiceMissing
			&& use.Input.Source.Axis == axis && ProfileIds.Comparer.Equals(use.Input.Source.Device, device)));

	private static RouteDto WithSource(RouteDto route, string path, Func<DeviceAxisSourceDto, DeviceAxisSourceDto> change)
	{
		return (route, path) switch
		{
			(ZonesRouteDto zones, _) => zones with { Source = Change(zones.Source) },
			(FineAxisRouteDto fine, _) => fine with { Source = Change(fine.Source) },
			(AbsoluteRelativeRouteDto relative, _) => relative with { Source = Change(relative.Source) },
			(MergedAxisRouteDto merged, "first.source") => merged with { First = merged.First with { Source = Change(merged.First.Source) } },
			(MergedAxisRouteDto merged, _) => merged with { Second = merged.Second with { Source = Change(merged.Second.Source) } },
			_ when RouteModifier.Source(route) is { } source => RouteModifier.WithSource(route, Change(source)),
			_ => route,
		};

		AxisSourceDto Change(AxisSourceDto source) => source is DeviceAxisSourceDto axis ? change(axis) : source;
	}
}
