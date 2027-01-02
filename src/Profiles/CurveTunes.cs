using System.Globalization;

namespace SharpSticks.Profiles;

/// <summary>
/// Names the curves of a profile whose numbers can change while it runs, and puts new numbers into one. A shared
/// curve is named by its id among the profile's curves, a route's own modifier by <see cref="OfRoute"/>, and a curve
/// inside another modifier by <see cref="Inside"/>. For a split axis, the name of the route stands for where it is split, and
/// its two modifiers are inside of it as <c>lower</c> and <c>upper</c>. What an output axis or an axis from a value is smoothed with is <see cref="OfOutput"/> and <see cref="OfAxis"/>.
/// <see cref="OfAxis"/> also stands for the numbers of an axis that stays where it is.
/// </summary>
public static partial class CurveTunes
{
	/// <summary>The numbers of a split axis that can change while it runs. Not in any file: there they are in the route.</summary>
	internal sealed record SplitNumbersDto : ModifierDto
	{
		public double? SplitAt { get; init; }
		public double? Gap { get; init; }
	}

	private const string RoutePrefix = "route:";
	private const string OutputPrefix = "output:";
	private const string AxisPrefix = "axis:";
	private const char Separator = '/';

	public const string Normal = "normal";
	public const string Precision = "precision";
	public const string FactorCurve = "factorCurve";
	public const string Pressed = "pressed";
	public const string NotPressed = "notPressed";
	public const string Modifier = "modifier";
	private const string StepPrefix = "step";

	// Numbers of a blended curve.
	public const string FadeStart = "offsetFadeStart";
	public const string FadeEnd = "offsetFadeEnd";
	public const string LeverSmoothing = "leverSmoothingMs";

	/// <summary>A week. Far more would be no time any more for the runtime.</summary>
	private const double LongestMs = 7 * 24 * 3_600_000.0;

	/// <summary>The modifier that a route has for itself. If it is a reference to a shared curve, that curve's id is the name.</summary>
	public static string OfRoute(string routeId) => RoutePrefix + routeId;

	/// <summary>The smoothing of an output axis.</summary>
	public static string OfOutput(string output, Axis axis) => Inside(OutputPrefix + output, ControlNames.Of(axis));

	/// <summary>The smoothing of an axis that is made from a value, or the numbers of one that stays where it is.</summary>
	/// <param name="source">Its id among the computed inputs.</param>
	public static string OfAxis(string source) => AxisPrefix + source;

	/// <summary>A modifier inside the one that <paramref name="id"/> names: <see cref="Normal"/>, <see cref="Precision"/> and so on.</summary>
	public static string Inside(string id, string part) => $"{id}{Separator}{part}";

	/// <summary>A step of the chain that <paramref name="id"/> names, by its place from 0.</summary>
	public static string InsideStep(string id, int index) => Inside(id, StepPrefix + index.ToString(CultureInfo.InvariantCulture));

	private static ModifierDto? Step(ModifierChainDto chain, string part) =>
		part.StartsWith(StepPrefix, StringComparison.Ordinal) && int.TryParse(part.AsSpan(StepPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
		&& index < chain.Steps.OrEmpty().Length
			? chain.Steps[index]
			: null;

	/// <summary>What the id names in the document: a curve of any kind, a smoothing, a round deadzone or a trim. Null if there is none, or if it is of another kind.</summary>
	public static ModifierDto? Find(ProfileDocument document, string id)
	{
		var parts = id.Split(Separator);
		ModifierDto? at;
		if (parts[0].StartsWith(OutputPrefix, StringComparison.Ordinal))
		{
			return parts is [_, var name] && ControlNames.TryParseAxis(name, out var axis) ? document.Outputs?.GetValueOrDefault(parts[0][OutputPrefix.Length..])?.SmoothingOf(axis) : null;
		}

		if (parts[0].StartsWith(AxisPrefix, StringComparison.Ordinal))
		{
			return parts.Length > 1 || document.Computed?.GetValueOrDefault(parts[0][AxisPrefix.Length..]) is not { } made ? null
				: BuiltInSources.IsMoved(made) ? MovedNumbersDto.Of(made) : BuiltInSources.SmoothingIn(made);
		}

		var inside = 1;
		if (parts[0].StartsWith(RoutePrefix, StringComparison.Ordinal))
		{
			var routeId = parts[0][RoutePrefix.Length..];
			var route = document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, routeId));
			if (route is SplitAxisRouteDto split)
			{
				if (parts.Length == 1)
				{
					return new SplitNumbersDto { SplitAt = split.SplitAt, Gap = split.Gap };
				}

				inside = 2;
			}

			at = route switch
			{
				SplitAxisRouteDto halves => parts[1] switch
				{
					SplitAxisRouteDto.LowerPath => halves.Lower.Modifier,
					SplitAxisRouteDto.UpperPath => halves.Upper.Modifier,
					_ => null,
				},
				AxisRouteDto axis => axis.Modifier,
				AxisToMouseRouteDto mouse => mouse.Modifier,
				AxisToScrollRouteDto scroll => scroll.Modifier,
				FineAxisRouteDto fine => fine.Modifier,
				// Of what comes out. Those of its two inputs have no names.
				MergedAxisRouteDto merged => merged.Modifier,
				_ => null,
			};
		}
		else
		{
			at = document.Curves?.GetValueOrDefault(parts[0]);
		}

		foreach (var part in parts.AsSpan(inside))
		{
			at = (at, part) switch
			{
				(BlendedCurveDto blended, Normal) => blended.Normal,
				(BlendedCurveDto blended, Precision) => blended.Precision,
				(BlendedCurveDto blended, FactorCurve) => blended.FactorCurve,
				(WhenPressedDto when, Pressed) => when.Pressed,
				(WhenPressedDto when, NotPressed) => when.NotPressed,
				(AxisValueDto value, Modifier) => value.Modifier,
				(ModifierChainDto chain, _) => Step(chain, part),
				_ => null,
			};
		}

		// A reference has the name of what it refers to.
		return at is CurveDto or BlendedCurveDto or SmoothingDto or PointCurveDto or RoundDeadzoneDto or TrimDto ? at : null;
	}

	/// <summary>The modifier with other numbers. The rest of it stays.</summary>
	/// <param name="modifier">From <see cref="Find"/>.</param>
	/// <param name="values">By the names that the numbers have in a profile, such as <c>max</c>.</param>
	/// <param name="refusal">Why not, as a code and a sentence for the user.</param>
	public static ModifierDto? With(ModifierDto modifier, IReadOnlyDictionary<string, double> values,
		out (string Code, string Message) refusal)
	{
		if (modifier is PointCurveDto points)
		{
			return WithPoints(points, values, out refusal);
		}

		refusal = default;
		foreach (var (name, value) in values)
		{
			if (!double.IsFinite(value))
			{
				refusal = ("curve.value", $"'{name}' is no number.");
				return null;
			}

			var isInRange = name switch
			{
				"exponent" => value > 0.0,
				"linearShare" => value is >= 0.0 and <= 1.0,
				"saturation" => value is > 0.0 and <= 1.0,
				"followFastMoves" => value is >= 0.0 and <= 1.0,
				"gap" => value >= 0.0,
				"ignoreSpikesMs" => value >= 0.0 && value <= Smoothing.LongestSpike.TotalMilliseconds,
				"offsetDecayMs" or "leverSmoothingMs" or "overMs" or "fallingMs" or "fullTravelMs" or "changeMs" => value is >= 0.0 and <= LongestMs,
				"inner" => value is >= 0.0 and < 1.0,
				"outer" => value is > 0.0 and <= 1.0,
				"perPress" => value is >= 0.0 and <= 1.0,
				"perSecond" => modifier is MovedNumbersDto ? value > 0.0 : value >= 0.0,
				_ => true,
			};
			if (!isInRange)
			{
				// The same limits as for a profile: the running curve must not divide by zero either.
				refusal = ("curve.value", $"'{name}' can't be {value.ToString(CultureInfo.InvariantCulture)}.");
				return null;
			}

			if (modifier is BlendedCurveDto timed && name is "offsetDecayMs" or "leverSmoothingMs"
			    && ((name == "offsetDecayMs" ? timed.OffsetDecayMs : timed.LeverSmoothingMs) ?? 0.0) > 0.0 != value > 0.0)
			{
				// Whether the curve needs time to pass is decided when the profile is built.
				refusal = ("curve.needsApply", $"Switching '{name}' on or off needs Apply.");
				return null;
			}

			var changed = (modifier, name) switch
			{
				(CurveDto curve, "max") => curve with { Max = value },
				(CurveDto curve, "exponent") => curve with { Exponent = value },
				(CurveDto curve, "linearShare") => curve with { LinearShare = value },
				(CurveDto curve, "saturation") => curve with { Saturation = value },
				(BlendedCurveDto blended, "factorLow") => blended with { FactorLow = value },
				(BlendedCurveDto blended, "factorHigh") => blended with { FactorHigh = value },
				(BlendedCurveDto blended, "restThreshold") => blended with { RestThreshold = value },
				(BlendedCurveDto blended, "offsetFadeStart") => blended with { OffsetFadeStart = value },
				(BlendedCurveDto blended, "offsetFadeEnd") => blended with { OffsetFadeEnd = value },
				(BlendedCurveDto blended, "offsetDecayMs") => blended with { OffsetDecayMs = value },
				(BlendedCurveDto blended, "leverSmoothingMs") => blended with { LeverSmoothingMs = value },
				(SplitNumbersDto split, "splitAt") => split with { SplitAt = value },
				(SplitNumbersDto split, "gap") => split with { Gap = value },
				(SmoothingDto smoothing, "ignoreSpikesMs") => smoothing with { IgnoreSpikesMs = value },
				(SmoothingDto smoothing, "overMs") => smoothing with { OverMs = value },
				(SmoothingDto smoothing, "followFastMoves") => smoothing with { FollowFastMoves = value },
				(SmoothingDto smoothing, "fallingMs") => smoothing with { FallingMs = value },
				(SmoothingDto smoothing, "fullTravelMs") => smoothing with { FullTravelMs = value },
				(RoundDeadzoneDto deadzone, "inner") => deadzone with { Inner = value },
				(RoundDeadzoneDto deadzone, "outer") => deadzone with { Outer = value },
				(TrimDto trim, "perPress") => trim with { PerPress = value },
				(TrimDto trim, "perSecond") => trim with { PerSecond = value },
				(TrimDto trim, "changeMs") => trim with { ChangeMs = value },
				(MovedNumbersDto moved, "start") => moved with { Start = value },
				(MovedNumbersDto moved, "min") => moved with { Min = value },
				(MovedNumbersDto moved, "max") => moved with { Max = value },
				(MovedNumbersDto moved, "perSecond") => moved with { PerSecond = value },
				_ => (ModifierDto?)null,
			};
			if (changed is null)
			{
				refusal = ("curve.value", $"'{name}' can't be changed while the profile runs.");
				return null;
			}

			modifier = changed;
		}

		// Two that only fit together both change in one message, so this comes after all of them.
		if (FaultOf(modifier) is { } fault)
		{
			refusal = ("curve.value", fault);
			return null;
		}

		return modifier;
	}

	/// <summary>Reads the <c>values</c> of a <c>curve.tune</c> message. Null if it isn't an object of numbers.</summary>
	public static Dictionary<string, double>? ReadValues(System.Text.Json.JsonElement values)
	{
		if (values.ValueKind != System.Text.Json.JsonValueKind.Object)
		{
			return null;
		}

		var numbers = new Dictionary<string, double>(StringComparer.Ordinal);
		foreach (var value in values.EnumerateObject())
		{
			if (value.Value.ValueKind != System.Text.Json.JsonValueKind.Number)
			{
				return null;
			}

			numbers[value.Name] = value.Value.GetDouble();
		}

		return numbers;
	}
}
