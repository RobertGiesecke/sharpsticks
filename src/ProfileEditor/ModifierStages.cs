using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the page pretends about the controls a modifier reads, while it shows what the modifier does.</summary>
/// <param name="Read">What another axis gives, as the modifier reads it.</param>
/// <param name="IsHeld">Whether the buttons of a modifier count as held.</param>
public sealed record StageInputs(Func<AxisSourceDto, double> Read, Func<WhenPressedDto, bool> IsHeld)
{
	public static readonly StageInputs AtRest = new(static _ => 0.0, static _ => false);
}

/// <summary>Which parts of the modifiers of a route the details show, and where the page pretends its controls are.</summary>
public sealed class StageView
{
	/// <summary>The buttons that count as held: those of a part "only while" whose held side is shown.</summary>
	public HashSet<ButtonSourceDto> Held { get; } = [];

	/// <summary>The blends that show their precision side, by the key of the part.</summary>
	public HashSet<string> Precision { get; } = [];

	/// <summary>What another axis gives, as a modifier reads it.</summary>
	public required Func<AxisSourceDto, double> Read { get; init; }

	/// <summary>Moves another axis to where a modifier reads a value.</summary>
	public required Action<AxisSourceDto, double> Move { get; init; }

	public StageInputs Inputs => new(Read, pressed => pressed.Buttons.OrEmpty().Any(Held.Contains));

	public bool IsHeld(WhenPressedDto pressed) => pressed.Buttons.OrEmpty().Any(Held.Contains);

	public void Hold(WhenPressedDto pressed, bool held)
	{
		foreach (var button in pressed.Buttons.OrEmpty())
		{
			_ = held ? Held.Add(button) : Held.Remove(button);
		}
	}

	/// <summary>Shows the parts on the way to one that a link names, see <see cref="StageRequest"/>.</summary>
	public void Open(ProfileDocument document, ModifierDto? modifier, ReadOnlySpan<string> path, string key = "")
	{
		var (node, _) = ModifierStages.Resolve(document, modifier);
		switch (node)
		{
			case BlendedCurveDto blend:
				var precision = path is [ModifierSlots.Precision, ..];
				_ = precision ? Precision.Add(key) : Precision.Remove(key);
				Open(document, precision ? blend.Precision : blend.Normal, precision ? path[1..] : path, key + (precision ? ModifierStages.PrecisionKey : ModifierStages.NormalKey));
				break;
			case WhenPressedDto pressed:
				var held = path is [ModifierSlots.Pressed, ..];
				Hold(pressed, held);
				Open(document, held ? pressed.Pressed : pressed.NotPressed, held ? path[1..] : path, key + (held ? ModifierStages.HeldKey : ModifierStages.ElseKey));
				break;
			case AxisValueDto other:
				Open(document, other.Modifier, path, key + ModifierStages.AxisKey);
				break;
		}
	}
}

/// <summary>Works out what a modifier of any kind gives, as far as the page can.</summary>
public static class StageMath
{
	// The parts of a broken profile can form a circle through the shared entries.
	private const int MaxDepth = 16;

	//TODO: use the library's AxisSimulator once it exists (library design, section 7, "Plotting without a runtime").
	// Without it a stateful blend has no held offset here, and a custom modifier has no value.
	/// <returns>NaN if a part of it can't be worked out here: a custom modifier, or one the script export didn't write.</returns>
	public static double Apply(ProfileDocument document, ModifierDto? modifier, double value, StageInputs inputs, int depth = 0)
	{
		if (depth > MaxDepth)
		{
			return double.NaN;
		}

		switch (modifier)
		{
			case null:
				return value;
			case CurveDto curve:
				return Curves.Runtime(Curves.ToCurve(curve)).Apply(value, null!, ApplyMode.Peek);
			case CurveReferenceDto reference:
				return document.Curves?.GetValueOrDefault(reference.Curve) is { } shared ? Apply(document, shared, value, inputs, depth + 1) : double.NaN;
			case BlendedCurveDto blend:
				var share = Share(document, blend, inputs, depth + 1);
				var normal = Apply(document, blend.Normal, value, inputs, depth + 1);
				// A side that takes no part doesn't have to be known.
				return share switch
				{
					0.0 => normal,
					1.0 => Apply(document, blend.Precision, value, inputs, depth + 1),
					_ => normal * (1.0 - share) + Apply(document, blend.Precision, value, inputs, depth + 1) * share,
				};
			case WhenPressedDto pressed:
				return Apply(document, inputs.IsHeld(pressed) ? pressed.Pressed : pressed.NotPressed, value, inputs, depth + 1);
			case AxisValueDto other:
				return other.Source is IUnsupportedDto ? double.NaN : Apply(document, other.Modifier, inputs.Read(other.Source), inputs, depth + 1);
			default:
				return double.NaN;
		}
	}

	/// <summary>The share of the precision side of a blend, from 0 to 1: the largest of what its levers give.</summary>
	public static double Share(ProfileDocument document, BlendedCurveDto blend, StageInputs inputs, int depth = 0)
	{
		var lever = 0.0;
		foreach (var factor in blend.Factors.OrEmpty())
		{
			lever = Math.Max(lever, Apply(document, factor, 0.0, inputs, depth + 1));
		}

		lever = Math.Clamp(lever, 0.0, 1.0);
		if (blend.FactorCurve is { } curve)
		{
			lever = Math.Clamp(Apply(document, curve, lever, inputs, depth + 1), 0.0, 1.0);
		}

		var low = blend.FactorLow ?? 0.0;
		return double.IsNaN(lever) ? double.NaN : low + ((blend.FactorHigh ?? 1.0) - low) * lever;
	}
}

/// <summary>Makes and takes apart the modifiers that have other modifiers inside.</summary>
public static class ModifierStages
{
	// What the ids of the elements of a part end with, after those of the parts around it.
	public const string NormalKey = "-normal";
	public const string PrecisionKey = "-precision";
	public const string HeldKey = "-held";
	public const string ElseKey = "-else";
	public const string AxisKey = "-axis";

	/// <summary>The entry of the shared modifiers a modifier stands for, and its id. The modifier itself if it is no reference.</summary>
	public static (ModifierDto? Modifier, string? SharedId) Resolve(ProfileDocument document, ModifierDto? modifier) =>
		modifier is CurveReferenceDto reference ? (document.Curves?.GetValueOrDefault(reference.Curve), reference.Curve) : (modifier, null);

	/// <summary>The modifier applies as it is while the button isn't held. While it is, another one applies, a straight line at first.</summary>
	public static WhenPressedDto WhileHeld(ModifierDto? current, ButtonSourceDto button) => new() { Buttons = [button], NotPressed = current };

	/// <summary>The value of another axis in place of what comes in.</summary>
	public static AxisValueDto ValueOf(AxisSourceDto source) => new() { Source = source };

	/// <summary>What is left when the button no longer matters: what applied while it wasn't held.</summary>
	public static ModifierDto? WithoutButtons(WhenPressedDto pressed) => pressed.NotPressed;

	public static WhenPressedDto WithButton(WhenPressedDto pressed, int index, ButtonSourceDto? button)
	{
		var buttons = pressed.Buttons.OrEmpty();
		return pressed with
		{
			Buttons = button is null ? buttons.RemoveAt(index) : index < buttons.Length ? buttons.SetItem(index, button) : buttons.Add(button),
		};
	}

	/// <summary>A side of a blend is never missing in the file: a straight line is a curve that sets nothing.</summary>
	public static BlendedCurveDto WithSide(BlendedCurveDto blend, bool precision, ModifierDto? side) =>
		precision ? blend with { Precision = side ?? new CurveDto() } : blend with { Normal = side ?? new CurveDto() };

	/// <summary>A few words for a modifier where it is one choice among others.</summary>
	public static string Name(ProfileDocument document, ModifierDto? modifier, RouteText text) => modifier switch
	{
		null => "Linear",
		CurveDto curve when curve == new CurveDto() => "Linear",
		CurveDto curve => curve.Name ?? "Own curve",
		CurveReferenceDto reference => document.Curves?.GetValueOrDefault(reference.Curve) is { } shared ? SharedModifiers.Name(document, shared) : "Missing curve",
		BlendedCurveDto blend => blend.Name ?? "Own blend",
		WhenPressedDto pressed => pressed.Name ?? $"Only while {Buttons(pressed, text)}",
		AxisValueDto other => other.Name ?? $"Value of {text.Source(other.Source).Name}",
		CustomModifierDto custom => custom.Name ?? CustomText.Name(custom.Type),
		IUnsupportedDto unsupported => unsupported.Description,
		_ => "Modifier",
	};

	public static string Buttons(WhenPressedDto pressed, RouteText text) =>
		pressed.Buttons.OrEmpty() is { Length: > 0 } buttons ? string.Join(" or ", buttons.Select(button => text.Source(button).Name)) : "a button";

	/// <summary>The modifier of a route in one of its places, see <see cref="ModifierSlots"/>.</summary>
	public static ModifierDto? Get(RouteDto route, string slot) => (route, slot) switch
	{
		(MergedAxisRouteDto merged, ModifierSlots.Second) => merged.Second.Modifier,
		(MergedAxisRouteDto merged, _) => merged.First.Modifier,
		(FineAxisRouteDto fine, _) => fine.Modifier,
		_ => RouteModifier.Get(route),
	};

	public static RouteDto Set(RouteDto route, string slot, ModifierDto? modifier) => (route, slot) switch
	{
		(MergedAxisRouteDto merged, ModifierSlots.Second) => merged with { Second = merged.Second with { Modifier = modifier } },
		(MergedAxisRouteDto merged, _) => merged with { First = merged.First with { Modifier = modifier } },
		(FineAxisRouteDto fine, _) => fine with { Modifier = modifier },
		_ => RouteModifier.Set(route, modifier),
	};

	/// <summary>The path of the place in the file, for the problems that the profile has there.</summary>
	public static string Path(ProfileDocument document, RouteDto route, string slot)
	{
		var index = document.Routes.OrEmpty().IndexOf(route).ToString(System.Globalization.CultureInfo.InvariantCulture);
		return route is MergedAxisRouteDto ? $"routes[{index}].{(slot == ModifierSlots.Second ? "second" : "first")}.modifier" : $"routes[{index}].modifier";
	}
}
