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
	private const string HalfDead = "lever.half-dead";

	/// <summary>The element where a problem is fixed, if that is the choice how an axis is read.</summary>
	public static string? FieldOf(ProfileProblem problem)
	{
		if (problem.Code == HalfDead)
		{
			// The path is that of the source.
			return FieldPrefix + problem.Path[(problem.Path.IndexOf('.') + 1)..];
		}

		if (problem.Code != Missing)
		{
			return null;
		}

		// The path is that of the property: "routes[3].first.source.base".
		var (start, end) = (problem.Path.IndexOf('.') + 1, problem.Path.LastIndexOf('.'));
		return end > start ? FieldPrefix + problem.Path[start..end] : null;
	}
}

/// <summary>The way a lever goes from where it rests, and what a blend reads there.</summary>
/// <param name="Source">The axis with the range and direction that the running profile uses.</param>
/// <param name="End">Where the lever rests.</param>
/// <param name="Dead">The part of the way in which the blend doesn't change.</param>
public sealed record LeverPull(DeviceAxisSourceDto Source, AxisEnd End, (double From, double To)? Dead)
{
	/// <summary>How far the lever is pulled at a position of its axis from -1 to 1.</summary>
	public double At(double raw) => Math.Clamp(End == AxisEnd.Low ? (raw + 1.0) / 2.0 : (1.0 - raw) / 2.0, 0.0, 1.0);

	public double Raw(double pull) => End == AxisEnd.Low ? pull * 2.0 - 1.0 : 1.0 - pull * 2.0;

	/// <summary>What the blend gets at a position of the axis from -1 to 1.</summary>
	public double Read(double raw) => Math.Clamp(AxisMath.Normalize(raw, Source), 0.0, 1.0);
}

/// <summary>
/// How routes read an axis that rests at an end. The page asks here for the range and the direction of
/// a source instead of looking at the source, and only this class reads or writes the stored choice.
/// </summary>
public static class RouteReading
{
	// The library takes no threshold of 0.
	private const double LowestThreshold = 0.001;

	public static ImmutableArray<AxisUse> Uses(ProfileDocument document, RouteDto route) =>
		[..AxisReading.SourcesOf(route).Select(input => Use(document, input, hasRange: RouteSources.HasRange(route)))];

	/// <summary>
	/// The axes inside the route's modifiers, such as the lever of a blend, also in the shared ones it uses.
	/// Those among the settings of custom types are not here: they have a form of their own.
	/// </summary>
	public static ImmutableArray<AxisUse> InnerUses(ProfileDocument document, RouteDto route) =>
	[
		..OwnInnerUses(document, route),
		..(document.Curves?.Keys ?? []).Where(id => DetailsCurves.IsUsedBy(document, route, id)).SelectMany(id => SharedInnerUses(document, id)),
	];

	/// <summary>The same for a shared modifier by itself, with the other shared ones that it uses.</summary>
	public static ImmutableArray<AxisUse> InnerUses(ProfileDocument document, string sharedId) => document.Curves?.GetValueOrDefault(sharedId) is not { } modifier ? [] :
	[
		..SharedInnerUses(document, sharedId),
		..document.Curves.Keys.Where(id => !ProfileIds.Comparer.Equals(id, sharedId) && DetailsCurves.IsUsedBy(document, modifier, id)).SelectMany(id => SharedInnerUses(document, id)),
	];

	private static List<AxisUse> OwnInnerUses(ProfileDocument document, RouteDto route)
	{
		var found = new List<AxisUse>();
		_ = WithInner(route, (path, source) =>
		{
			var input = route is FineAxisRouteDto fine ? AxisReading.SwitchAxesOf(fine).FirstOrDefault(input => input.Path == path) : null;
			found.Add(Use(document, input ?? new() { Path = path, Source = source, HasRouteSettings = false }, hasRange: false));
			return source;
		});
		return found;
	}

	private static List<AxisUse> SharedInnerUses(ProfileDocument document, string id)
	{
		var found = new List<AxisUse>();
		_ = WithInner(document.Curves![id], id, (path, source) =>
		{
			found.Add(Use(document, new() { Path = path, Source = source, HasRouteSettings = false }, hasRange: false));
			return source;
		});
		return found;
	}

	/// <summary>How a source among the settings of a custom type is read.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="source">The source.</param>
	/// <param name="path">Where it is in the profile, from the start.</param>
	public static AxisUse InnerUse(ProfileDocument document, DeviceAxisSourceDto source, string path) =>
		Use(document, new() { Path = path[(path.IndexOf('.') + 1)..], Source = source, HasRouteSettings = false }, hasRange: false);

	/// <summary>The route with what the change makes of each axis inside its own modifiers. The change also gets the path in the route.</summary>
	private static RouteDto WithInner(RouteDto route, Func<string, DeviceAxisSourceDto, DeviceAxisSourceDto> change) => route switch
	{
		MergedAxisRouteDto merged => merged with
		{
			First = merged.First with { Modifier = WithInner(merged.First.Modifier, "first.modifier", change) },
			Second = merged.Second with { Modifier = WithInner(merged.Second.Modifier, "second.modifier", change) },
			Modifier = WithInner(merged.Modifier, "modifier", change),
		},
		FineAxisRouteDto fine => fine with
		{
			Modifier = WithInner(fine.Modifier, "modifier", change),
			SwitchAxes = fine.SwitchAxes is null ? null : WithInner(fine.SwitchAxes.OrEmpty(), "switchAxes", change),
		},
		SplitAxisRouteDto split => split with
		{
			Lower = split.Lower with { Modifier = WithInner(split.Lower.Modifier, "lower.modifier", change) },
			Upper = split.Upper with { Modifier = WithInner(split.Upper.Modifier, "upper.modifier", change) },
		},
		_ => RouteModifier.Has(route) ? RouteModifier.Set(route, WithInner(RouteModifier.Get(route), "modifier", change)) : route,
	};

	private static ImmutableArray<ModifierDto> WithInner(ImmutableArray<ModifierDto> modifiers, string path, Func<string, DeviceAxisSourceDto, DeviceAxisSourceDto> change) =>
		[..modifiers.OrEmpty().Select((modifier, index) => WithInner(modifier, $"{path}[{index}]", change)!)];

	private static ModifierDto? WithInner(ModifierDto? modifier, string path, Func<string, DeviceAxisSourceDto, DeviceAxisSourceDto> change) => modifier switch
	{
		BlendedCurveDto blend => blend with
		{
			Normal = WithInner(blend.Normal, path + ".normal", change)!,
			Precision = WithInner(blend.Precision, path + ".precision", change)!,
			Factors = WithInner(blend.Factors, path + ".factors", change),
			FactorCurve = WithInner(blend.FactorCurve, path + ".factorCurve", change),
		},
		WhenPressedDto pressed => pressed with
		{
			Pressed = WithInner(pressed.Pressed, path + ".pressed", change),
			NotPressed = WithInner(pressed.NotPressed, path + ".notPressed", change),
		},
		AxisValueDto value => value with
		{
			Source = value.Source is DeviceAxisSourceDto source ? change(path + ".source", source) : value.Source,
			Modifier = WithInner(value.Modifier, path + ".modifier", change),
		},
		RoundDeadzoneDto { Other: DeviceAxisSourceDto other } deadzone => deadzone with { Other = change(path + ".other", other) },
		ModifierChainDto chain => chain with { Steps = WithInner(chain.Steps, path + ".steps", change) },
		_ => modifier,
	};

	/// <summary>
	/// The one lever of a blend and its travel, from 0 where it rests to 1 where it is fully pulled. Null if
	/// the profile doesn't say where the lever rests, or if there are several.
	/// </summary>
	public static LeverPull? Pull(ProfileDocument document, BlendedCurveDto blend) => Pull(document, blend.Factors.OrEmpty());

	/// <summary>The same for the levers of a blend or of a fine axis.</summary>
	public static LeverPull? Pull(ProfileDocument document, ImmutableArray<ModifierDto> levers) =>
		levers is [AxisValueDto { Modifier: null, Source: DeviceAxisSourceDto source }]
		&& AxisReading.InModifier(document.Devices, source) is { RestsAt: { } end } reading
			? new(As(source, reading), end, reading.DeadPartOfLever)
			: null;

	private static AxisUse Use(ProfileDocument document, RouteAxisSource input, bool hasRange)
	{
		var reading = AxisReading.Of(document.Devices, input.Source, input.HasRouteSettings);
		var hasSettings = AxisReading.Of(document.Devices, input.Source with { Base = null }, input.HasRouteSettings).IsChoiceMissing;
		return new(input, reading, hasSettings || !hasRange && reading.RestsAt is not null && input.Source.Base is not null);
	}

	/// <summary>The input of the route with the range and direction that the running profile uses. Null if it has none or two.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="route">One of its routes.</param>
	/// <param name="kinds">Say which range a computed input has.</param>
	public static AxisSourceDto? Source(ProfileDocument document, RouteDto route, CustomKinds? kinds)
	{
		var source = (route as ZonesRouteDto)?.Source ?? (route as AbsoluteRelativeRouteDto)?.Source ?? (route as SplitAxisRouteDto)?.Source ?? (route as StepsRouteDto)?.Source ?? RouteModifier.Source(route);
		return source is DeviceAxisSourceDto axis && Uses(document, route) is [var use] ? As(axis, use.Reading)
			: source is ComputedAxisSourceDto ? ComputedInputs.AsDevice(document, source, kinds)
			: source;
	}

	/// <summary>The same for one of the inputs of a route that has its axes in other places, see <see cref="RouteSources"/>.</summary>
	public static AxisSourceDto? Source(ProfileDocument document, RouteDto route, string path, CustomKinds? kinds)
	{
		var source = RouteSources.Get(route, path);
		return source is DeviceAxisSourceDto axis && Uses(document, route).FirstOrDefault(use => use.Input.Path == path) is { } use ? As(axis, use.Reading)
			: source is ComputedAxisSourceDto ? ComputedInputs.AsDevice(document, source, kinds)
			: source;
	}

	/// <summary>The same for an axis inside a modifier, such as the lever of a blend.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="source">The axis.</param>
	/// <param name="kinds">Say which range a computed axis has.</param>
	public static AxisSourceDto InModifier(ProfileDocument document, AxisSourceDto source, CustomKinds? kinds) =>
		source is DeviceAxisSourceDto axis ? InModifier(document, axis) : ComputedInputs.AsDevice(document, source, kinds);

	private static DeviceAxisSourceDto InModifier(ProfileDocument document, DeviceAxisSourceDto axis) =>
		As(axis, AxisReading.InModifier(document.Devices, axis));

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
			var changed = WithSource(route, path, source => Chosen(source, choice));
			// Only the axis of a device has this choice.
			return MovePositions(document, route, changed, null);
		});

	/// <summary>The same for an axis inside a modifier. A shared one changes for every route that uses it.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="routeId">The route.</param>
	/// <param name="path">That of the use, see <see cref="InnerUses"/>.</param>
	/// <param name="choice">What the user chose.</param>
	public static ProfileDocument ChooseInner(ProfileDocument document, string routeId, string path, AxisBase choice)
	{
		var isFound = false;
		document = RouteModifier.Replace(document, routeId, route =>
		{
			var changed = WithInner(route, Change);
			return !isFound ? route
				: route is FineAxisRouteDto fine && path.StartsWith("switchAxes[", StringComparison.Ordinal)
					? WithThreshold(document, fine, (FineAxisRouteDto)changed)
					: changed;
		});
		foreach (var (id, modifier) in isFound || document.Curves is null ? ImmutableSortedDictionary<string, ModifierDto>.Empty : document.Curves)
		{
			var changed = WithInner(modifier, id, Change)!;
			if (isFound)
			{
				return DetailsCurves.WithShared(document, id, changed);
			}
		}

		return document;

		DeviceAxisSourceDto Change(string at, DeviceAxisSourceDto source)
		{
			if (at != path)
			{
				return source;
			}

			isFound = true;
			return Chosen(source, choice);
		}
	}

	/// <summary>A source with this choice. One that follows the axis has no range of its own.</summary>
	public static DeviceAxisSourceDto Chosen(DeviceAxisSourceDto source, AxisBase choice) => choice == AxisBase.Axis
		? source with { Base = choice, Mode = null }
		: source with { Base = choice };

	// The threshold is a position in the range of the axis, so it stays where it was on the device.
	private static FineAxisRouteDto WithThreshold(ProfileDocument document, FineAxisRouteDto route, FineAxisRouteDto changed)
	{
		// Several axes share the threshold, and a curve in between has positions of its own. Those numbers stay the user's.
		if (route.SwitchAxes.OrEmpty() is not [AxisValueDto { Modifier: null }]
		    || AxisReading.SwitchAxesOf(route) is not [var before] || AxisReading.SwitchAxesOf(changed) is not [var after])
		{
			return changed;
		}

		var (old, now) = (Read(before), Read(after));
		if ((old.Mode, old.Invert) == (now.Mode, now.Invert))
		{
			return changed;
		}

		var usual = new FineAxisOptions { CoarseAxis = default!, FineAxis = default!, FineAxisScale = 1.0 }.SwitchThreshold;
		var moved = Math.Round(AxisMath.Normalize(DetailsInput.Raw(route.SwitchThreshold ?? usual, old), now), 4);

		// What reads -1 to 1 can only switch above its middle. The closest to a position below that is right there.
		moved = Math.Clamp(moved, LowestThreshold, 1.0);
		return changed with { SwitchThreshold = moved == usual ? null : moved };

		DeviceAxisSourceDto Read(RouteAxisSource input) => As(input.Source, AxisReading.Of(document.Devices, input.Source, input.HasRouteSettings));
	}

	/// <summary>
	/// Gives the route a range of its own. That is a range of the raw travel, so an axis that rests at an end
	/// is ignored then.
	/// </summary>
	/// <param name="path">See <see cref="RouteAxisSource.Path"/>.</param>
	public static RouteDto WithRange(ProfileDocument document, RouteDto route, AxisMode? mode, string path = AxisUse.Main) => WithSource(route, path, source =>
		source with { Mode = mode, Base = AxisReading.RestingEnd(document.Devices, source) is null ? null : AxisBase.Raw });

	/// <summary>The axis whose position a running profile reports for the route. Null for a route that reads a button.</summary>
	public static AxisSourceDto? InputAxis(RouteDto route) => route switch
	{
		AxisRouteDto axis => axis.Source,
		ZonesRouteDto zones => zones.Source,
		AxisToMouseRouteDto mouse => mouse.Source,
		AxisToScrollRouteDto scroll => scroll.Source,
		MergedAxisRouteDto merged => merged.First.Source,
		FineAxisRouteDto fine => fine.Source,
		AbsoluteRelativeRouteDto relative => relative.Source,
		SplitAxisRouteDto split => split.Source,
		StepsRouteDto steps => steps.Source,
		_ => null,
	};

	/// <summary>Takes the range from where the axis rests. A route without other settings then says nothing about it.</summary>
	public static RouteDto WithRangeOfAxis(ProfileDocument document, RouteDto route, string path = AxisUse.Main) =>
		WithChoice(document, null, WithSource(route, path, static source => source with { Mode = null, Base = null }));

	/// <summary>
	/// The one axis that moves a blend, as the running profile reads it. Null if the blend has several, or
	/// something between the axis and its share.
	/// </summary>
	public static AxisSourceDto? Lever(ProfileDocument document, BlendedCurveDto blend) => Lever(document, blend.Factors.OrEmpty());

	/// <summary>The same for the levers of a blend or of a fine axis.</summary>
	public static AxisSourceDto? Lever(ProfileDocument document, ImmutableArray<ModifierDto> levers) =>
		levers is [AxisValueDto { Modifier: null, Source: DeviceAxisSourceDto source }] ? InModifier(document, source) : null;

	/// <summary>Whether a route that is the same in both profiles reads its axes in another way, because of where they rest.</summary>
	public static bool IsReadOtherwise(ProfileDocument document, ProfileDocument other, RouteDto route)
	{
		return !ReferenceEquals(document.Devices, other.Devices) && !Readings(document).SequenceEqual(Readings(other));

		IEnumerable<AxisReading> Readings(ProfileDocument profile) => Uses(profile, route).Concat(InnerUses(profile, route)).Select(static use => use.Reading);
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

	/// <summary>The same for a source inside something else, such as a setting of a custom type.</summary>
	public static DeviceAxisSourceDto WithChoice(ProfileDocument document, DeviceAxisSourceDto before, DeviceAxisSourceDto after) =>
		AxisReading.InModifier(document.Devices, after).IsChoiceMissing && !AxisReading.InModifier(document.Devices, before).IsChoiceMissing
			? Chosen(after, AxisBase.Axis)
			: after;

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
	/// The axis for a lever between two curves, from 0 to 1. One that rests at an end is read like that
	/// without a word about it.
	/// </summary>
	public static DeviceAxisSourceDto Lever(ProfileDocument document, DeviceAxisSourceDto axis) =>
		AxisReading.RestingEnd(document.Devices, axis) is not null
			? axis
			: axis with { Mode = AxisMode.Unsigned, Invert = KnownRange(document, axis)?.Invert };

	/// <summary>
	/// The axis with the range and direction it has elsewhere in the profile. One that rests at an end gives
	/// its range itself, so the route says nothing about it. Null if nothing is known.
	/// </summary>
	public static DeviceAxisSourceDto? KnownRange(ProfileDocument document, DeviceAxisSourceDto axis)
	{
		if (AxisReading.RestingEnd(document.Devices, axis) is not null)
		{
			return axis;
		}

		var key = DetailsInput.Key(axis);
		var used = document.Routes.OrEmpty()
			.Select(static route => route is ZonesRouteDto zones ? zones.Source : route is SplitAxisRouteDto split ? split.Source : route is StepsRouteDto steps ? steps.Source : RouteModifier.Source(route))
			.OfType<DeviceAxisSourceDto>()
			.FirstOrDefault(source => DetailsInput.Key(source) == key);
		if (used is not null)
		{
			return axis with { Mode = used.Mode, Invert = used.Invert };
		}

		var device = document.Devices?.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, axis.Device)).Value;
		var neutral = device?.Axes?.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, axis.Axis.ToString())).Value?.Neutral;
		return neutral?.Kind is NeutralKind.Center ? axis : null;
	}

	/// <summary>
	/// The changed route with its positions in the range (the edges of zones, the input limits of an
	/// absolute-relative route, where an axis is split) where they were on the device, if it reads another range now.
	/// </summary>
	public static RouteDto MovePositions(ProfileDocument document, RouteDto before, RouteDto after, CustomKinds? kinds)
	{
		if (Source(document, before, kinds) is not DeviceAxisSourceDto old || Source(document, after, kinds) is not DeviceAxisSourceDto now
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
							return zone with { Min = from, Max = to, From = MoveOne(1.0) < MoveOne(0.0) ? ZoneFrom.Turned(zone.From) : zone.From };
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
			case SplitAxisRouteDto split:
				var (wasMiddle, middle) = (SplitShape.MiddleOf(old), SplitShape.MiddleOf(now));
				var at = split.SplitAt ?? wasMiddle;
				var (from, to) = Move(at - (split.Gap ?? 0.0), at + (split.Gap ?? 0.0));
				var moved = split with
				{
					SplitAt = split.SplitAt is null || MoveOne(at) == middle ? null : MoveOne(at),
					Gap = split.Gap is null ? null : Math.Round((to - from) / 2.0, 4),
				};

				// Each output stays at its end of the device, so the other way round the halves change places.
				return MoveOne(1.0) < MoveOne(SplitShape.LowestOf(old)) ? moved with { Lower = split.Upper, Upper = split.Lower } : moved;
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

	/// <summary>What another resting position of an axis does to the routes and levers that read it. Null if nothing.</summary>
	/// <param name="asks">Some need a choice now.</param>
	public static string? Describe(ProfileDocument before, ProfileDocument after, string device, Axis axis, out bool asks) =>
		Describe(before, after, device, [axis], out asks);

	/// <summary>What it does to the routes that devices are others now, such as when they begin to follow the library. Null if nothing.</summary>
	/// <param name="after">With the devices in effect.</param>
	/// <param name="was">What those devices were before, by the ids that they have now.</param>
	/// <param name="asks">Some routes need a choice now.</param>
	public static string? DescribeFollowing(ProfileDocument after, ImmutableSortedDictionary<string, DeviceDto> was, out bool asks)
	{
		var devices = after.Devices!.SetItems(was);
		var text = Describe(after with { Devices = devices }, after, [..was.Keys], [..Enum.GetValues<Axis>()], out asks);
		return asks ? text : LibraryText.BehaveDifferently(DeviceLibrary.RoutesWithOtherDevices(after, devices, after.Devices!));
	}

	/// <summary>
	/// The same for a change that can be about anything, such as one from another branch. Every device that is in both counts,
	/// from the library or not. Routes, shared modifiers and computed inputs that are new here never read anything else.
	/// </summary>
	public static string? DescribeDevices(ProfileDocument before, ProfileDocument after, out bool asks)
	{
		var was = (after.Devices?.Keys ?? [])
			.Select(alias => (Id: alias, Device: before.Devices?.FirstOrDefault(device => ProfileIds.Comparer.Equals(device.Key, alias)).Value))
			.Where(static device => device.Device is not null).ToImmutableSortedDictionary(static device => device.Id, static device => device.Device!);
		asks = false;
		return was.IsEmpty ? null : DescribeFollowing(after with
		{
			Routes = [..after.Routes.OrEmpty().Where(route => before.Routes.OrEmpty().Any(old => ProfileIds.Comparer.Equals(old.Id, route.Id)))],
			Curves = after.Curves?.RemoveRange(after.Curves.Keys.Where(id => before.Curves?.Keys.Contains(id, ProfileIds.Comparer) != true)),
			Computed = after.Computed?.RemoveRange(after.Computed.Keys.Where(id => before.Computed?.Keys.Contains(id, ProfileIds.Comparer) != true)),
		}, was, out asks);
	}

	/// <summary>The same for several axes of a device that are set at once.</summary>
	public static string? Describe(ProfileDocument before, ProfileDocument after, string device, ImmutableArray<Axis> axes, out bool asks) =>
		Describe(before, after, [device], axes, out asks);

	private static string? Describe(ProfileDocument before, ProfileDocument after, ImmutableArray<string> devices, ImmutableArray<Axis> axes, out bool asks)
	{
		var (on, it, end) = axes.Length == 1 ? ("this axis", "it", "its resting end") : ("these axes", "them", "their resting ends");

		// Only the axis differs, so both lists have the same uses in the same order.
		var uses = UsesOf(before).Zip(UsesOf(after), static (old, now) => (Old: old.Reading, Now: now.Reading, now.IsLever)).ToList();
		// One that has lacked a choice before is meant only if its axis rests elsewhere now.
		var missing = Count(uses.Where(static use => use.Now.IsChoiceMissing && use.Old != use.Now));
		var from = Count(uses.Where(static use => IsFromEnd(use.Now) && (use.Old.Mode, use.Old.Invert) != (use.Now.Mode, use.Now.Invert)));
		var raw = Count(uses.Where(static use => IsFromEnd(use.Old) && !IsFromEnd(use.Now) && !use.Now.IsChoiceMissing));
		asks = missing.Count > 0;
		string?[] parts =
		[
			from.Count > 0 ? $"{from.Text} on {on} now {(from.Count == 1 ? "reads" : "read")} {it} from {end}." : null,
			raw.Count > 0 ? $"{raw.Text} on {on} now {(raw.Count == 1 ? "reads" : "read")} {(axes.Length == 1 ? "its" : "their")} raw travel." : null,
			missing.Count == 1 ? $"{missing.Text} on {on} has settings of its own. Choose how it reads {it}."
				: missing.Count > 1 ? $"{missing.Text} on {on} have settings of their own. Choose how they read {it}."
				: null,
		];
		return string.Join(' ', parts.OfType<string>()) is { Length: > 0 } text ? text : null;

		static bool IsFromEnd(AxisReading reading) => reading is { FollowsAxis: true, RestsAt: not null };

		// A shared lever is one, however many routes use it. Merged routes read two axes, but are one route.
		IEnumerable<(AxisReading Reading, bool IsLever)> UsesOf(ProfileDocument document) =>
			document.Routes.OrEmpty().SelectMany(route => Uses(document, route).Where(IsMeant).Take(1)).Select(static use => (use.Reading, false))
				.Concat(document.Routes.OrEmpty().SelectMany(route => OwnInnerUses(document, route))
					.Concat((document.Curves?.Keys ?? []).SelectMany(id => SharedInnerUses(document, id)))
					.Where(IsMeant).Select(static use => (use.Reading, true)));

		bool IsMeant(AxisUse use) => axes.Contains(use.Input.Source.Axis) && devices.Contains(use.Input.Source.Device, ProfileIds.Comparer);

		static (int Count, string Text) Count(IEnumerable<(AxisReading Old, AxisReading Now, bool IsLever)> uses)
		{
			var kinds = uses.ToLookup(static use => use.IsLever);
			var (routes, levers) = (kinds[false].Count(), kinds[true].Count());
			string?[] parts = [routes > 0 ? $"{routes} route{(routes == 1 ? null : "s")}" : null, levers > 0 ? $"{levers} lever{(levers == 1 ? null : "s")}" : null];
			return (routes + levers, string.Join(" and ", parts.OfType<string>()));
		}
	}

	private static RouteDto WithSource(RouteDto route, string path, Func<DeviceAxisSourceDto, DeviceAxisSourceDto> change)
	{
		return (route, path) switch
		{
			(ZonesRouteDto zones, _) => zones with { Source = Change(zones.Source) },
			(FineAxisRouteDto fine, _) => fine with { Source = Change(fine.Source) },
			(AbsoluteRelativeRouteDto relative, _) => relative with { Source = Change(relative.Source) },
			(SplitAxisRouteDto split, _) => split with { Source = Change(split.Source) },
			(StepsRouteDto steps, _) => steps with { Source = Change(steps.Source) },
			(MergedAxisRouteDto merged, "first.source") => merged with { First = merged.First with { Source = Change(merged.First.Source) } },
			(MergedAxisRouteDto merged, _) => merged with { Second = merged.Second with { Source = Change(merged.Second.Source) } },
			_ when RouteModifier.Source(route) is { } source => RouteModifier.WithSource(route, Change(source)),
			_ => route,
		};

		AxisSourceDto Change(AxisSourceDto source) => source is DeviceAxisSourceDto axis ? change(axis) : source;
	}
}
