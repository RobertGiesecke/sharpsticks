using System.Runtime.CompilerServices;

namespace SharpSticks.OutputAbstractions;

// States that nothing uses. An editor shows their values too, but no frame should pay for them: their slots are
// kept apart, and only worked out in a frame whose controls are recorded.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <summary>What only unused states read, and the states themselves.</summary>
	private sealed class UnusedSlots
	{
		public required JoystickAxisSlot[] JoystickAxes { get; init; }
		public required JoystickButtonSlot[] JoystickButtons { get; init; }

		/// <summary>Only for a button that pauses. An unused state with a hat is not within reach.</summary>
		public JoystickHatSlot[] JoystickHats { get; init; } = [];

		public required KeySlot[] Keys { get; init; }
		public required MouseButtonSlot[] MouseButtons { get; init; }
		public required ConditionSlot[] Conditions { get; init; }
		public required ComputedSlot[] Computed { get; init; }
		public required RuntimePress[] Presses { get; init; }
		public required ImmutableArray<object?> ComputedSources { get; init; }
	}

	/// <summary>Null without any, which is nearly always.</summary>
	private readonly UnusedSlots? _Unused;

	private PooledList<IConditionSource>? _ConditionSourceBuilder = new();

	/// <summary>By place in <see cref="AllConditionSlots"/>. Only for live values.</summary>
	private readonly ImmutableArray<IConditionSource> _ConditionSources;

	private IEnumerable<ConditionSlot> AllConditionSlots => _ConditionSlots.Concat(_Unused?.Conditions ?? []);

	/// <summary>Only after the slots of everything else were taken over.</summary>
	private UnusedSlots AddUnusedStates(ImmutableArray<IButtonSource> states)
	{
		foreach (var state in states)
		{
			if (IsWithinReach(state))
			{
				AddButtonSource(state);
			}
		}

		ComputedSlot[] computed = [.._ComputedSlotBuilder!.Span[_ComputedSlots.Length..]];
		return new()
		{
			JoystickAxes = [.._JoystickAxisSlotBuilder!.Span[_JoystickAxisSlots.Length..]],
			JoystickButtons = [.._JoystickButtonSlotBuilder!.Span[_JoystickButtonSlots.Length..]],
			Keys = [.._KeySlotBuilder!.Span[_KeySlots.Length..]],
			MouseButtons = [.._MouseButtonSlotBuilder!.Span[_MouseButtonSlots.Length..]],
			Conditions = [.._ConditionSlotBuilder!.Span[_ConditionSlots.Length..]],
			Computed = computed,
			Presses = PressesOf(computed),
			ComputedSources = [.._ComputedSourceBuilder!.Span[_ComputedSlots.Length..]],
		};
	}

	/// <summary>
	/// Whether a state needs nothing that would have to be opened for it: another device would wake the loop. A mouse
	/// axis and the user's own classes also keep a state that a frame has to work out, so only those in use count.
	/// </summary>
	private bool IsWithinReach(object source) => source switch
	{
		IButtonSource button when _ButtonSourceRegistry!.ContainsKey(button) => true,
		INumberSource axis when _AxisSourceRegistry!.ContainsKey(axis) => true,
		ButtonBinding button => DeviceIndexesById.ContainsKey(button.DeviceId),
		AxisBinding axis => DeviceIndexesById.ContainsKey(axis.DeviceId),
		KeyBinding => _Keyboard is not null,
		MouseButtonBinding => _Mouse is not null,
		IConditionSource => true,
		AxisZoneState zone => IsWithinReach(zone.Axis),
		ToggleState toggle => IsWithinReach(toggle.Button),
		InvertedButton inverted => IsWithinReach(inverted.Button),
		CombinedState combined => combined.Parts.All(IsWithinReach),
		ComparedState compared => IsWithinReach(compared.Value) && (compared.Other is null || IsWithinReach(compared.Other)),
		RangeState range => IsWithinReach(range.Value) && (range.Lower.Other is null || IsWithinReach(range.Lower.Other)) && (range.Upper.Other is null || IsWithinReach(range.Upper.Other)),
		LayerState => true,
		PressState press => IsWithinReach(press.Button) && (press.While is null || IsWithinReach(press.While)),
		_ => false,
	};

	/// <summary>The same as <see cref="ResolveSources"/>, for these slots.</summary>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private void ResolveUnused(UnusedSlots unused)
	{
		foreach (ref readonly var slot in unused.JoystickButtons.AsSpan())
		{
			ref readonly var state = ref _CurrentStates[slot.DeviceIndex];
			var isThere = state.HasValue && _DeviceSlots[slot.DeviceIndex]!.HasButton(slot.ButtonNumber);
			Set(slot.Slot, isThere, isThere && Nullable.GetValueRefOrDefaultRef(in state).IsButtonPressed(slot.ButtonNumber));
		}

		foreach (ref readonly var slot in unused.JoystickHats.AsSpan())
		{
			ref readonly var state = ref _CurrentStates[slot.DeviceIndex];
			Set(slot.Slot, state.HasValue, state.HasValue && (Nullable.GetValueRefOrDefaultRef(in state).Hats.Bits & slot.Mask) == slot.Value);
		}

		foreach (ref readonly var slot in unused.Keys.AsSpan())
		{
			Set(slot.Slot, _KeyboardState.HasValue, _KeyboardState is { } keyboard && keyboard.IsKeyDown(slot.Usage));
		}

		foreach (ref readonly var slot in unused.MouseButtons.AsSpan())
		{
			Set(slot.Slot, _MouseState.HasValue, _MouseState is { } mouse && mouse.IsButtonPressed(slot.Button));
		}

		foreach (ref readonly var slot in unused.Conditions.AsSpan())
		{
			Set(slot.Slot, true, slot.Condition.IsActive);
		}

		foreach (ref readonly var slot in unused.JoystickAxes.AsSpan())
		{
			ref readonly var state = ref _CurrentStates[slot.DeviceIndex];
			// The device of now: it may be another one than when the slot was made. There is a state only for one that is there.
			var isThere = state.HasValue && _DeviceSlots[slot.DeviceIndex]!.HasAxis(slot.Binding.Axis);
			_AxisAvailable[slot.Slot] = isThere;
			_AxisValues[slot.Slot] = isThere
				? _DeviceSlots[slot.DeviceIndex]!.ReadNormalizedAxisValue(in Nullable.GetValueRefOrDefaultRef(in state), slot.Binding)
				: 0.0;
		}

		if (unused.Presses.Length != 0)
		{
			_PressNow = _Time.GetTimestamp();
		}

		ResolveComputedSources(unused.Computed);
		return;

		void Set(int slot, bool isAvailable, bool isPressed)
		{
			_ButtonsAvailable[slot] = isAvailable;
			_ButtonsPressed[slot] = isPressed;
		}
	}
}
