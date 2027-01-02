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

		/// <summary>The lowest that an axis can be. Not a number for a value, which has no ends.</summary>
		public required double Lowest { get; init; }

		/// <summary>See <see cref="IComputedValueSource.IsWhole"/>.</summary>
		public required bool IsWhole { get; init; }

		public required CompareSign Sign { get; init; }

		/// <summary>The other end of a range. It has to hold too, for the same value.</summary>
		public Comparison? Upper { get; init; }

		/// <summary>Null if the margins can not change.</summary>
		public FollowedSettings<ZoneSettings>? Settings { get; init; }

		/// <summary>See <see cref="ZoneSettings"/>. It keeps them for as long as it holds.</summary>
		public double Margin { get; private set; } = ComparedState.Margin;

		/// <inheritdoc cref="Margin"/>
		public double ValueMargin { get; private set; } = ComparedState.ValueMargin;

		public void TakeMargins()
		{
			if (Settings is { Current: var current })
			{
				(Margin, ValueMargin) = (Math.Max(current.Margin, 0.0), Math.Max(current.ValueMargin, 0.0));
				Upper?.TakeMargins();
			}
		}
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
		CheckCompared(compared.Value, compared.Other, compared.Number);

		if (compared.Sign is CompareSign.Equal or CompareSign.NotEqual && !IsWhole(compared.Value))
		{
			throw new InvalidOperationException(compared.Value is IComputedValueSource
				? "Only a whole number is ever exactly the same as another one. Use less or greater."
				: "An axis is hardly ever exactly at a place. Use less or greater.");
		}

		return AddComputed(new()
		{
			Kind = ComputedKind.Compared, Slot = _ButtonSourceRegistry!.Count, AxisInputs = other < 0 ? [value] : [value, other], ButtonInputs = [],
			Comparison = new()
			{
				Value = value, Other = other, Number = compared.Number, Sign = compared.Sign, Lowest = Lowest(compared.Value), IsWhole = IsWhole(compared.Value),
				Settings = FollowZones(),
			},
		}, compared);
	}

	private int AddRange(RangeState range)
	{
		var (value, lower, upper) = RegisterInputs(range, () => (AddAxisSource(range.Value).Index, Add(range.Lower), Add(range.Upper)));
		CheckCompared(range.Value, range.Lower.Other, range.Lower.Number);
		CheckCompared(range.Value, range.Upper.Other, range.Upper.Number);
		if (lower < 0 && upper < 0 && RangeState.IsEmpty(range.Lower.Number, range.Upper.Number, range.Lower.IsIncluded, range.Upper.IsIncluded, IsWhole(range.Value)))
		{
			throw new InvalidOperationException($"No {(IsWhole(range.Value) ? "whole number" : "number")} is from {range.Lower.Number} to {range.Upper.Number}.");
		}

		return AddComputed(new()
		{
			Kind = ComputedKind.Compared, Slot = _ButtonSourceRegistry!.Count, AxisInputs = [value, ..((int[])[lower, upper]).Where(static input => input >= 0)], ButtonInputs = [],
			Comparison = Limit(range.Lower, lower, isLower: true, Limit(range.Upper, upper, isLower: false, null)),
		}, range);

		int Add(RangeLimit limit) => limit.Other is { } source ? AddAxisSource(source).Index : -1;

		Comparison Limit(RangeLimit limit, int other, bool isLower, Comparison? next) => new()
		{
			Value = value, Other = other, Number = limit.Number, Sign = limit.Sign(isLower), Lowest = Lowest(range.Value), IsWhole = IsWhole(range.Value), Upper = next, Settings = FollowZones(),
		};
	}

	private FollowedSettings<ZoneSettings>? FollowZones() => _Settings is null ? null : Follow<ZoneSettings>();

	private static double Lowest(INumberSource value) => value is IAxisSource axis ? AxisArithmetic.Lowest(axis) : double.NaN;
	private static bool IsWhole(INumberSource value) => value is IComputedValueSource { IsWhole: true };

	private void CheckCompared(INumberSource value, INumberSource? other, double number)
	{
		if (other is not null && value is IAxisSource != other is IAxisSource)
		{
			throw new InvalidOperationException("The place of an axis and a number that was measured can't be compared with each other.");
		}

		if (IsNumber(value) || IsNumber(other))
		{
			throw new InvalidOperationException("The number that an extension reports can't be compared. Its place on an axis would be something else than that number.");
		}

		if (!double.IsFinite(number))
		{
			throw new InvalidOperationException("An axis or a value can only be compared with a real number.");
		}
	}

	/// <summary>An axis of an older extension, whose place is made from a number.</summary>
	private bool IsNumber(INumberSource? source)
	{
		if ((source is ComputedAxisBinding binding ? binding.Source : source) is not IComputedAxisSource computed)
		{
			return false;
		}

		var slot = _AxisSourceRegistry![computed];
		foreach (ref readonly var entry in _ComputedSlotBuilder!.Span)
		{
			if (entry.Axis is IReportsNumber && entry.Slot == slot)
			{
				return true;
			}
		}

		return false;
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
		if (!slot.IsOn)
		{
			comparison.TakeMargins();
		}

		lost = afterLoss ? ReadsLost(in slot) : LossCause.None;
		var (other, upper) = (comparison.Number, 0.0);
		if (lost != LossCause.None || !Read(comparison.Value, out var value)
		    || comparison.Other >= 0 && !Read(comparison.Other, out other)
		    || comparison.Upper is { } second && !ReadUpper(second, out upper))
		{
			// When there is data again, the margin doesn't count for it.
			slot.IsOn = false;
			return null;
		}

		var most = comparison.Upper is null ? double.PositiveInfinity : RangeState.MostMargin(other, upper);
		return slot.IsOn = Holds(comparison, other, slot.IsOn) && (comparison.Upper is null || Holds(comparison.Upper, upper, slot.IsOn));

		bool Holds(Comparison part, double with, bool wasOn) => ComparedState.Holds(value, part.Sign, with, Math.Min(MarginOf(part, with), most), wasOn);

		static double MarginOf(Comparison part, double with) => double.IsNaN(part.Lowest)
			? ComparedState.MarginAt(with, part.IsWhole, part.ValueMargin)
			: ComparedState.MarginAt(part.Sign, with, part.Lowest, part.Margin);

		bool ReadUpper(Comparison part, out double result)
		{
			result = part.Number;
			return part.Other < 0 || Read(part.Other, out result);
		}

		bool Read(int input, out double result)
		{
			result = _AxisValues[input];
			return _AxisAvailable[input] && !double.IsNaN(result);
		}
	}
}
