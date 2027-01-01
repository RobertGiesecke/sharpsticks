namespace SharpSticks.OutputAbstractions;

// States that are made from others: groups, comparisons, and whether a layer is active. They are among the computed
// sources, each after its parts. A group in a group is a source of its own, and the same one is worked out once.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>What is compared. Everything but the numbers of now is settled when the runtime is built.</summary>
	private sealed class Comparison
	{
		public required int Value { get; init; }

		/// <summary>-1 for a plain number.</summary>
		public required int Other { get; init; }

		public required double Number { get; init; }
		public required CompareSign Sign { get; init; }
		public required bool IsWhole { get; init; }

		/// <summary>Null if the positions of axes are compared.</summary>
		public required IReportsNumber? ValueNumber { get; init; }

		public required IReportsNumber? OtherNumber { get; init; }
	}

	/// <summary>Something reads whether a layer is active.</summary>
	private bool _HasLayerStates;

	/// <summary>
	/// The layer is another one since the states were worked out. They come before the layers, which wait for them, so the next
	/// frame has to follow at once.
	/// </summary>
	private bool _AreLayerStatesOld;

	private int _LayerChangesInARow;

	/// <summary>A setup whose layers chase each other goes on with the next input, and not with a full processor.</summary>
	private const int MaxLayerChangesInARow = 16;

	private void NoteLayerChange(bool hasChanged)
	{
		_LayerChangesInARow = hasChanged ? _LayerChangesInARow + 1 : 0;
		_AreLayerStatesOld = hasChanged && _LayerChangesInARow <= MaxLayerChangesInARow;
		if (_LayerChangesInARow > MaxLayerChangesInARow)
		{
			_LayerChangesInARow = 0;
		}
	}

	private int AddCombined(CombinedState combined)
	{
		if (combined.Parts.IsDefaultOrEmpty)
		{
			throw new InvalidOperationException("A combination needs at least one part.");
		}

		var inputs = RegisterInputs(combined, () => combined.Parts.Select(part => AddButtonSource(part).Index).ToArray());
		return AddComputed(new()
		{
			Kind = ComputedKind.Combined, Slot = _ButtonSourceRegistry!.Count, Combination = combined.Kind, AxisInputs = [], ButtonInputs = inputs,
		}, combined);
	}

	private int AddCompared(ComparedState compared)
	{
		var (value, other) = RegisterInputs(compared, () => (AddAxisSource(compared.Value).Index, compared.Other is { } source ? AddAxisSource(source).Index : -1));
		var valueNumber = NumberOf(compared.Value);
		var otherNumber = NumberOf(compared.Other);
		if (compared.Other is not null && valueNumber is null != otherNumber is null)
		{
			throw new InvalidOperationException("A number that an extension reports can't be compared with the position of an axis.");
		}

		if (!double.IsFinite(compared.Number))
		{
			throw new InvalidOperationException("A value can only be compared with a real number.");
		}

		var isWhole = valueNumber?.IsWhole == true && otherNumber?.IsWhole != false;
		if (!isWhole && compared.Sign is CompareSign.Equal or CompareSign.NotEqual)
		{
			throw new InvalidOperationException("Only whole numbers can be equal or not. Use less or greater for anything else.");
		}

		valueNumber?.ReportChanges();
		if (!ReferenceEquals(valueNumber, otherNumber))
		{
			otherNumber?.ReportChanges();
		}

		return AddComputed(new()
		{
			Kind = ComputedKind.Compared, Slot = _ButtonSourceRegistry!.Count, AxisInputs = other < 0 ? [value] : [value, other], ButtonInputs = [],
			Comparison = new()
			{
				Value = value, Other = other, Number = compared.Number, Sign = compared.Sign, IsWhole = isWhole, ValueNumber = valueNumber, OtherNumber = otherNumber,
			},
		}, compared);
	}

	/// <summary>Null for the position of an axis.</summary>
	private IReportsNumber? NumberOf(IAxisSource? source)
	{
		var binding = source as ComputedAxisBinding;
		if ((binding?.Source ?? source) is not IComputedAxisSource computed)
		{
			return null;
		}

		var slot = _AxisSourceRegistry![computed];
		foreach (ref readonly var entry in _ComputedSlotBuilder!.Span)
		{
			if (entry.Axis is IReportsNumber { HasNumber: true } number && entry.Slot == slot)
			{
				return binding is { Invert: true } or { Deadzone: > 0 }
					? throw new InvalidOperationException("The number that an extension reports is compared as it is, without inverting it and without a deadzone.")
					: number;
			}
		}

		return null;
	}

	private int AddLayerState(LayerState state)
	{
		_HasLayerStates = true;
		return AddComputed(new()
		{
			Kind = ComputedKind.Layer, Slot = _ButtonSourceRegistry!.Count, AxisInputs = [], ButtonInputs = [], Layers = LayersWith(state.Layer),
		}, state);
	}

	private void ResolveCombination(ref ComputedSlot slot, bool afterLoss)
	{
		var lost = LossCause.None;
		bool? now;
		switch (slot.Kind)
		{
			case ComputedKind.Combined:
				now = Combine(in slot, afterLoss, out lost);
				break;
			case ComputedKind.Compared:
				now = Compare(ref slot, afterLoss, out lost);
				break;
			default:
				now = slot.Layers![_ActiveLayerId];
				break;
		}

		var pressed = now == true;
		if (afterLoss && (lost != LossCause.None || slot.Loss != 0))
		{
			pressed = AfterLoss(ref slot, lost, pressed);
		}

		_ButtonsPressed[slot.Slot] = pressed;
		_ButtonsAvailable[slot.Slot] = now is not null || IsLetGo(lost);
	}

	/// <param name="slot">A group.</param>
	/// <param name="afterLoss">A device or data from outside is lost, or was just now.</param>
	/// <param name="lost">Why there is no data. None if the other parts decide it alone.</param>
	/// <returns>Null without data.</returns>
	private bool? Combine(in ComputedSlot slot, bool afterLoss, out LossCause lost)
	{
		lost = LossCause.None;
		var (hasOn, hasOff, hasUnknown) = (false, false, false);
		foreach (var input in slot.ButtonInputs)
		{
			var cause = afterLoss ? _ButtonsLost[input] : LossCause.None;
			if (!_ButtonsAvailable[input] || cause != LossCause.None)
			{
				hasUnknown = true;
				lost |= cause;
			}
			else if (_ButtonsPressed[input])
			{
				hasOn = true;
			}
			else
			{
				hasOff = true;
			}
		}

		var now = CombinedState.Evaluate(slot.Combination, hasOn, hasOff, hasUnknown);
		if (now is not null)
		{
			lost = LossCause.None;
		}

		return now;
	}

	/// <inheritdoc cref="Combine"/>
	private bool? Compare(ref ComputedSlot slot, bool afterLoss, out LossCause lost)
	{
		var comparison = slot.Comparison!;
		lost = afterLoss ? ReadsLost(in slot) : LossCause.None;
		var other = comparison.Number;
		if (lost != LossCause.None || !Read(comparison.Value, comparison.ValueNumber, out var value)
		    || comparison.Other >= 0 && !Read(comparison.Other, comparison.OtherNumber, out other))
		{
			// When there is data again, the margin doesn't count for it.
			slot.IsOn = false;
			return null;
		}

		return slot.IsOn = ComparedState.Holds(value, comparison.Sign, other, ComparedState.MarginOf(other, comparison.ValueNumber is not null, comparison.IsWhole), slot.IsOn);

		bool Read(int input, IReportsNumber? number, out double result)
		{
			result = number is null ? _AxisValues[input] : number.Number ?? double.NaN;
			return _AxisAvailable[input] && !double.IsNaN(result);
		}
	}
}
