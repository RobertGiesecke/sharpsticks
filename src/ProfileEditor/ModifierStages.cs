using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the page pretends about the controls a modifier reads, while it shows what the modifier does.</summary>
/// <param name="Raw">Where an axis is, from -1 to 1 over its travel.</param>
/// <param name="IsHeld">Whether a button counts as held.</param>
public sealed record StageInputs(Func<AxisSourceDto, double> Raw, Func<ButtonSourceDto, bool> IsHeld)
{
	public static readonly StageInputs AtRest = new(static _ => 0.0, static _ => false);

	/// <summary>Presses the buttons of a simulator with stand-ins, and lets go of all others.</summary>
	public void Hold(AxisSimulator simulator)
	{
		foreach (var source in simulator.ButtonSources)
		{
			simulator.SetButton(source, source is SimulatedButton button && IsHeld(button.Source));
		}
	}
}

/// <summary>Which parts of the modifiers of a route the details show, and where the page pretends its controls are.</summary>
public sealed class StageView
{
	/// <summary>The buttons that count as held: those of a part "only while" whose held side is shown.</summary>
	public HashSet<ButtonSourceDto> Held { get; } = [];

	/// <summary>The blends that show their precision side, by the key of the part.</summary>
	public HashSet<string> Precision { get; } = [];

	/// <summary>Where an axis is, from -1 to 1 over its travel.</summary>
	public required Func<AxisSourceDto, double> Raw { get; init; }

	/// <summary>What another axis gives, as a modifier reads it.</summary>
	public required Func<AxisSourceDto, double> Read { get; init; }

	/// <summary>Moves another axis to where a modifier reads a value.</summary>
	public required Action<AxisSourceDto, double> Move { get; init; }

	public StageInputs Inputs => new(Raw, Held.Contains);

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
				Open(document, held ? ModifierStages.WhenHeld(pressed) : pressed.NotPressed, held ? path[1..] : path, key + (held ? ModifierStages.HeldKey : ModifierStages.ElseKey));
				break;
			case AxisValueDto other:
				Open(document, other.Modifier, path, key + ModifierStages.AxisKey);
				break;
		}
	}
}

/// <summary>What a modifier of any kind gives, from the library's simulator: the modifiers here are those of a running profile.</summary>
public static class StageMath
{
	// Long enough for a smoothed lever to arrive.
	private static readonly TimeSpan Settle = TimeSpan.FromSeconds(60);

	/// <returns>NaN if it depends on a part that the page can't run, such as a custom modifier.</returns>
	public static double Apply(ProfileDocument document, ModifierDto? modifier, double value, StageInputs inputs, CustomKinds? kinds = null) =>
		modifier is null ? value : Run(document, modifier, value, inputs, kinds, simulator => simulator.Stages(value).Modified);

	/// <summary>The share of the precision side of a blend, from 0 to 1.</summary>
	public static double Share(ProfileDocument document, BlendedCurveDto blend, StageInputs inputs, CustomKinds? kinds = null) =>
		Run(document, blend, 0.0, inputs, kinds, static simulator => simulator.Blend() ?? double.NaN);

	private static double Run(ProfileDocument document, ModifierDto modifier, double value, StageInputs inputs, CustomKinds? kinds, Func<AxisSimulator, double> read)
	{
		if (RouteSimulation.WithStandIns(document, modifier, kinds) is not { } simulation)
		{
			return double.NaN;
		}

		var simulator = Open();

		// What the page can't run may give anything. Only where that makes no difference is there a value to show,
		// such as in a blend whose other side applies alone.
		if (!simulator.SetAxis(SimulatedUnknown.Instance, -1.0))
		{
			return Settled(simulator);
		}

		var low = Settled(simulator);
		simulator = Open();
		simulator.SetAxis(SimulatedUnknown.Instance, 1.0);
		return Settled(simulator) == low ? low : double.NaN;

		AxisSimulator Open()
		{
			var opened = simulation.Open(inputs.Raw);
			inputs.Hold(opened);
			return opened;
		}

		// As in a profile that has run with these controls for long: a stateful part holds nothing.
		double Settled(AxisSimulator settled)
		{
			settled.Step(0.0, Settle);
			settled.Step(value, TimeSpan.Zero);
			return read(settled);
		}
	}

	private static readonly OutputAxisBinding _Coarse = new(1, Axis.X);
	private static readonly OutputAxisBinding _Fine = new(1, Axis.Y);

	/// <summary>An input that is what it is set to, also beyond -1 and 1.</summary>
	private sealed record Value(int Index) : IAxisSource
	{
		public void FillDevices(ICollection<int> deviceIds)
		{
		}
	}

	/// <summary>Two values, each after its own curve, combined by the library's merge.</summary>
	/// <returns>What the output shows of it.</returns>
	public static double Merge(MergeMode mode, double first, double second)
	{
		if (double.IsNaN(first) || double.IsNaN(second))
		{
			return double.NaN;
		}

		var simulator = new AxisSimulator(new Value(0).MergeWith(new Value(1), new() { OutputBinding = _Coarse, Mode = mode }));
		simulator.SetAxis(new Value(1), second);
		return simulator.Stages(first).Output;
	}

	/// <summary>Which of the two outputs of a fine axis gets a value, as the library decides it for one that comes from the center.</summary>
	/// <param name="fine">The route.</param>
	/// <param name="value">What comes out of its curve.</param>
	/// <param name="lever">How far its levers are pulled, from 0 to 1. Null if it has none.</param>
	public static (double Coarse, double Fine) Split(FineAxisRouteDto fine, double value, double? lever)
	{
		if (double.IsNaN(value) || lever is double.NaN)
		{
			return (double.NaN, double.NaN);
		}

		var usual = new FineAxisOptions { CoarseAxis = _Coarse, FineAxis = _Fine, FineAxisScale = fine.FineScale };
		try
		{
			var parts = new AxisBinding(1, Axis.X).RouteWithFineAxis(usual with
			{
				SwitchAxes = lever is null ? [] : [SimulatedLever.Instance],
				SwitchThreshold = fine.SwitchThreshold ?? usual.SwitchThreshold,
				Overflow = fine.Overflow ?? usual.Overflow,
				FineDeadzone = fine.FineDeadzone ?? usual.FineDeadzone,
				Hysteresis = fine.Hysteresis ?? usual.Hysteresis,
			}).GetRoutes().OfType<AxisRoute>().ToArray();
			var simulator = new AxisSimulator(parts);
			simulator.SetAxis(SimulatedLever.Instance, lever ?? 0.0);
			Span<double> outputs = stackalloc double[2];
			simulator.Step(0.0, TimeSpan.Zero, outputs);
			simulator.Step(value, TimeSpan.Zero, outputs);
			return (outputs[0], outputs[1]);
		}
		// A number that the library refuses, while it is being typed. The list of problems says so.
		catch (InvalidOperationException)
		{
			return (double.NaN, double.NaN);
		}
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

	/// <summary>
	/// The modifier applies as it is while the button isn't held. While it is, another one applies, a straight line at
	/// first. That one is in the file: without it the button would change nothing, see <see cref="WhenHeld"/>.
	/// </summary>
	public static WhenPressedDto WhileHeld(ModifierDto? current, ButtonSourceDto button) => new() { Buttons = [button], Pressed = new CurveDto(), NotPressed = current };

	/// <summary>What applies while the button is held. If the file doesn't say, that is what applies without it.</summary>
	public static ModifierDto? WhenHeld(WhenPressedDto pressed) => pressed.Pressed ?? pressed.NotPressed;

	public static WhenPressedDto WithSide(WhenPressedDto pressed, bool held, ModifierDto? side) =>
		held ? pressed with { Pressed = side ?? new CurveDto() } : pressed with { NotPressed = side };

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
		ModifierChainDto => RouteModifier.Shape(document, modifier),
		CustomModifierDto custom => custom.Name ?? CustomText.Name(custom.Type),
		IUnsupportedDto unsupported => unsupported.Description,
		_ => "Modifier",
	};

	public static string Buttons(WhenPressedDto pressed, RouteText text) =>
		pressed.Buttons.OrEmpty() is { Length: > 0 } buttons ? string.Join(" or ", buttons.Select(button => text.Source(button).Name)) : "a button";

	/// <summary>The names of the levers of a blend or of a fine axis.</summary>
	public static string LeverNames(ImmutableArray<ModifierDto> levers, RouteText text) =>
		levers.IsEmpty ? "Lever" : string.Join(" / ", levers.Select(lever => lever is AxisValueDto axis ? text.Source(axis.Source).Name : "Lever"));

	/// <summary>The blends in a modifier, from the outside in, also the shared ones.</summary>
	public static IEnumerable<BlendedCurveDto> Blends(ProfileDocument document, ModifierDto? modifier, int depth = 0)
	{
		// A shared one can lead to itself. The list of problems says so.
		if (depth > 6)
		{
			return [];
		}

		return Resolve(document, modifier).Modifier switch
		{
			BlendedCurveDto blend => [blend, ..Blends(document, blend.Normal, depth + 1), ..Blends(document, blend.Precision, depth + 1)],
			WhenPressedDto pressed => [..Blends(document, pressed.Pressed, depth + 1), ..Blends(document, pressed.NotPressed, depth + 1)],
			AxisValueDto other => Blends(document, other.Modifier, depth + 1),
			ModifierChainDto chain => [..chain.Steps.OrEmpty().SelectMany(step => Blends(document, step, depth + 1))],
			_ => [],
		};
	}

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
