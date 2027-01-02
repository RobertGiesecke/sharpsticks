namespace SharpSticks.OutputAbstractions;

// A button that pauses. It also has to be read during the pause, or nothing would end it, but nothing else may happen then: another
// state must not switch, and no virtual stick of the mouse may move. So what this button is made of is kept apart.
public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	/// <param name="Source">The button's own place.</param>
	/// <param name="Slots">What it is made of. The computed ones are a copy of the first ones of <see cref="_ComputedSlots"/>, which count.</param>
	/// <param name="NeedsTime">Something in it can change without an event.</param>
	private sealed record PauseButton(ButtonSourceSlot Source, UnusedSlots Slots, bool NeedsTime);

	private readonly PauseButton? _PauseButton;

	/// <summary>Called before any other source is registered: then the first places are exactly what the button needs.</summary>
	private PauseButton UsePauseButton(IButtonSource button)
	{
		var source = RegisterButtonSource(button);
		ComputedSlot[] computed = [.._ComputedSlotBuilder!.Span];
		if (computed.Any(static slot => slot.Kind == ComputedKind.Layer))
		{
			throw new InvalidOperationException($"{button} can't pause the setup, because it depends on a layer. The layer stays as it is during a pause, so the pause might never end.");
		}

		return new(source, new()
		{
			JoystickAxes = [.._JoystickAxisSlotBuilder!.Span],
			JoystickButtons = [.._JoystickButtonSlotBuilder!.Span],
			JoystickHats = [.._JoystickHatSlotBuilder!.Span],
			Keys = [.._KeySlotBuilder!.Span],
			MouseButtons = [.._MouseButtonSlotBuilder!.Span],
			Conditions = [.._ConditionSlotBuilder!.Span],
			Computed = computed,
			Presses = PressesOf(computed),
			ComputedSources = [],
		}, _ConditionSlotBuilder.Span.ToArray().Any(static slot => slot.Condition.Changed is null)
			|| computed.Any(static slot => slot.Kind is not (ComputedKind.Zone or ComputedKind.Toggle or ComputedKind.Inverted or ComputedKind.Combined or ComputedKind.Compared)));
	}

	/// <inheritdoc/>
	public event Action<bool>? PauseButtonChanged;

	private bool? _ToldPauseButton;

	private void TellPauseButton()
	{
		var isPressed = IsPauseButtonPressed;
		if (isPressed != _ToldPauseButton)
		{
			_ToldPauseButton = isPressed;
			PauseButtonChanged?.Invoke(isPressed);
		}
	}

	private bool IsPauseButtonPressed => _PauseButton is { } button && _ButtonsPressed[button.Source.Index];

	/// <summary>How many of <see cref="_ComputedSlots"/> also go on during a pause.</summary>
	private int LiveWhilePaused => _PauseButton?.Slots.Computed.Length ?? 0;

	/// <summary>Reads what the button is made of, and nothing else. Between two frames.</summary>
	private void ReadPauseButton(PauseButton button)
	{
		ReadInputs();
		var slots = button.Slots;
		NoteFound(slots);
		_ComputedSlots.AsSpan(0, slots.Computed.Length).CopyTo(slots.Computed);
		ResolveUnused(slots);
		slots.Computed.CopyTo(_ComputedSlots);
	}

	/// <summary>What was lost before the pause and is back counts again. No frame says so until the pause is over.</summary>
	private void NoteFound(UnusedSlots slots)
	{
		foreach (ref readonly var slot in slots.JoystickButtons.AsSpan())
		{
			if (_CurrentStates[slot.DeviceIndex].HasValue)
			{
				_ButtonsLost[slot.Slot] = LossCause.None;
			}
		}

		foreach (ref readonly var slot in slots.JoystickHats.AsSpan())
		{
			if (_CurrentStates[slot.DeviceIndex].HasValue)
			{
				_ButtonsLost[slot.Slot] = LossCause.None;
			}
		}

		foreach (ref readonly var slot in slots.JoystickAxes.AsSpan())
		{
			if (_CurrentStates[slot.DeviceIndex].HasValue)
			{
				_AxisLost[slot.Slot] = LossCause.None;
			}
		}
	}
}