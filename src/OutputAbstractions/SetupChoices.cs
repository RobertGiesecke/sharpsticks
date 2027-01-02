using System.ComponentModel;
using System.Reflection;

namespace SharpSticks.OutputAbstractions;

// Sources that may choose something, but may not press anything, see ChoosesOnlyAttribute. The profiles find the same in
// what they have stored, see ProfileValidator.Choosing there. This is for a setup in code.
internal sealed partial class SetupCircles
{
	/// <summary>What a source with the mark would press.</summary>
	/// <param name="reads">What the runtime saw while it was made.</param>
	/// <returns>Null if there is nothing wrong.</returns>
	public string? FindPressedWithoutLeave(SourceReads reads)
	{
		// Nearly all setups end here.
		if (!AllInputs().Concat(reads.All.Select(static read => read.Read)).Any(static source => source is not null && MarkOf(source) is not null))
		{
			return null;
		}

		var inputs = reads.All.Where(static read => read.Reader is not IRoute).ToLookup(static read => read.Reader, static read => read.Read);
		foreach (var entry in Routes)
		{
			var what = entry.Route is ButtonMacroRoute ? "can't start a macro" : "can't be the input of a route";
			foreach (var source in InputsOf(entry.Route))
			{
				if (WhyNot(source, what) is { } reason)
				{
					return reason;
				}
			}
		}

		foreach (var cycle in Cycles)
		{
			if (WhyNotSwitch(cycle.Source, cycle.Layers, Holds.Length, isHold: false) is { } reason)
			{
				return reason;
			}
		}

		foreach (var back in Backs)
		{
			if (WhyNotSwitch(back.Source, [..Choosable().Select(layer => (LayerReference)Layers[layer])], Holds.Length, isHold: false) is { } reason)
			{
				return reason;
			}
		}

		for (var index = 0; index < Holds.Length; index++)
		{
			if (WhyNotSwitch(Holds[index].Source, [Holds[index].Layer], index, isHold: true) is { } reason)
			{
				return reason;
			}
		}

		return null;

		string? WhyNotSwitch(IButtonSource source, ImmutableArray<LayerReference> layers, int hold, bool isHold) => WhyNot(source, string.Empty) is null
			? null
			: layers.SelectMany(layer => StepsBySwitching(LayerId(layer), hold, isHold)).FirstOrDefault() is { } problem ? WhyNot(source, problem) : null;

		string? WhyNot(object source, string what)
		{
			if (MarkedBehind(source, []) is not { } marked)
			{
				return null;
			}

			// What is made from it has no name of its own in code.
			var used = source is ComputedAxisBinding binding ? binding.Source : source;
			var name = used.Equals(marked) ? $"'{NameOf(marked)}'" : $"What comes from '{NameOf(marked)}'";
			return MarkOf(marked)!.Reason is { } reason ? $"{name} {what}. {reason}" : $"{name} can't press anything, so it {what}.";
		}

		// It can't lead back to itself: the runtime has refused that already.
		object? MarkedBehind(object source, HashSet<object> seen)
		{
			if (source is ComputedAxisBinding binding)
			{
				return MarkedBehind(binding.Source, seen);
			}

			if (!seen.Add(source))
			{
				return null;
			}

			if (MarkOf(source) is not null)
			{
				return source;
			}

			// Whoever can switch a layer would otherwise press something by way of it.
			return (source is LayerState state ? SwitchesOf(LayerId(state.Layer)) : inputs[source]).Select(read => MarkedBehind(read, seen)).FirstOrDefault(static found => found is not null);
		}
	}

	private IEnumerable<object?> AllInputs() => Routes.SelectMany(static entry => InputsOf(entry.Route)).Concat(Cycles.Select(static cycle => cycle.Source)).Concat(Holds.Select(static hold => hold.Source)).Concat(Backs.Select(static back => back.Source));

	/// <summary>What a route is worked by. What only decides how it does it, such as the lever of a blend, is not among them.</summary>
	private static IEnumerable<object> InputsOf(IRoute route)
	{
		if (SourceOf(route) is { } source)
		{
			yield return source;
		}

		if (route is AxisRoute { Modifier: MergeAxesModifier merged })
		{
			yield return merged.Second;
		}
	}

	/// <summary>The controls that make a layer active, or one that is based on it.</summary>
	private IEnumerable<object> SwitchesOf(int layer) =>
	[
		..Cycles.Where(cycle => cycle.Layers.Any(one => WithBases(LayerId(one)).Contains(layer))).Select(static cycle => cycle.Source),
		..Holds.Where(hold => WithBases(LayerId(hold.Layer)).Contains(layer)).Select(static hold => hold.Source),
		..Backs.Where(_ => Choosable().Any(one => WithBases(one).Contains(layer))).Select(static back => back.Source),
	];

	private static ChoosesOnlyAttribute? MarkOf(object source) => (source is ComputedAxisBinding binding ? binding.Source : source).GetType().GetCustomAttribute<ChoosesOnlyAttribute>();

	private static string NameOf(object marked) => DeclaredNames.Find(marked) is { Length: > 0 } declared ? declared : marked.GetType().GetCustomAttribute<DisplayNameAttribute>()?.DisplayName is { Length: > 0 } name ? name : marked.GetType().Name;

	/// <summary>The steps that run when this layer starts because of a control, or when another one ends because of it.</summary>
	/// <param name="hold">How many of <see cref="Holds"/> come before the control, which count only for one of them.</param>
	private IEnumerable<string> StepsBySwitching(int target, int hold, bool isHold)
	{
		var entered = WithBases(target);
		foreach (var layer in entered.Where(HasSteps))
		{
			yield return layer == target
				? $"can't switch to '{Layers[layer].Name}', which has steps that run when it starts or ends"
				: $"can't switch to '{Layers[target].Name}', which is based on '{Layers[layer].Name}' with its steps";
		}

		for (var layer = 0; layer < Layers.Count; layer++)
		{
			if (layer == target || !CanEnd(layer))
			{
				continue;
			}

			foreach (var left in WithBases(layer).Except(entered).Where(HasSteps))
			{
				yield return $"can't switch to '{Layers[target].Name}', because that can end '{Layers[left].Name}', which has steps that run when it starts or ends";
			}
		}

		bool HasSteps(int layer) => Layers[layer] is var one && (!one.OnActivated.IsDefaultOrEmpty || !one.OnDeactivated.IsDefaultOrEmpty);

		// One that stays by itself can always be on. A held one covers those of the controls before it, and those that stay.
		bool CanEnd(int layer) => (isHold && Holds.Take(hold).Any(other => LayerId(other.Layer) == layer))
		                          || Cycles.Any(cycle => cycle.Layers.Any(one => LayerId(one) == layer))
		                          || Routes.Select(static entry => entry.Route).OfType<ButtonMacroRoute>().Any(macro => Stays(macro.OnPress, layer) || Stays(macro.OnRelease, layer))
		                          || Layers.Any(one => Stays(one.OnActivated, layer) || Stays(one.OnDeactivated, layer));

		bool Stays(ImmutableArray<IMacroAction> steps, int layer) => Steps(steps).Any(step => step.Kind is ModeStepKind.Activate or ModeStepKind.Cycle && step.Modes.Contains(layer));
	}

	/// <summary>The layer and what it is based on, without the main one: that is always on, and its steps only run at the start.</summary>
	private List<int> WithBases(int layer)
	{
		var layers = new List<int>();
		while (layer > 0 && !layers.Contains(layer))
		{
			layers.Add(layer);
			layer = Layers[layer].BaseLayer is { } parent ? LayerId(parent) : 0;
		}

		return layers;
	}
}
