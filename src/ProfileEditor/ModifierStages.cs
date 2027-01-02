using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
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

	/// <summary>Moves the levers of a blend to where it reads a value. If something is between a lever and the blend, that still changes it.</summary>
	public void Pull(BlendedCurveDto blend, double value)
	{
		foreach (var lever in blend.Factors.OrEmpty().OfType<AxisValueDto>())
		{
			Move(lever.Source, value);
		}
	}

	public StageInputs Inputs => new(Raw, Held.Contains);

	public bool IsHeld(WhenPressedDto pressed) => pressed.Buttons.OrEmpty().Any(Held.Contains);

	public void Hold(WhenPressedDto pressed, bool held)
	{
		foreach (var button in pressed.Buttons.OrEmpty())
		{
			_ = held ? Held.Add(button) : Held.Remove(button);
		}
	}

	// Which step of a list is selected, by the key of the list. The first one if there is nothing here.
	private readonly Dictionary<string, int> _Steps = [];

	/// <summary>The lists whose graph shows the result of all steps, by the key of the list.</summary>
	public HashSet<string> AllSteps { get; } = [];

	/// <summary>The key of the list that the menu of a step is for. Several can be shown at the same time, one inside a step of another.</summary>
	public string? MenuSteps { get; set; }

	/// <summary>The step that the menu is about if it isn't the selected one. That stays selected, so that the list inside it is still there to move to.</summary>
	public int? MenuIndex { get; set; }

	/// <summary>Which step of a list is selected. -1 if it has none.</summary>
	public int StepOf(string key, int count) => Math.Min(_Steps.GetValueOrDefault(key), count - 1);

	public void SelectStep(string key, int step) => _Steps[key] = step;

	/// <summary>A list begins where there was a single modifier, see <see cref="StepEdits.Start"/>. Its new step is selected and has the focus.</summary>
	/// <param name="step">0 if it is no list.</param>
	public void BeginSteps(string key, int step)
	{
		if (step > 0)
		{
			SelectStep(key, step);
			AllSteps.Remove(key);
			Lists.Begin(key);
		}
	}

	/// <summary>The lists that are shown.</summary>
	public ShownStepLists Lists { get; } = new();

	/// <summary>A list has other steps.</summary>
	/// <param name="key">The key of the list.</param>
	/// <param name="edit">What was done.</param>
	/// <param name="count">How many steps are left. A single one takes the place of the list.</param>
	public void StepsChanged(string key, StepEdits.Edit edit, int count)
	{
		MenuIndex = null;
		MoveSteps(key, edit.Place);
		SelectStep(key, edit.Selected);
		if (count == 1)
		{
			_Steps.Remove(key);
			AllSteps.Remove(key);
			var only = ModifierStages.KeyOfStep(key, 0);
			Rename(other => other == only || other.StartsWith(only + "-", StringComparison.Ordinal) ? key + other[only.Length..] : other);
		}
	}

	/// <summary>The steps of a list have other places now. What is shown inside each of them goes along.</summary>
	/// <param name="key">The key of the list.</param>
	/// <param name="place">Where the step of a place is now. -1 if it is gone.</param>
	private void MoveSteps(string key, Func<int, int> place)
	{
		var start = key + ModifierStages.StepKey;
		Rename(Moved);

		string? Moved(string other)
		{
			if (!other.StartsWith(start, StringComparison.Ordinal))
			{
				return other;
			}

			var rest = other[start.Length..];
			var end = rest.IndexOf('-') is >= 0 and var dash ? dash : rest.Length;
			return !int.TryParse(rest.AsSpan(0, end), NumberStyles.None, CultureInfo.InvariantCulture, out var step) ? other
				: place(step) is >= 0 and var at ? $"{ModifierStages.KeyOfStep(key, at)}{rest[end..]}"
				: null;
		}
	}

	/// <param name="renamed">The new key of a part. Null if it is gone.</param>
	private void Rename(Func<string, string?> renamed)
	{
		In(Precision);
		In(AllSteps);
		var steps = _Steps.ToList();
		_Steps.Clear();
		foreach (var (list, step) in steps)
		{
			if (renamed(list) is { } moved)
			{
				_Steps[moved] = step;
			}
		}

		void In(HashSet<string> keys)
		{
			List<string> moved = [..keys.Select(renamed).OfType<string>()];
			keys.Clear();
			keys.UnionWith(moved);
		}
	}

	/// <summary>Shows the parts on the way to one that a link names, see <see cref="StageRequest"/>.</summary>
	public void Open(ProfileDocument document, ModifierDto? modifier, ReadOnlySpan<string> path, string key = "")
	{
		var (node, _) = ModifierStages.Resolve(document, modifier);
		switch (node)
		{
			case ModifierChainDto chain:
				for (var step = 0; path is [var part, ..] && step < chain.Steps.OrEmpty().Length; step++)
				{
					if (part == ModifierSlots.Step(step))
					{
						SelectStep(key, step);
						AllSteps.Remove(key);
						Open(document, chain.Steps[step], path[1..], ModifierStages.KeyOfStep(key, step));
						break;
					}
				}

				break;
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
		modifier is null || double.IsNaN(value) ? value : Run(document, modifier, value, inputs, kinds, simulator => simulator.Stages(value).Modified);

	/// <summary>What comes out of each step of a list.</summary>
	/// <returns>NaN from the first one on that isn't known. One that doesn't care for its input can be known again.</returns>
	public static ImmutableArray<double> Steps(ProfileDocument document, ModifierChainDto list, double value, StageInputs inputs, CustomKinds? kinds)
	{
		var steps = list.Steps.OrEmpty();
		var outputs = ImmutableArray.CreateBuilder<double>(steps.Length);
		for (var count = 1; count <= steps.Length; count++)
		{
			outputs.Add(Apply(document, First(document, list, steps, count, areFlat: false), value, inputs, kinds));
		}

		return outputs.MoveToImmutable();
	}

	private static readonly ConditionalWeakTable<ProfileDocument, Dictionary<(ModifierDto List, bool AreFlat), ModifierDto?[]>> _First = new();

	/// <summary>The first steps of a list as a list of their own. Always the same one for a document, because the simulations are kept by their modifier.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="list">What the steps are those of.</param>
	/// <param name="steps">All of them.</param>
	/// <param name="count">How many.</param>
	/// <param name="areFlat">The steps are those that run, see <see cref="ModifierChains.StepsThatRun"/>.</param>
	public static ModifierDto First(ProfileDocument document, ModifierDto list, ImmutableArray<ModifierDto> steps, int count, bool areFlat)
	{
		if (count == steps.Length)
		{
			return list;
		}

		var known = _First.GetValue(document, static _ => []);
		if (!known.TryGetValue((list, areFlat), out var found) || found.Length != steps.Length)
		{
			known[(list, areFlat)] = found = new ModifierDto?[steps.Length];
		}

		return found[count] ??= new ModifierChainDto { Steps = steps[..count] };
	}

	/// <summary>What a modifier gives for inputs from -1 to 1 in even steps. NaN where that depends on a part that the page can't run.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="modifier">Null is a straight line.</param>
	/// <param name="value">Where the input is now, for what a stateful part holds.</param>
	/// <param name="inputs">Where the other controls are.</param>
	/// <param name="kinds">The custom types.</param>
	/// <param name="outputs">One for each input.</param>
	public static void Sweep(ProfileDocument document, ModifierDto? modifier, double value, StageInputs inputs, CustomKinds? kinds, Span<double> outputs)
	{
		outputs.Fill(double.NaN);
		if (RouteSimulation.WithStandIns(document, modifier, kinds) is not { } simulation || !Sweep(-1.0, outputs))
		{
			return;
		}

		Span<double> others = stackalloc double[outputs.Length];
		Sweep(1.0, others);
		for (var index = 0; index < outputs.Length; index++)
		{
			outputs[index] = outputs[index] == others[index] ? outputs[index] : double.NaN;
		}

		bool Sweep(double unknown, Span<double> into)
		{
			var simulator = simulation.Open(inputs.Raw);
			inputs.Hold(simulator);
			var hasUnknown = simulator.SetAxis(SimulatedUnknown.Instance, unknown);
			simulator.Step(0.0, Settle);
			simulator.Step(double.IsNaN(value) ? 0.0 : value, TimeSpan.Zero);
			simulation.Sweep(simulator, into);
			return hasUnknown;
		}
	}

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

	/// <summary>The same as it goes into the modifier of the merged axis. Nothing is limited before that.</summary>
	public static double Together(MergeMode mode, double first, double second) =>
		double.IsNaN(first) || double.IsNaN(second) ? double.NaN : MergeMath.Combine(mode, first, second);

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
	public const string StepKey = "-step";
	public const string LeverCurveKey = "-lever-curve";

	/// <param name="key">That of the list.</param>
	/// <param name="step">From 0.</param>
	public static string KeyOfStep(string key, int step) => string.Create(CultureInfo.InvariantCulture, $"{key}{StepKey}{step}");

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

	/// <summary>Whether a modifier has something in it whose numbers can be changed while the profile runs.</summary>
	public static bool CanTune(ProfileDocument document, ModifierDto? modifier, int depth = 0)
	{
		return depth <= 8 && Resolve(document, modifier).Modifier switch
		{
			CurveDto or BlendedCurveDto or SmoothingDto or PointCurveDto or RoundDeadzoneDto or TrimDto => true,
			WhenPressedDto pressed => In(pressed.Pressed) || In(pressed.NotPressed),
			AxisValueDto axis => In(axis.Modifier),
			ModifierChainDto chain => chain.Steps.OrEmpty().Any(In),
			_ => false,
		};

		bool In(ModifierDto? inner) => CanTune(document, inner, depth + 1);
	}

	/// <summary>The entry of the lists of modifiers that does <see cref="Smoothed"/>.</summary>
	public const string AddSmoothing = "+smooth";

	/// <summary>What is there, and then a smoothing. A straight line doesn't stay in front of it.</summary>
	/// <param name="current">As it is in its place: a shared one stays shared.</param>
	/// <returns>The modifier, and which of its steps the smoothing is. 0 if it is no list.</returns>
	public static (ModifierDto Modifier, int Step) Smoothed(ModifierDto? current) => Followed(current, new SmoothingDto());

	/// <summary>The same with any other modifier after what is there.</summary>
	public static (ModifierDto Modifier, int Step) Followed(ModifierDto? current, ModifierDto added) => current switch
	{
		ModifierChainDto { Name: null } chain => (chain with { Steps = chain.Steps.OrEmpty().Add(added) }, chain.Steps.OrEmpty().Length),
		_ => StepEdits.Start(current, added),
	};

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
		SmoothingDto smoothing => smoothing.Name ?? SmoothingFields.Name,
		WhenPressedDto pressed => pressed.Name ?? $"Only while {Buttons(pressed, text)}",
		AxisValueDto other => other.Name ?? $"Value of {text.Source(other.Source).Name}",
		ModifierChainDto => RouteModifier.Shape(document, modifier),
		CustomModifierDto custom => custom.Name ?? CustomText.Name(custom.Type),
		IUnsupportedDto unsupported => unsupported.Description,
		_ => modifier.Name ?? AxisModifierFields.NameOf(modifier) ?? "Modifier",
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
		(MergedAxisRouteDto merged, ModifierSlots.Result) => merged.Modifier,
		(MergedAxisRouteDto merged, _) => merged.First.Modifier,
		(FineAxisRouteDto fine, _) => fine.Modifier,
		(SplitAxisRouteDto split, ModifierSlots.Upper) => split.Upper.Modifier,
		(SplitAxisRouteDto split, _) => split.Lower.Modifier,
		_ => RouteModifier.Get(route),
	};

	public static RouteDto Set(RouteDto route, string slot, ModifierDto? modifier) => (route, slot) switch
	{
		(MergedAxisRouteDto merged, ModifierSlots.Second) => merged with { Second = merged.Second with { Modifier = modifier } },
		(MergedAxisRouteDto merged, ModifierSlots.Result) => merged with { Modifier = modifier },
		(MergedAxisRouteDto merged, _) => merged with { First = merged.First with { Modifier = modifier } },
		(FineAxisRouteDto fine, _) => fine with { Modifier = modifier },
		(SplitAxisRouteDto split, ModifierSlots.Upper) => split with { Upper = split.Upper with { Modifier = modifier } },
		(SplitAxisRouteDto split, _) => split with { Lower = split.Lower with { Modifier = modifier } },
		_ => RouteModifier.Set(route, modifier),
	};

	/// <summary>The path of the place in the file, for the problems that the profile has there.</summary>
	public static string Path(ProfileDocument document, RouteDto route, string slot)
	{
		var index = document.Routes.OrEmpty().IndexOf(route).ToString(CultureInfo.InvariantCulture);
		return $"routes[{index}].{string.Join('.', ModifierSlots.PathOf(route, slot))}";
	}
}
