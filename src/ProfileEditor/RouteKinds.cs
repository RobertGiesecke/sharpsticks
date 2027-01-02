using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What an axis route does with its axis: the choices of "Kind" in the details.</summary>
public enum RouteKind
{
	Axis,
	Merged,
	Fine,
	Relative,
	Split,
}

/// <summary>What a route needs to be told before it can be of another kind.</summary>
public enum RouteKindNeed
{
	Nothing,
	SecondInput,
	SecondOutput,

	/// <summary>The output of the upper half, which can also get none for now.</summary>
	UpperOutput,
}

/// <summary>Turns an axis route into a merged axis, a split one, a fine axis or an absolute from relative one, and back.</summary>
public static class RouteKinds
{
	public static readonly ImmutableArray<RouteKind> All = [RouteKind.Axis, RouteKind.Merged, RouteKind.Split, RouteKind.Fine, RouteKind.Relative];

	// The fine share a new fine axis starts with: 5% is the example of the library.
	public const double FineScale = 0.05;

	// The usual values of FineAxisOptions in the library.
	public const double SwitchThreshold = 0.9;
	public const double Hysteresis = 0.1;

	/// <summary>The field that says what a fine axis does with a value above its fine share, wherever the page names it.</summary>
	public const string OverflowLabel = "Larger values while pulled";

	public static string Name(FineAxisOverflow overflow) => overflow == FineAxisOverflow.CoarseTakesOver ? "Go to the coarse output" : "Stop at the end of the fine output";

	public static FineAxisOverflow Overflow(FineAxisRouteDto fine) => fine.Overflow ?? FineAxisOptions.DefaultOverflow;

	/// <summary>Only the lever decides which output moves. Without one the value does.</summary>
	public static bool StopsAtEnd(FineAxisRouteDto fine) => Overflow(fine) == FineAxisOverflow.StopAtEnd && !fine.SwitchAxes.OrEmpty().IsEmpty;

	/// <summary>Null for a route that has no field "Kind": one that is no axis to an axis of an output.</summary>
	public static RouteKind? Of(RouteDto route) => route switch
	{
		AxisRouteDto => RouteKind.Axis,
		MergedAxisRouteDto => RouteKind.Merged,
		FineAxisRouteDto => RouteKind.Fine,
		AbsoluteRelativeRouteDto => RouteKind.Relative,
		SplitAxisRouteDto => RouteKind.Split,
		_ => null,
	};

	public static string Name(RouteKind kind) => kind switch
	{
		RouteKind.Merged => "Merged from two axes",
		RouteKind.Split => "Split into two halves",
		RouteKind.Fine => "Fine axis",
		RouteKind.Relative => "Absolute from relative",
		_ => "Axis",
	};

	public static string Tip(RouteKind kind) => kind switch
	{
		RouteKind.Merged => "Two inputs give one output, such as two pedals that make one rudder.",
		RouteKind.Split => "One input goes to two outputs, one for each half of its travel, such as a seesaw and two brakes.",
		RouteKind.Fine => "One input goes to two outputs. Small values go to the fine one, scaled up, so the game gets more steps for them.",
		RouteKind.Relative => "The input says where a value of the game should be, and the route pushes two outputs that move it there.",
		_ => "One input goes to one output.",
	};

	/// <summary>Why the route can't be of a kind as it is, in a few words for its row in the list. Null if it can.</summary>
	public static string? WhyNot(RouteDto route, RouteKind kind) =>
		Of(route) == kind ? null
		: route is SplitAxisRouteDto && route.SendsNothing() ? "has no output yet"
		: kind is RouteKind.Fine or RouteKind.Relative or RouteKind.Split && RouteReading.InputAxis(route) is { } source ? WhyNot(source, kind)
		: null;

	/// <summary>The same for an axis that has no route yet.</summary>
	public static string? WhyNot(AxisSourceDto source, RouteKind kind) => source switch
	{
		_ when kind is RouteKind.Axis or RouteKind.Merged => null,
		MouseAxisSourceDto => "needs a position",
		IUnsupportedDto => "input not imported",
		_ => null,
	};

	public static RouteKindNeed Needs(RouteDto route, RouteKind kind)
	{
		if (Of(route) == kind || Parts.Of(route) is not { } parts)
		{
			return RouteKindNeed.Nothing;
		}

		return kind switch
		{
			RouteKind.Merged => RouteKindNeed.SecondInput,
			// The two outputs of a fine axis can't be one. Those of the other kind can.
			RouteKind.Fine when parts.SecondTarget is null || parts.SecondTarget == parts.Target => RouteKindNeed.SecondOutput,
			RouteKind.Relative when parts.SecondTarget is null => RouteKindNeed.SecondOutput,
			RouteKind.Split when parts.SecondTarget is null || parts.SecondTarget == parts.Target => RouteKindNeed.UpperOutput,
			_ => RouteKindNeed.Nothing,
		};
	}

	/// <summary>The route as one of another kind, with everything that kind has too.</summary>
	/// <param name="route">An axis route of any kind.</param>
	/// <param name="kind">What it becomes.</param>
	/// <param name="extra">
	/// What <see cref="Needs"/> asks for: an <see cref="AxisSourceDto"/> or an <see cref="AxisTargetDto"/>. Null for an upper
	/// half without an output.
	/// </param>
	public static RouteDto Convert(RouteDto route, RouteKind kind, object? extra = null)
	{
		if (Of(route) == kind || Parts.Of(route) is not { } parts || WhyNot(route, kind) is not null)
		{
			return route;
		}

		var second = extra as AxisTargetDto ?? parts.SecondTarget;
		RouteDto? changed = kind switch
		{
			RouteKind.Axis => new AxisRouteDto
			{
				Id = route.Id, Layer = route.Layer, Source = parts.Source, Target = parts.Target,
				Scale = parts.Scale, Offset = parts.Offset, Modifier = parts.Modifier,
			},
			RouteKind.Merged when extra is AxisSourceDto other => new MergedAxisRouteDto
			{
				Id = route.Id, Layer = route.Layer, Target = parts.Target,
				First = new() { Source = parts.Source, Scale = parts.Scale, Offset = parts.Offset, Modifier = parts.Modifier },
				Second = new() { Source = other },
			},
			RouteKind.Fine when second is not null && second != parts.Target => new FineAxisRouteDto
			{
				Id = route.Id, Layer = route.Layer, Source = parts.Source, Coarse = parts.Target, Fine = second, FineScale = FineScale,
				Scale = parts.Scale, Offset = parts.Offset, Modifier = parts.Modifier,
			},
			// It has no curve: the input is a position.
			RouteKind.Relative when second is not null => new AbsoluteRelativeRouteDto
			{
				Id = route.Id, Layer = route.Layer, Source = parts.Source, Increase = parts.Target, Decrease = second,
			},
			// Each half starts with the curve that the axis had. Scale and offset are about the whole travel, so they stay behind.
			RouteKind.Split => new SplitAxisRouteDto
			{
				Id = route.Id, Layer = route.Layer, Source = parts.Source,
				Lower = new() { Target = parts.Target, Modifier = parts.Modifier },
				Upper = new() { Target = second == parts.Target ? null : second, Modifier = parts.Modifier },
			},
			_ => null,
		};
		return changed is null ? route : changed with { Replaces = route.Replaces };
	}

	/// <summary>
	/// The settings that make a merged axis do what somebody wants of it: the ranges of both inputs, their directions and how
	/// they are combined. They are settings like all others, so everything can be changed afterwards.
	/// </summary>
	public static MergedAxisRouteDto Combined(ProfileDocument document, MergedAxisRouteDto merged, MergeResult result, CustomKinds? kinds)
	{
		switch (result)
		{
			case MergeResult.Opposite:
				var first = Pushed(document, merged.First, kinds);
				return merged with
				{
					Mode = null, Second = Pushed(document, merged.Second, kinds),
					First = first with { Scale = -(first.Scale ?? 1.0), Offset = first.Offset is { } offset ? -offset : null },
				};
			case MergeResult.Further:
				return merged with { Mode = MergeMode.Max, First = FromEndToEnd(document, merged.First, kinds), Second = FromEndToEnd(document, merged.Second, kinds) };
			case MergeResult.Farther:
				return merged with { Mode = MergeMode.FartherFromCenter };
			default:
				return merged with { Mode = null };
		}
	}

	/// <summary>The input with 0 where it rests at its lower end, or where that is, and 1 at its other end.</summary>
	private static MergedInputDto Pushed(ProfileDocument document, MergedInputDto input, CustomKinds? kinds) => input.Source switch
	{
		// One that rests at an end gives that itself.
		DeviceAxisSourceDto axis => input with
		{
			Scale = null, Offset = null,
			Source = AxisReading.RestingEnd(document.Devices, axis) is not null ? axis with { Base = null, Mode = null } : axis with { Base = null, Mode = AxisMode.Unsigned },
		},
		ComputedAxisSourceDto computed when ComputedInputs.AsDevice(document, computed, kinds) is DeviceAxisSourceDto { Mode: AxisMode.Unsigned } => input with { Scale = null, Offset = null },
		// Nothing but the range of the route can turn -1 to 1 into 0 to 1 here.
		_ => input with { Scale = 0.5, Offset = 0.5 },
	};

	/// <summary>The input with -1 at its lower end, or where it rests if that is an end, and 1 at its other end, so that the output rests at its lower end too.</summary>
	private static MergedInputDto FromEndToEnd(ProfileDocument document, MergedInputDto input, CustomKinds? kinds) => input.Source switch
	{
		// From the whole travel, because one that rests at an end gives 0 to 1 by itself, and that is only the upper half of the output.
		DeviceAxisSourceDto axis when AxisReading.RestingEnd(document.Devices, axis) is not null =>
			input with { Scale = null, Offset = null, Source = axis with { Base = AxisBase.Raw, Mode = null, Invert = AxisReading.Of(document.Devices, axis with { Base = AxisBase.Axis }, hasRouteSettings: false).Invert ? true : null } },
		DeviceAxisSourceDto axis => input with { Scale = null, Offset = null, Source = axis with { Base = null, Mode = null } },
		ComputedAxisSourceDto computed when ComputedInputs.AsDevice(document, computed, kinds) is DeviceAxisSourceDto { Mode: AxisMode.Unsigned } => input with { Scale = 2.0, Offset = -1.0 },
		_ => input with { Scale = null, Offset = null },
	};

	/// <summary>Whether the two inputs work against each other, so that it matters which one is the first.</summary>
	public static bool AreOpposite(MergedAxisRouteDto merged) =>
		(merged.Mode ?? MergeMode.Sum) is MergeMode.Sum or MergeMode.Average && merged.First.Scale is < 0.0 != merged.Second.Scale is < 0.0;

	/// <summary>Turns the output around: what has moved it to one side now moves it to the other.</summary>
	public static MergedAxisRouteDto Swapped(MergedAxisRouteDto merged)
	{
		return merged with { First = Turned(merged.First), Second = Turned(merged.Second) };

		static MergedInputDto Turned(MergedInputDto input) => input with { Scale = input.Scale is null or 1.0 ? -1.0 : input.Scale is -1.0 ? null : -input.Scale, Offset = input.Offset is { } offset ? -offset : null };
	}

	/// <summary>What the kinds have in common.</summary>
	private sealed record Parts(AxisSourceDto Source, AxisTargetDto Target)
	{
		public AxisTargetDto? SecondTarget { get; init; }
		public double? Scale { get; init; }
		public double? Offset { get; init; }
		public ModifierDto? Modifier { get; init; }

		public static Parts? Of(RouteDto route) => route switch
		{
			AxisRouteDto axis => new(axis.Source, axis.Target) { Scale = axis.Scale, Offset = axis.Offset, Modifier = axis.Modifier },
			MergedAxisRouteDto merged => new(merged.First.Source, merged.Target)
			{
				Scale = merged.First.Scale, Offset = merged.First.Offset, Modifier = Together(merged.First.Modifier, merged.Modifier),
			},
			FineAxisRouteDto fine => new(fine.Source, fine.Coarse) { SecondTarget = fine.Fine, Scale = fine.Scale, Offset = fine.Offset, Modifier = fine.Modifier },
			AbsoluteRelativeRouteDto relative => new(relative.Source, relative.Increase) { SecondTarget = relative.Decrease },
			// A half without an output has nothing to hand on.
			SplitAxisRouteDto { Lower.Target: { } lower } split => new(split.Source, lower) { SecondTarget = split.Upper.Target, Modifier = split.Lower.Modifier },
			SplitAxisRouteDto { Upper.Target: { } upper } split => new(split.Source, upper) { Modifier = split.Upper.Modifier },
			_ => null,
		};

		/// <summary>The first input went through both, one after the other, and it does so without the second one too.</summary>
		private static ModifierDto? Together(ModifierDto? first, ModifierDto? result) =>
			result is null ? first
			: first is null || first == new CurveDto() ? result
			: new ModifierChainDto { Steps = [..StepsOf(first), ..StepsOf(result)] };

		// A list with a name stays one.
		private static ImmutableArray<ModifierDto> StepsOf(ModifierDto modifier) => modifier is ModifierChainDto { Name: null } list ? list.Steps.OrEmpty() : [modifier];
	}
}

/// <summary>One number of an absolute from relative route, as the details show it.</summary>
/// <param name="Name">The name of the property in the profile.</param>
/// <param name="Usual">What the library uses while the profile says nothing.</param>
public sealed record RelativeField(string Name, string Label, string Tip, double Usual, double Step,
	Func<AbsoluteRelativeRouteDto, double?> Get, Func<AbsoluteRelativeRouteDto, double?, AbsoluteRelativeRouteDto> Set)
{
	public double? Min { get; init; }
	public double? Max { get; init; }

	/// <summary>Only matters while the two outputs are different axes.</summary>
	public bool IsForTwoOutputs { get; init; }

	public string Id => "r-" + Name;
}

/// <summary>A group of fields, in the order in which the library says to tune them.</summary>
public sealed record RelativeGroup(string Title, string Tip, bool IsMore, ImmutableArray<RelativeField> Fields);

/// <summary>The settings of an absolute from relative route. The texts follow <see cref="AbsoluteRelativeAxisOptions"/>.</summary>
public static class RelativeFields
{
	private const double Ms = 10.0;

	/// <summary>Which part of the travel of the input is the whole range of the value. They belong to the settings of the input.</summary>
	public static readonly ImmutableArray<RelativeField> Input =
	[
		new("sourceInputMinimum", "Input at lowest", "What the input reads where the value is at its lowest: where the lever rests. −1 for a lever that is read from −1 to 1.", 0.0, 0.05,
			static route => route.SourceInputMinimum, static (route, value) => route with { SourceInputMinimum = value }),
		new("sourceInputMaximum", "Input at highest", "What the input reads where the value is at its highest: the lever fully pulled.", 1.0, 0.05,
			static route => route.SourceInputMaximum, static (route, value) => route with { SourceInputMaximum = value }),
	];

	public static readonly ImmutableArray<RelativeGroup> Groups =
	[
		new("How fast the game moves", "The route keeps count of where the value in the game is. These say how fast the game moves it, so the count stays right.", false,
		[
			new("increaseTimeToFullMs", "Up, whole range (ms)", "How long the game takes for the whole range at a full push upwards. Too short and the route stops early, too long and it goes too far.", 1000.0, 50.0,
				static route => route.IncreaseTimeToFullMs, static (route, value) => route with { IncreaseTimeToFullMs = value }) { Min = 0.0 },
			new("decreaseTimeToFullMs", "Down, whole range (ms)", "How long the game takes for the whole range at a full push downwards.", 1000.0, 50.0,
				static route => route.DecreaseTimeToFullMs, static (route, value) => route with { DecreaseTimeToFullMs = value }) { Min = 0.0 },
			new("minOutput", "Weakest push", "A push is never weaker than this, so that it gets over the deadzone of the game. Raise it until a slow pull moves the value reliably, no higher.", 0.0, 0.01,
				static route => route.MinOutput, static (route, value) => route with { MinOutput = value }) { Min = 0.0, Max = 1.0 },
			new("maxOutput", "Strongest push", "A push is never stronger than this. Lower it to limit how fast the value changes.", 1.0, 0.05,
				static route => route.MaxOutput, static (route, value) => route with { MaxOutput = value }) { Min = 0.0, Max = 1.0 },
		]),
		new("Position", "The range of the value the route keeps count of, and where it starts.", false,
		[
			new("initialValue", "Starts at", "Where the value of the game is when the profile starts.", 0.0, 0.05,
				static route => route.InitialValue, static (route, value) => route with { InitialValue = value }),
			new("minimum", "Lowest", "The lower end of the range. The times and the tolerance are measured against the range.", 0.0, 0.1,
				static route => route.Minimum, static (route, value) => route with { Minimum = value }),
			new("maximum", "Highest", "The upper end of the range.", 1.0, 0.1,
				static route => route.Maximum, static (route, value) => route with { Maximum = value }),
			new("errorTolerance", "Close enough", "The route stops pushing when the value is this close to where the input says. Larger settles sooner, smaller is more exact but can swing back and forth.", 0.001, 0.001,
				static route => route.ErrorTolerance, static (route, value) => route with { ErrorTolerance = value }) { Min = 0.0 },
		]),
		new("Feel", "How hard and how smoothly the route pushes.", false,
		[
			new("gain", "Gain", "How hard the route pushes for a given distance to go. Higher gets there sooner and stops more abruptly.", 4.0, 0.5,
				static route => route.Gain, static (route, value) => route with { Gain = value }),
			new("outputRiseMs", "Push builds up (ms)", "How long a push takes from nothing to full. Longer is smoother and starts later.", 50.0, Ms,
				static route => route.OutputRiseMs, static (route, value) => route with { OutputRiseMs = value }) { Min = 0.0 },
			new("outputFallMs", "Push lets go (ms)", "How long a push takes from full to nothing.", 50.0, Ms,
				static route => route.OutputFallMs, static (route, value) => route with { OutputFallMs = value }) { Min = 0.0 },
			new("increaseEdgeHoldMs", "Full push at the top (ms)", "While the input is at its highest, push upwards at full strength for this long, whatever the count says. Makes sure the game gets all the way there.", 0.0, 50.0,
				static route => route.IncreaseEdgeHoldMs, static (route, value) => route with { IncreaseEdgeHoldMs = value }) { Min = 0.0 },
			new("decreaseEdgeHoldMs", "Full push at the bottom (ms)", "While the input is at its lowest, push downwards at full strength for this long.", 0.0, 50.0,
				static route => route.DecreaseEdgeHoldMs, static (route, value) => route with { DecreaseEdgeHoldMs = value }) { Min = 0.0 },
		]),
		new("While nothing moves", "What the two outputs send while the route doesn't push.", false,
		[
			new("increaseRestPosition", "Up output rests at", "What the output for upwards sends while idle, from 0 to 1: 0.5 is its center.", 0.5, 0.05,
				static route => route.IncreaseRestPosition, static (route, value) => route with { IncreaseRestPosition = value }) { IsForTwoOutputs = true },
			new("decreaseRestPosition", "Down output rests at", "What the output for downwards sends while idle, from 0 to 1: 0.5 is its center.", 0.5, 0.05,
				static route => route.DecreaseRestPosition, static (route, value) => route with { DecreaseRestPosition = value }) { IsForTwoOutputs = true },
			new("resumeDelayAfterMinimumMs", "Wait after lowest (ms)", "With “Back to lowest while the input is at its lowest”: after the input leaves its lowest, the count stays at the lowest for this long, for a game that doesn't react at once.", 0.0, Ms,
				static route => route.ResumeDelayAfterMinimumMs, static (route, value) => route with { ResumeDelayAfterMinimumMs = value }) { Min = 0.0 },
		]),
		new("Following a moving input", "For an input that moves: push ahead of it, and what the route believes about how the game reacts.", true,
		[
			new("targetVelocityFeedForward", "Push ahead", "At 1, a moving input at once gives the push that makes the game move as fast. 0 only corrects the distance.", 0.0, 0.1,
				static route => route.TargetVelocityFeedForward, static (route, value) => route with { TargetVelocityFeedForward = value }),
			new("targetVelocitySmoothingMs", "Smooth the speed (ms)", "Smooths the speed of the input before it is used, so that the small steps of a device don't give short hard pushes.", 0.0, Ms,
				static route => route.TargetVelocitySmoothingMs, static (route, value) => route with { TargetVelocitySmoothingMs = value }) { Min = 0.0 },
			new("targetVelocityDeadband", "Ignore speeds up to", "Speeds of the input up to this are ignored, so that a lever at rest doesn't push.", 0.0, 0.01,
				static route => route.TargetVelocityDeadband, static (route, value) => route with { TargetVelocityDeadband = value }),
			new("targetPositionSmoothingMs", "Smooth the position (ms)", "Smooths where the input says the value should be. It gets to the same place, later.", 0.0, Ms,
				static route => route.TargetPositionSmoothingMs, static (route, value) => route with { TargetPositionSmoothingMs = value }) { Min = 0.0 },
			new("directionReversalBoostMs", "Full push on reversal (ms)", "When the input turns around, push the new way at full strength for this long. Brakes a game that keeps moving for a while.", 0.0, Ms,
				static route => route.DirectionReversalBoostMs, static (route, value) => route with { DirectionReversalBoostMs = value }) { Min = 0.0 },
			new("increaseResponseDeadzone", "Game ignores up, below", "Pushes upwards below this don't move the game. Only for the count of the route.", 0.0, 0.01,
				static route => route.IncreaseResponseDeadzone, static (route, value) => route with { IncreaseResponseDeadzone = value }) { Min = 0.0, Max = 0.99 },
			new("decreaseResponseDeadzone", "Game ignores down, below", "Pushes downwards below this don't move the game. Only for the count of the route.", 0.0, 0.01,
				static route => route.DecreaseResponseDeadzone, static (route, value) => route with { DecreaseResponseDeadzone = value }) { Min = 0.0, Max = 0.99 },
			new("increaseResponseExponent", "Game's curve, up", "The exponent of how the game turns a push upwards into speed. 1 is a straight line, below 1 small pushes move more.", 1.0, 0.1,
				static route => route.IncreaseResponseExponent, static (route, value) => route with { IncreaseResponseExponent = value }) { Min = 0.01 },
			new("decreaseResponseExponent", "Game's curve, down", "The exponent of how the game turns a push downwards into speed.", 1.0, 0.1,
				static route => route.DecreaseResponseExponent, static (route, value) => route with { DecreaseResponseExponent = value }) { Min = 0.01 },
			new("increaseResponseMs", "Game speeds up, up (ms)", "How long the game takes to follow a change of the push upwards.", 0.0, Ms,
				static route => route.IncreaseResponseMs, static (route, value) => route with { IncreaseResponseMs = value }) { Min = 0.0 },
			new("decreaseResponseMs", "Game speeds up, down (ms)", "How long the game takes to follow a change of the push downwards.", 0.0, Ms,
				static route => route.DecreaseResponseMs, static (route, value) => route with { DecreaseResponseMs = value }) { Min = 0.0 },
		]),
	];

	public static IEnumerable<RelativeField> All => Input.Concat(Groups.SelectMany(static group => group.Fields));

	/// <summary>Whether the route sets a field of a group, which is then shown open.</summary>
	public static bool IsSet(AbsoluteRelativeRouteDto route, RelativeGroup group) =>
		group.Fields.Any(field => field.Get(route) is not null) || group.IsMore && route.SuppressOpposingPulseUntilSourceReverses is not null;

	/// <summary>The usual value stays out of the file.</summary>
	public static AbsoluteRelativeRouteDto With(AbsoluteRelativeRouteDto route, RelativeField field, double? value) =>
		field.Set(route, value == field.Usual ? null : value);
}
