namespace SharpSticks.OutputAbstractions;

// The ways in which a button can count, see PressState. They are among the computed sources, each after its button.
// A setup without any pays one length check for them in a frame that has other computed sources, and one before each wait.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>Those that something uses.</summary>
	private readonly RuntimePress[] _Presses;

	/// <summary>The time of this frame. Only kept while there is a press.</summary>
	private long _PressNow;

	private int AddPress(PressState press)
	{
		var (input, condition) = RegisterInputs(press, () => (AddButtonSource(press.Button).Index, press.While is { } other ? AddButtonSource(other).Index : -1));
		var counted = new RuntimePress(press, Follow(press.Times), _Time.Frequency) { Condition = condition };
		return AddComputed(new()
		{
			Kind = ComputedKind.Press, Slot = _ButtonSourceRegistry!.Count, Input = input, Press = counted, AxisInputs = [], ButtonInputs = [],
		}, press);
	}

	private static RuntimePress[] PressesOf(ComputedSlot[] slots) => [..slots.Select(static slot => slot.Press).OfType<RuntimePress>()];

	private void ResolvePress(ref ComputedSlot slot, bool afterLoss)
	{
		var press = slot.Press!;
		var lost = afterLoss ? _ButtonsLost[slot.Input] : LossCause.None;
		var isThere = _ButtonsAvailable[slot.Input] && lost == LossCause.None;
		var counts = press.Condition is not (>= 0 and var condition) || _ButtonsPressed[condition] && _ButtonsAvailable[condition];
		var isOn = press.Step(_ButtonsPressed[slot.Input], isThere, counts, _PressNow);
		if (press.OutlivesButton)
		{
			_ButtonsPressed[slot.Slot] = isOn;
			_ButtonsAvailable[slot.Slot] = true;
			return;
		}

		if (lost != LossCause.None || slot.Loss != 0)
		{
			isOn = AfterLoss(ref slot, lost, isOn);
		}

		_ButtonsPressed[slot.Slot] = isOn;
		_ButtonsAvailable[slot.Slot] = isThere || IsLetGo(lost);
	}

	/// <summary>When time alone changes one of them.</summary>
	private long? NextPressDeadline()
	{
		long? earliest = null;
		foreach (var press in _Presses)
		{
			if (press.NextDeadlineTicks is { } deadline && (earliest is null || deadline < earliest))
			{
				earliest = deadline;
			}
		}

		if (_Trace is not null && _Unused is { Presses: { Length: > 0 } unused })
		{
			// Only to be seen, so never for a time that is over: this frame may not have worked them out.
			var now = _Time.GetTimestamp();
			foreach (var press in unused)
			{
				if (press.NextDeadlineTicks is { } deadline && deadline > now && (earliest is null || deadline < earliest))
				{
					earliest = deadline;
				}
			}
		}

		return earliest;
	}

	/// <summary>The same button in the same way, if possible with the same times.</summary>
	private static RuntimePress? FindPress(Runtime<TInputDevice, TOutputDevice> old, PressState press)
	{
		RuntimePress? similar = null;
		for (var index = 0; index < old._ComputedSlots.Length; index++)
		{
			if (old._ComputedSources[index] is PressState other && other.Kind == press.Kind && other.Button.Equals(press.Button) && Equals(other.While, press.While))
			{
				if (other == press)
				{
					return old._ComputedSlots[index].Press;
				}

				similar ??= old._ComputedSlots[index].Press;
			}
		}

		return similar;
	}

	private void ContinuePresses(Runtime<TInputDevice, TOutputDevice> old)
	{
		for (var index = 0; index < _ComputedSlots.Length; index++)
		{
			ref var slot = ref _ComputedSlots[index];
			if (slot.Press is { } press && FindPress(old, (PressState)_ComputedSources[index]!) is { } before)
			{
				press.ContinueFrom(before);
			}
		}
	}
}
