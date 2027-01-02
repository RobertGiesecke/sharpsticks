using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The curves of a route that the graph can show: one, or two with a lever between them.</summary>
public sealed record DetailsShape
{
	/// <summary>A straight line is a curve that sets nothing.</summary>
	public required CurveDto Normal { get; init; }

	/// <summary>The entry of the profile's shared curves it comes from. Null for the route's own.</summary>
	public string? NormalId { get; init; }

	public CurveDto? Precision { get; init; }
	public string? PrecisionId { get; init; }
	public BlendedCurveDto? Blend { get; init; }

	/// <summary>Set if the blend itself is a shared entry.</summary>
	public string? BlendId { get; init; }

	/// <summary>Null if the route's modifier is of another kind.</summary>
	public static DetailsShape? Of(ProfileDocument document, ModifierDto? modifier)
	{
		if (RouteModifier.Curve(document, modifier) is { } plain)
		{
			return new() { Normal = plain.Dto ?? new(), NormalId = plain.SharedId };
		}

		var blendId = (modifier as CurveReferenceDto)?.Curve;
		var blend = (blendId is null ? modifier : document.Curves?.GetValueOrDefault(blendId)) as BlendedCurveDto;
		if (blend is null
		    || RouteModifier.Curve(document, blend.Normal) is not { } normal
		    || RouteModifier.Curve(document, blend.Precision) is not { } precision)
		{
			return null;
		}

		return new()
		{
			Normal = normal.Dto ?? new(),
			NormalId = normal.SharedId,
			Precision = precision.Dto ?? new(),
			PrecisionId = precision.SharedId,
			Blend = blend,
			BlendId = blendId,
		};
	}

	/// <summary>The share of the precision curve at a lever position from 0 to 1. Null if the page can't work it out.</summary>
	public double? Share(ProfileDocument document, double lever)
	{
		if (Blend is null)
		{
			return 0.0;
		}

		if (Blend.FactorCurve is { } factorCurve)
		{
			if (RouteModifier.Curve(document, factorCurve) is not { } shaping)
			{
				return null;
			}

			lever = Math.Clamp(Curves.Runtime(Curves.ToCurve(shaping.Dto)).Apply(lever, null!, ApplyMode.Peek), 0.0, 1.0);
		}

		var low = Blend.FactorLow ?? 0.0;
		return low + ((Blend.FactorHigh ?? 1.0) - low) * lever;
	}

	/// <summary>The plain mix of the two curves, for where the page can't run the blend itself. BlendSimulation has what a blend holds.</summary>
	public double Apply(double value, double? share)
	{
		var normal = Curves.Runtime(Curves.ToCurve(Normal)).Apply(value, null!, ApplyMode.Peek);
		if (Precision is null)
		{
			return normal;
		}

		return share is { } mix
			? normal * (1.0 - mix) + Curves.Runtime(Curves.ToCurve(Precision)).Apply(value, null!, ApplyMode.Peek) * mix
			: double.NaN;
	}
}

public static class DetailsCurves
{
	/// <summary>Puts another curve into a route, or into one side of its blend. Null is a straight line.</summary>
	public static ProfileDocument WithSide(ProfileDocument document, string routeId, DetailsShape shape, bool precision, ModifierDto? modifier)
	{
		if (shape.Blend is not { } blend)
		{
			return RouteModifier.Replace(document, routeId, route => RouteModifier.Set(route, modifier));
		}

		var changed = WithSide(blend, precision, modifier);
		return shape.BlendId is { } id
			? WithShared(document, id, changed)
			: RouteModifier.Replace(document, routeId, route => RouteModifier.Set(route, changed));
	}

	public static BlendedCurveDto WithSide(BlendedCurveDto blend, bool precision, ModifierDto? modifier) => precision
		? blend with { Precision = modifier ?? new CurveDto() }
		: blend with { Normal = modifier ?? new CurveDto() };

	public static ProfileDocument WithShared(ProfileDocument document, string id, ModifierDto modifier) =>
		Equals(document.Curves!.GetValueOrDefault(id), modifier)
			? document
			: document with { Curves = document.Curves!.SetItem(id, modifier) };

	/// <summary>How many routes use a shared curve, also through a blend or another shared entry.</summary>
	public static int Uses(ProfileDocument document, string id) =>
		(document.Routes ?? []).Count(route => IsUsedBy(document, route, id));

	public static bool IsUsedBy(ProfileDocument document, RouteDto route, string id) =>
		ModifiersOf(route).Any(modifier => Refers(document, modifier, id, 0));

	public static bool IsUsedBy(ProfileDocument document, ModifierDto modifier, string id) => Refers(document, modifier, id, 0);

	/// <summary>
	/// Where in the modifier of a route a shared entry is used, as the parts to open one after the other, such as
	/// "precision" or "pressed/precision". Null if the details show it without opening anything.
	/// </summary>
	public static string? StageOf(ProfileDocument document, RouteDto route, string id)
	{
		foreach (var (slot, modifier) in ModifierSlots.Of(route))
		{
			if (Find(modifier, 0) is { } path)
			{
				var parts = slot.Length > 0 ? path.Prepend(slot) : path;
				return parts.Any() ? string.Join('/', parts) : null;
			}
		}

		return null;

		// What is shown first comes first: the normal side, and what happens while a button is not pressed.
		ImmutableArray<string>? Find(ModifierDto? modifier, int depth)
		{
			if (depth > 8)
			{
				return null;
			}

			switch (modifier)
			{
				case CurveReferenceDto reference when ProfileIds.Comparer.Equals(reference.Curve, id):
					return [];
				case CurveReferenceDto reference:
					return Find(document.Curves?.GetValueOrDefault(reference.Curve), depth + 1);
				case BlendedCurveDto blend:
					return Find(blend.Normal, depth + 1) ?? In(ModifierSlots.Precision, blend.Precision);
				case WhenPressedDto pressed:
					return Find(pressed.NotPressed, depth + 1) ?? In(ModifierSlots.Pressed, pressed.Pressed);
				case AxisValueDto axis:
					return Find(axis.Modifier, depth + 1);
				case ModifierChainDto chain:
					return chain.Steps.OrEmpty().Select((step, index) => In(ModifierSlots.Step(index), step)).FirstOrDefault(static path => path is not null);
				default:
					return null;
			}

			ImmutableArray<string>? In(string part, ModifierDto? inner) => Find(inner, depth + 1) is { } rest ? rest.Insert(0, part) : null;
		}
	}

	private static IEnumerable<ModifierDto?> ModifiersOf(RouteDto route) => route switch
	{
		MergedAxisRouteDto merged => [merged.First.Modifier, merged.Second.Modifier, merged.Modifier],
		FineAxisRouteDto fine => [fine.Modifier, ..fine.SwitchAxes.OrEmpty()],
		SplitAxisRouteDto split => [split.Lower.Modifier, split.Upper.Modifier],
		_ => [RouteModifier.Get(route)],
	};

	private static bool Refers(ProfileDocument document, ModifierDto? modifier, string id, int depth)
	{
		// Entries that refer to each other in a circle are a problem the validator reports.
		if (depth > 8)
		{
			return false;
		}

		return modifier switch
		{
			CurveReferenceDto reference => ProfileIds.Comparer.Equals(reference.Curve, id)
			                               || In(document.Curves?.GetValueOrDefault(reference.Curve)),
			BlendedCurveDto blend => In(blend.Normal) || In(blend.Precision) || In(blend.FactorCurve) || blend.Factors.OrEmpty().Any(In),
			WhenPressedDto pressed => In(pressed.Pressed) || In(pressed.NotPressed),
			AxisValueDto axis => In(axis.Modifier),
			ModifierChainDto chain => chain.Steps.OrEmpty().Any(In),
			_ => false,
		};

		bool In(ModifierDto? inner) => Refers(document, inner, id, depth + 1);
	}
}

/// <summary>Positions of the input that stand in for the device.</summary>
/// <summary>What a blend reads from its lever, from 0 for the normal curve to 1 for the precision curve.</summary>
public static class BlendLever
{
	/// <param name="raw">Where the lever is, from -1 to 1 over its travel.</param>
	/// <param name="source">As the profile reads it, see <see cref="RouteReading.Lever(ProfileDocument,BlendedCurveDto)"/>.</param>
	public static double Read(double raw, AxisSourceDto source) => Math.Clamp(AxisMath.Normalize(raw, source), 0.0, 1.0);

	/// <summary>
	/// With its levers let go, which is also what a running profile makes of a lever whose device is gone or lacks it.
	/// That is not always 0: a lever can be engaged where it rests, or be read from the middle of its travel.
	/// </summary>
	/// <param name="raw">Where each lever is instead, from -1 to 1 over its travel.</param>
	public static double AtRest(ProfileDocument document, BlendedCurveDto blend, CustomKinds? kinds, Func<AxisSourceDto, double>? raw = null)
	{
		if (RouteReading.Lever(document, blend) is { } source)
		{
			return Read(raw?.Invoke(source) ?? DetailsInput.Rest(document, source, kinds), source);
		}

		// Several levers, or something between the lever and the blend: what the library makes of them, before the blend shapes it.
		var plain = blend with { Stateful = null, OffsetDecayMs = null, LeverSmoothingMs = null, FactorCurve = null, FactorLow = null, FactorHigh = null };
		if (RouteSimulation.For(document, plain, kinds) is not { } simulation)
		{
			return 0.0;
		}

		var simulator = raw is null ? simulation.Open() : simulation.Open(raw);

		simulator.Step(0.0, TimeSpan.Zero);
		return simulator.Blend() ?? 0.0;
	}
}

public static class DetailsInput
{
	public static string Key(AxisSourceDto source) => source switch
	{
		DeviceAxisSourceDto axis => $"{axis.Device.ToUpperInvariant()}/{axis.Axis}",
		MouseAxisSourceDto mouse => $"mouse:{mouse.Axis}",
		ComputedAxisSourceDto computed => Key(ComputedInputs.AsDevice(computed)),
		_ => string.Empty,
	};

	// Values go from -1 to 1, so these are 2 % and 5 % of the travel.
	internal const double AtEnd = 0.96;
	private const double AtCenter = 0.1;

	/// <summary>Where an axis seems to rest, from where it is now. Null in between, and without a value.</summary>
	public static NeutralKind? Detect(double? value) => value switch
	{
		<= -AtEnd => NeutralKind.Min,
		>= AtEnd => NeutralKind.Max,
		>= -AtCenter and <= AtCenter => NeutralKind.Center,
		_ => null,
	};

	/// <summary>Where the axis rests, from -1 to 1. Sliders are assumed to rest at their low end.</summary>
	/// <param name="kinds">Say whether a computed axis goes from 0 to 1. That one rests at its low end.</param>
	/// <param name="seen">For what shows the device itself: <see cref="LiveControl.SeenAtRest"/>. It counts if the profile doesn't say where the axis rests. A slider that was in the middle doesn't rest there: it stays wherever it is put.</param>
	public static double Rest(ProfileDocument document, AxisSourceDto source, CustomKinds? kinds, NeutralKind? seen = null)
	{
		if (source is ComputedAxisSourceDto computed)
		{
			return ComputedInputs.IsUncentered(document, kinds, computed.Source) ? -1.0 : 0.0;
		}

		if (source is not DeviceAxisSourceDto axis)
		{
			return 0.0;
		}

		if (ComputedInputs.IsAsDevice(axis))
		{
			return axis.Mode == AxisMode.Unsigned ? -1.0 : 0.0;
		}

		var axes = document.Devices?.GetValueOrDefault(axis.Device)?.Axes;
		var neutral = axes?.FirstOrDefault(entry => ProfileIds.Comparer.Equals(entry.Key, axis.Axis.ToString())).Value?.Neutral;
		return neutral switch
		{
			{ Kind: NeutralKind.Center } => 0.0,
			{ Kind: NeutralKind.Min } => -1.0,
			{ Kind: NeutralKind.Max } => 1.0,
			{ Value: { } value } => Math.Clamp(value, -1.0, 1.0),
			_ => seen switch
			{
				NeutralKind.Min => -1.0,
				NeutralKind.Max => 1.0,
				_ => axis.Axis is Axis.Slider1 or Axis.Slider2 ? -1.0 : 0.0,
			},
		};
	}

	/// <summary>The position of the input that gives this value after its settings: AxisMath backwards.</summary>
	public static double Raw(double value, AxisSourceDto source, double scale = 1.0, double offset = 0.0)
	{
		var normalized = (value - offset) / (scale == 0.0 ? 1.0 : scale);
		if (source is DeviceAxisSourceDto axis)
		{
			var deadzone = Math.Clamp(axis.Deadzone ?? 0.0, 0.0, 0.99);
			if (normalized != 0.0)
			{
				normalized = Math.CopySign(Math.Abs(normalized) * (1.0 - deadzone) + deadzone, normalized);
			}

			var unsigned = axis.Mode == AxisMode.Unsigned;
			if (axis.Invert == true)
			{
				normalized = unsigned ? 1.0 - normalized : -normalized;
			}

			if (unsigned)
			{
				normalized = normalized * 2.0 - 1.0;
			}
		}
		else if (source is MouseAxisSourceDto { Invert: true })
		{
			normalized = -normalized;
		}

		return Math.Clamp(normalized, -1.0, 1.0);
	}
}

public static class DetailsText
{
	/// <summary>Three decimals and a real minus sign, for values that only are shown.</summary>
	public static string Live(double value)
	{
		if (double.IsNaN(value))
		{
			return "–";
		}

		var text = Math.Abs(value).ToString("0.000", CultureInfo.InvariantCulture);
		return value < 0.0 && text != "0.000" ? "−" + text : text;
	}

	public static string Short(double value) => Number(value).Replace('-', '−');

	/// <summary>As a number field and the SVG attributes need it.</summary>
	public static string Number(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

	public static string Mode(LayerDto layer) => layer.Name ?? (ProfileIds.IsMain(layer.Id) ? "Main" : layer.Id);
}
