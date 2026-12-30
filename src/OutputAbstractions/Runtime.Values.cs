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

	/// <param name="Source">Only if <paramref name="Layers"/> is null.</param>
	/// <param name="Layers">By the number of the active layer.</param>
	private readonly record struct ValueRule(ButtonSourceSlot Source, bool[]? Layers);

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
			ValueRule[] conditions = [..rules.Conditions.Select(ToRule)];
			slots[index] = new(rules.Of, _ExtensionOutputs!.Open(rules), conditions);
		}

		return slots;
	}

	private ValueRule ToRule(OutputCondition condition) => condition switch
	{
		IButtonSource source => new(RegisterButtonSource(source), null),
		Layer layer when _LayerTable.LayerIds.TryGetValue(layer, out var layerId) => new(default, [.._LayerTable.Ancestries.Select(ancestry => ancestry.Contains(layerId))]),
		Layer layer => throw new InvalidOperationException($"Unknown layer '{layer.Name}' in a rule of an output."),
	};

	/// <summary>After everything else in the frame, so that macros and changes of the layer in it count already.</summary>
	private void ShowValues(ValueOutputSlot[] outputs)
	{
		var frame = _Frame;
		foreach (ref readonly var slot in outputs.AsSpan())
		{
			slot.Output?.Show(FindRule(slot.Rules, frame));
		}
	}

	/// <returns>The place of the first one that holds, or -1.</returns>
	private int FindRule(ValueRule[] rules, in InputFrame frame)
	{
		for (var index = 0; index < rules.Length; index++)
		{
			ref readonly var rule = ref rules[index];
			if (rule.Layers is { } layers ? layers[_ActiveLayerId] : frame.IsButtonPressed(rule.Source))
			{
				return index;
			}
		}

		return -1;
	}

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
