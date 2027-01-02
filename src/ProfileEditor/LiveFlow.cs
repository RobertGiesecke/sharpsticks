using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The live values of one of the modifiers of a route: what goes into it and what comes out. There is a value only if it is
/// the one that the running profile has. That is what it reports for the steps that are as they were applied. For those after
/// them, and for a modifier inside of another one, it is worked out, but only through plain curves: anything else can hold
/// something that the page doesn't know.
/// </summary>
/// <remarks>
/// It counts the steps as they run, see <see cref="ModifierChains.StepsThatRun"/>. A modifier of the route is some of them that
/// follow each other: one, or all those of a list.
/// </remarks>
public sealed partial class LiveFlow
{
	/// <summary>What the values of a whole modifier are taken from.</summary>
	private sealed record Origin
	{
		public required ProfileDocument Document { get; init; }
		public CustomKinds? Kinds { get; init; }
		public required ImmutableArray<ModifierDto> Steps { get; init; }

		/// <summary>What the steps are those of.</summary>
		public required ModifierDto? Modifier { get; init; }

		/// <summary>What goes into the first step. Null if it isn't known.</summary>
		public required Func<LiveSample, double?> Input { get; init; }

		/// <summary>The running profile reports what these steps do. Not for those inside of another modifier.</summary>
		public bool IsReported { get; init; }

		/// <summary>How many steps the running profile reports before these: the merge, for what comes out of a merged axis.</summary>
		public int Before { get; init; }

		/// <summary>The share that the running profile reports for the route is that of these steps, although it says nothing else of them.</summary>
		public bool HasShare { get; init; }

		/// <summary>How many steps the running profile has here.</summary>
		public int Running { get; init; }

		/// <summary>The only step that runs here is a trim. It can be another one than the page shows now.</summary>
		public bool RunsTrim { get; init; }

		/// <summary>How many of the first steps are as the running profile has them.</summary>
		public int Same { get; init; }

		/// <summary>Nothing is live, because the device doesn't have the input. Only the simulated values are shown.</summary>
		public bool IsOff { get; init; }

		/// <summary>Set if the values also follow an input whose route the live mode doesn't use.</summary>
		public Func<StageInputs>? Idle { get; init; }

		/// <summary>What would go into the first step then. The running profile only says where the input is.</summary>
		public Func<LiveSample, double?> IdleInput { get; init; } = static _ => null;

		/// <summary>What comes out of the last step, as the running profile says it.</summary>
		public Func<LiveSample, double?> Comes { get; init; } = static sample => sample.Modified;
	}

	private readonly Origin _Origin;
	private readonly int _From;
	private readonly int _To;
	private readonly IRuntimeAxisModifier?[] _Curves;

	private LiveFlow(Origin origin, int from, int to, IRuntimeAxisModifier?[]? curves = null)
	{
		(_Origin, _From, _To) = (origin, from, to);
		_Curves = curves ?? new IRuntimeAxisModifier?[origin.Steps.Length];
	}

	/// <summary>For the modifier of a route in one of its places, see <see cref="ModifierSlots"/>.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="route">As it is edited.</param>
	/// <param name="slot">Which of its modifiers.</param>
	/// <param name="values">Knows which state of the profile runs.</param>
	/// <param name="idle">Where the page pretends the controls are, for a route that the live mode doesn't use. Null if nothing is shown for one.</param>
	/// <param name="isOff">The connected device doesn't have the input.</param>
	public static LiveFlow For(Workspace work, RouteDto route, string slot, LiveValues? values, Func<StageInputs>? idle = null, bool isOff = false)
	{
		var document = work.Document;
		var modifier = ModifierStages.Get(route, slot);
		var steps = ModifierChains.StepsThatRun(document, modifier);
		var origin = new Origin { Document = document, Kinds = work.Kinds, Modifier = modifier, Steps = steps, Input = static _ => null, IsOff = isOff };
		if (route is MergedAxisRouteDto merged)
		{
			return OfMerged(work, merged, slot, values, origin);
		}

		var running = values is not null && ReferenceEquals(values.Work, work) ? values.Source! : work.Applied;
		if (running.Routes.OrEmpty().FirstOrDefault(other => other.Id == route.Id) is not { } applied)
		{
			return new(origin, 0, steps.Length);
		}

		origin = origin with { IsReported = true, Idle = idle };
		var (now, before) = (Reading.Of(document, route, work.Kinds), Reading.Of(running, applied, work.Kinds));
		Func<LiveSample, double?> fromRaw = now.Source is { } source && before.Source is { } old && DetailsInput.Key(source) == DetailsInput.Key(old)
			? sample => sample.Raw is { } raw ? now.At(raw) : null
			: static _ => null;
		if (route is SplitAxisRouteDto split)
		{
			// Each half has a modifier of its own, and the running profile only says what its output gets.
			var shape = SplitShape.Of(document, split, work.Kinds);
			var isUpper = slot == ModifierSlots.Upper;
			var read = SplitLive.Reader(work, split, values, shape);
			var isApplied = LivePreview.For(work, route, values) is null;
			return new(origin with
			{
				IsReported = false, Input = sample => read(sample) is { } input ? shape.Pushed(isUpper, input) : null,
				Comes = sample => sample.Part(slot) is { Active: true, Output: { } output } ? shape.FromOutput(isUpper, output) : null,
				Running = isApplied ? steps.Length : 0, Same = isApplied ? steps.Length : 0,
			}, 0, steps.Length);
		}

		origin = origin with { IdleInput = fromRaw };
		if (ReferenceEquals(document, running))
		{
			return new(origin with { Input = static sample => sample.Scaled, Running = steps.Length, Same = steps.Length, RunsTrim = IsTrim(document, steps) }, 0, steps.Length);
		}

		var isSame = now == before;
		var runningSteps = ModifierChains.StepsThatRun(running, ModifierStages.Get(applied, slot));
		var same = 0;
		if (isSame && !RouteReading.IsReadOtherwise(document, running, route))
		{
			while (same < steps.Length && same < runningSteps.Length && AreSame(document, steps[same], running, runningSteps[same]))
			{
				same++;
			}
		}

		return new(origin with
		{
			// After a change to another input, the reported position is still that of the old one.
			Input = isSame ? static sample => sample.Scaled : fromRaw,
			Running = runningSteps.Length, Same = same, RunsTrim = IsTrim(running, runningSteps),
		}, 0, steps.Length);
	}

	/// <summary>For a modifier that nothing live goes into. Only the simulated values are shown.</summary>
	public static LiveFlow Simulated(Workspace work, ModifierDto? modifier)
	{
		var steps = ModifierChains.StepsThatRun(work.Document, modifier);
		return new(new() { Document = work.Document, Kinds = work.Kinds, Modifier = modifier, Steps = steps, Input = static _ => null, IsOff = true }, 0, steps.Length);
	}

	/// <summary>For a shared modifier where a route has it, also inside of others.</summary>
	/// <returns>Null if the route doesn't have it, or has it where the page can't follow a value to, such as in the lever of a blend.</returns>
	public static LiveFlow? OfShared(Workspace work, RouteDto route, string sharedId, LiveValues? values)
	{
		var document = work.Document;
		return ModifierSlots.Of(route).Select(entry => Find(For(work, route, entry.Slot, values, idle: null), entry.Modifier, 0)).FirstOrDefault(static found => found is not null);

		LiveFlow? Find(LiveFlow flow, ModifierDto? modifier, int depth)
		{
			return depth > 8 ? null : modifier switch
			{
				CurveReferenceDto reference when ProfileIds.Comparer.Equals(reference.Curve, sharedId) => flow,
				CurveReferenceDto reference => Find(flow, document.Curves?.GetValueOrDefault(reference.Curve), depth + 1),
				BlendedCurveDto blend => Find(flow.Inside(blend.Normal), blend.Normal, depth + 1) ?? Find(flow.Inside(blend.Precision), blend.Precision, depth + 1),
				WhenPressedDto pressed => Find(flow.Inside(pressed.NotPressed), pressed.NotPressed, depth + 1) ?? Find(flow.Inside(pressed.Pressed), pressed.Pressed, depth + 1),
				AxisValueDto other => Find(flow.Apart(other.Modifier), other.Modifier, depth + 1),
				ModifierChainDto chain => chain.Steps.OrEmpty().Select((step, index) => Find(flow.Step(chain.Steps, index), step, depth + 1)).FirstOrDefault(static found => found is not null),
				_ => null,
			};
		}
	}

	/// <summary>How a route makes what goes into its modifier from where its input is.</summary>
	private sealed record Reading(AxisSourceDto? Source, double Scale, double Offset)
	{
		public static Reading Of(ProfileDocument document, RouteDto route, CustomKinds kinds) => route switch
		{
			MergedAxisRouteDto merged => new(RouteReading.Source(document, merged, RouteSources.First, kinds), merged.First.Scale ?? 1.0, merged.First.Offset ?? 0.0),
			FineAxisRouteDto fine => new(RouteReading.Source(document, fine, AxisUse.Main, kinds), fine.Scale ?? 1.0, fine.Offset ?? 0.0),
			AxisRouteDto axis => new(RouteReading.Source(document, axis, kinds), axis.Scale ?? 1.0, axis.Offset ?? 0.0),
			_ => new(RouteReading.Source(document, route, kinds), 1.0, 0.0),
		};

		public double At(double raw) => AxisArithmetic.Route(AxisMath.Normalize(raw, Source!), Scale, Offset);
	}

	/// <summary>One of the steps of a list that this is.</summary>
	/// <param name="steps">Those of the list, as the profile has them.</param>
	/// <param name="index">Which one.</param>
	public LiveFlow Step(ImmutableArray<ModifierDto> steps, int index)
	{
		var from = _From;
		for (var before = 0; before < index; before++)
		{
			from += ModifierChains.StepsThatRun(_Origin.Document, steps[before]).Length;
		}

		// A list that leads back to itself ends somewhere.
		from = Math.Min(from, _To);
		return new(_Origin, from, Math.Min(from + ModifierChains.StepsThatRun(_Origin.Document, steps[index]).Length, _To), _Curves);
	}

	/// <summary>A modifier inside of this one that gets the same input, such as a side of a blend.</summary>
	public LiveFlow Inside(ModifierDto? modifier)
	{
		var steps = ModifierChains.StepsThatRun(_Origin.Document, modifier);
		return new(_Origin with { Modifier = modifier, Steps = steps, Input = Input, IdleInput = sample => _Origin.Idle is { } inputs && _Origin.IdleInput(sample) is { } input ? Worked(input, _From, inputs()) : null, IsReported = false, Running = 0, Same = 0 }, 0, steps.Length);
	}

	/// <summary>A modifier inside of this one that gets something else, such as the value of another axis.</summary>
	public LiveFlow Apart(ModifierDto? modifier)
	{
		var steps = ModifierChains.StepsThatRun(_Origin.Document, modifier);
		return new(_Origin with { Modifier = modifier, Steps = steps, Input = static _ => null, IsReported = false, Running = 0, Same = 0, Idle = null }, 0, steps.Length);
	}

	/// <summary>Nothing is live here, whatever the running profile says.</summary>
	public bool IsOff => _Origin.IsOff;

	/// <summary>Null if nothing is live, so that the simulated values are shown. NaN for what isn't known.</summary>
	public (double Input, double Output)? At(LiveSample? sample)
	{
		if (IsOff)
		{
			return null;
		}

		if (sample is { IsLive: true })
		{
			return (Value(sample, _From) ?? double.NaN, Value(sample, _To) ?? double.NaN);
		}

		// The route does nothing now, so this is what it would do.
		return _Origin.Idle is { } inputs && sample is { IsIdle: true } && _Origin.IdleInput(sample) is { } input
			? (Worked(input, _From, inputs()), Worked(input, _To, inputs()))
			: null;
	}

	/// <summary>The share of the precision side, if this is a blend. Null if the running profile doesn't say.</summary>
	public double? Share(LiveSample sample) => _Origin is { Running: 1, RunsTrim: true } ? null : Reported(sample);

	/// <summary>Where the center is, if this is a trim. Null if the running profile doesn't say.</summary>
	public double? Center(LiveSample sample) => _Origin is { Running: 1, RunsTrim: false } ? null : Reported(sample);

	// It says the two in the same place.
	private double? Reported(LiveSample sample) =>
		_Origin.HasShare && _To - _From == 1 ? sample.Blend
		: !_Origin.IsReported || _To - _From != 1 ? null
		: _Origin is { Running: 1, Steps.Length: 1, Before: 0 } ? sample.Blend
		: _To <= _Origin.Same && sample.Steps.Count == _Origin.Before + _Origin.Running ? sample.Steps[_Origin.Before + _From].Blend
		: null;

	private double? Input(LiveSample sample) => Value(sample, _From);

	/// <summary>What comes out of the first steps.</summary>
	private double? Value(LiveSample sample, int count)
	{
		if (count == 0)
		{
			return _Origin.Input(sample);
		}

		if (_Origin.IsReported && count <= _Origin.Same && sample.Steps.Count == _Origin.Before + _Origin.Running)
		{
			return sample.Steps[_Origin.Before + count - 1].Output;
		}

		// Also without a report of single steps the profile says what comes out of the last one.
		if (count == _Origin.Same && count == _Origin.Running)
		{
			return _Origin.Comes(sample);
		}

		return Curve(count - 1) is { } curve && Value(sample, count - 1) is { } before ? curve.Apply(before, null!, ApplyMode.Peek) : null;
	}

	private IRuntimeAxisModifier? Curve(int step) => _Curves[step] ??= RouteModifier.Curve(_Origin.Document, _Origin.Steps[step]) is { } plain ? Curves.Runtime(Curves.ToCurve(plain.Dto))
		: ModifierStages.Resolve(_Origin.Document, _Origin.Steps[step]).Modifier is PointCurveDto points ? Curves.Runtime(points.ToDrawnCurve())
		: null;

	private double Worked(double input, int count, StageInputs inputs) => count == 0 ? input
		: StageMath.Apply(_Origin.Document, StageMath.First(_Origin.Document, _Origin.Modifier!, _Origin.Steps, count, areFlat: true), input, inputs, _Origin.Kinds);

	/// <summary>Why there is no value.</summary>
	/// <param name="sample">The live values. Null for the simulated input.</param>
	/// <param name="isRunning">Whether the profile runs.</param>
	public string WhyNot(LiveSample? sample, bool isRunning)
	{
		var isApplied = _To <= _Origin.Same;
		if (sample is { IsLive: true, Steps.Count: 0 } && _Origin.IsReported && isApplied && _Origin.Running > 1)
		{
			return "The profile runs with an older version of the library, which doesn’t report the values of single steps.";
		}

		// Inside of another modifier, neither of the two would help.
		var help = !_Origin.IsReported ? null
			: !isRunning ? " Start the profile to see this value."
			: isApplied ? null
			: " Apply to see this value.";
		if (HasCode(_From, _To))
		{
			return $"The page can’t run C# code.{help}";
		}

		if (HasCode(0, _From))
		{
			return $"A step before this one has C# code, which the page can’t run.{help}";
		}

		return sample is not { IsLive: true } ? "The page can’t work this value out."
			: _Origin.IsReported && !isApplied ? $"The changes aren’t applied yet.{help}"
			: "The running profile doesn’t report the values of these steps.";
	}

	private bool HasCode(int from, int to)
	{
		for (var step = from; step < to; step++)
		{
			if (HasCode(_Origin.Document, _Origin.Steps[step], 0))
			{
				return true;
			}
		}

		return false;
	}

	private static bool HasCode(ProfileDocument document, ModifierDto? modifier, int depth)
	{
		return depth <= 8 && modifier switch
		{
			CustomModifierDto => true,
			CurveReferenceDto reference => In(document.Curves?.GetValueOrDefault(reference.Curve)),
			BlendedCurveDto blend => In(blend.Normal) || In(blend.Precision) || In(blend.FactorCurve) || blend.Factors.OrEmpty().Any(In),
			WhenPressedDto pressed => In(pressed.Pressed) || In(pressed.NotPressed),
			AxisValueDto axis => In(axis.Modifier),
			ModifierChainDto chain => chain.Steps.OrEmpty().Any(In),
			_ => false,
		};

		bool In(ModifierDto? inner) => HasCode(document, inner, depth + 1);
	}

	private static bool IsTrim(ProfileDocument document, ImmutableArray<ModifierDto> steps) => steps is [var only] && ModifierStages.Resolve(document, only).Modifier is TrimDto;

	/// <summary>Also through the shared ones that they use. An array of a modifier is only equal to itself, so their text decides.</summary>
	private static bool AreSame(ProfileDocument document, ModifierDto modifier, ProfileDocument other, ModifierDto otherModifier)
	{
		if (!ReferenceEquals(modifier, otherModifier) && Text(modifier) != Text(otherModifier))
		{
			return false;
		}

		var (curves, others) = (document.Curves, other.Curves);
		return ReferenceEquals(curves, others)
		       || (curves?.Keys ?? []).Union(others?.Keys ?? [], ProfileIds.Comparer).All(id =>
			       ReferenceEquals(curves?.GetValueOrDefault(id), others?.GetValueOrDefault(id))
			       || !DetailsCurves.IsUsedBy(document, modifier, id)
			       || Text(curves?.GetValueOrDefault(id)) == Text(others?.GetValueOrDefault(id)));
	}

	private static string? Text(ModifierDto? modifier) => modifier is null ? null : JsonSerializer.Serialize(modifier, ProfileJsonContext.Default.ModifierDto);
}