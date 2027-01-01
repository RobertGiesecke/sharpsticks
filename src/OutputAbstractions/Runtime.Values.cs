namespace SharpSticks.OutputAbstractions;

// Outputs with values of their own, such as a light with a color. The frame only looks for the first rule that holds.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>Null if there are none, so a setup without them pays one comparison in a frame.</summary>
	private readonly ValueOutputSlot[]? _ValueOutputs;

	/// <param name="Target">Its settings, to find it again in the runtime that takes the place of this one.</param>
	/// <param name="Output">Null in a runtime that only shows values.</param>
	/// <param name="Rules">In the order in which they count.</param>
	private readonly record struct ValueOutputSlot(OutputTarget Target, ExtensionOutputs.ValueOutput? Output, ValueRule[] Rules);

	/// <param name="When">What the rest is for.</param>
	/// <param name="Source">Only for <see cref="ValueRuleKind.Input"/>.</param>
	/// <param name="Layers">By the number of the active layer. Only for <see cref="ValueRuleKind.Layer"/>.</param>
	private readonly record struct ValueRule(ValueRuleKind When, ButtonSourceSlot Source, bool[]? Layers)
	{
		/// <summary>What the value follows, or null.</summary>
		public AxisSourceSlot? Along { get; init; }

		/// <summary>What the axis reads at its low end.</summary>
		public double Lowest { get; init; }
	}

	private enum ValueRuleKind : byte
	{
		Input,
		Layer,

		/// <summary>Only for one that follows an axis.</summary>
		Always,
	}

	private ValueOutputSlot[]? OpenValueOutputs(ImmutableArray<OutputRules> outputs)
	{
		if (outputs.IsDefaultOrEmpty)
		{
			return null;
		}

		var slots = new ValueOutputSlot[outputs.Length];
		for (var index = 0; index < slots.Length; index++)
		{
			var rules = outputs[index];
			// The sources first: if one of them can't be read, nothing has to be closed.
			ValueRule[] conditions = [..Enumerable.Range(0, rules.Count).Select(rule => ToRule(rules[rule]))];
			slots[index] = new(rules.Of, _ExtensionOutputs!.Open(rules), conditions);
		}

		return slots;
	}

	private ValueRule ToRule(AnyOutputRule rule)
	{
		ValueRule when = rule.When.Value switch
		{
			null when rule.Along is not null => new(ValueRuleKind.Always, default, null),
			IButtonSource source => new(ValueRuleKind.Input, RegisterButtonSource(source), null),
			Layer layer => new(ValueRuleKind.Layer, default, LayersWith(layer)),
			_ => throw new InvalidOperationException("A rule of an output doesn't say when it counts."),
		};
		return rule.Along is { } axis ? when with { Along = RegisterAxisSource(axis), Lowest = AxisArithmetic.Lowest(axis) } : when;
	}

	/// <summary>By the number of the active layer: whether this one is active then.</summary>
	private bool[] LayersWith(LayerReference layer) => _LayerTable.LayerIds.TryGetValue(layer, out var layerId)
		? [.._LayerTable.Ancestries.Select(ancestry => ancestry.Contains(layerId))]
		: throw new InvalidOperationException($"Unknown layer '{layer.LayerName}'.");

	/// <summary>After everything else in the frame, so that macros and changes of the layer in it count already.</summary>
	private void ShowValues(ValueOutputSlot[] outputs)
	{
		var frame = _Frame;
		foreach (ref readonly var slot in outputs.AsSpan())
		{
			if (slot.Output is { } output)
			{
				var rule = FindRule(slot.Rules, frame);
				output.Show(rule, rule < 0 ? double.NaN : PlaceOf(slot.Rules[rule], frame));
			}
		}
	}

	/// <returns>The place of the first one that holds, or -1.</returns>
	private int FindRule(ValueRule[] rules, in InputFrame frame)
	{
		for (var index = 0; index < rules.Length; index++)
		{
			ref readonly var rule = ref rules[index];
			var holds = rule.When switch
			{
				ValueRuleKind.Input => frame.IsButtonPressed(rule.Source),
				ValueRuleKind.Layer => rule.Layers![_ActiveLayerId],
				_ => true,
			};
			// An axis that only reads neutral, because its data is away, says nothing.
			if (holds && (rule.Along is not { } axis || (frame.IsAxisAvailable(axis) && _AxisLost[axis.Index] == LossCause.None)))
			{
				return index;
			}
		}

		return -1;
	}

	/// <returns>From 0 to 1, or NaN for a rule that follows no axis.</returns>
	private static double PlaceOf(in ValueRule rule, in InputFrame frame) =>
		rule.Along is { } axis ? Math.Clamp((frame.GetAxisValue(axis) - rule.Lowest) / (1.0 - rule.Lowest), 0.0, 1.0) : double.NaN;

	private void ReleaseValues()
	{
		EndTest(isLast: false);
		foreach (var slot in _ValueOutputs ?? [])
		{
			slot.Output?.Release();
		}
	}

	/// <summary>
	/// Lets go of what the next runtime doesn't show anymore. What it still shows only gets another value, without the device deciding in between.
	/// </summary>
	private void ReleaseValuesFor(Runtime<TInputDevice, TOutputDevice> next)
	{
		EndTest(isLast: true);
		foreach (var slot in _ValueOutputs ?? [])
		{
			if (next._ValueOutputs is not { } others || !others.Any(other => other.Target.Equals(slot.Target) && next.FindRule(other.Rules, next._Frame) >= 0))
			{
				slot.Output?.Release();
			}
		}
	}
}
