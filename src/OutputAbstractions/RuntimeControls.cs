using System.Runtime.CompilerServices;

namespace SharpSticks.OutputAbstractions;

public enum RuntimeControlKind
{
	/// <summary>An axis of a joystick. The number is the <see cref="Axis"/>.</summary>
	Axis,

	/// <summary>A button of a joystick, from 1.</summary>
	Button,

	/// <summary>The number is the <see cref="InputAbstractions.MouseAxis"/>.</summary>
	MouseAxis,

	/// <summary>A button of the mouse, from 1.</summary>
	MouseButton,

	/// <summary>The number is the usage on the HID keyboard page.</summary>
	Key,

	/// <summary>The number is the place in <see cref="ITraceableRuntime.ComputedSources"/>.</summary>
	ComputedAxis,

	/// <inheritdoc cref="ComputedAxis"/>
	ComputedButton,

	/// <summary>Whether a program runs or has the focus. The number is the place in <see cref="ITraceableRuntime.Conditions"/>.</summary>
	Condition,

	/// <summary>A hat switch of a joystick, from 1. Its value is 0 at rest, and else 1 more than the <see cref="HatDirection"/>.</summary>
	Hat,

	/// <summary>A <see cref="IComputedValueSource"/>. The number is the same as for a <see cref="ComputedAxis"/>.</summary>
	ComputedValue,
}

/// <summary>
/// One control that a runtime reads: everything that its joysticks have, and of mouse and keyboard only
/// what its routes name, also of computed sources. A control's place in <see cref="ITraceableRuntime.Controls"/> is its number in a trace.
/// </summary>
/// <param name="Kind">What it is.</param>
/// <param name="DeviceId">The joystick. 0 for everything else.</param>
/// <param name="Number">Which one, see <see cref="RuntimeControlKind"/>.</param>
public readonly record struct RuntimeControl(RuntimeControlKind Kind, int DeviceId, int Number);

/// <summary>What a control reports, before any route.</summary>
/// <param name="IsAvailable">Its device could be read. Otherwise the rest is 0.</param>
/// <param name="Value">The position of an axis, the running count of a mouse axis, or 1 and 0 for a button.</param>
/// <param name="Min">Only for a joystick axis.</param>
/// <param name="Max">Only for a joystick axis.</param>
/// <param name="Position">Only for a computed axis, which has no whole numbers: from -1 to 1, or from 0 to 1. For a computed value, its number.</param>
public readonly record struct ControlSample(bool IsAvailable, long Value, int Min = 0, int Max = 0, double Position = 0);

/// <summary>The controls of a joystick, also of one that no runtime reads.</summary>
public static class JoystickControls
{
	/// <summary>All that a <see cref="JoystickState"/> has room for.</summary>
	private const int MaxButtons = 128;

	public static ImmutableArray<RuntimeControl> Of(JoystickDevice device) =>
	[
		..device.PhysicalAxes.Select(axis => new RuntimeControl(RuntimeControlKind.Axis, device.DeviceId, (int)axis)),
		..Enumerable.Range(1, (int)Math.Min(device.Capabilities.NumButtons, MaxButtons))
			.Select(button => new RuntimeControl(RuntimeControlKind.Button, device.DeviceId, button)),
		..Enumerable.Range(1, (int)Math.Min(device.Capabilities.NumPovs, HatStates.MaxHats))
			.Select(hat => new RuntimeControl(RuntimeControlKind.Hat, device.DeviceId, hat)),
	];

	/// <summary>Whether the device has it. The one that a runtime listed it for may have been replaced by another.</summary>
	internal static bool IsOn(JoystickDevice device, RuntimeControl control) => control.Kind switch
	{
		RuntimeControlKind.Axis => device.HasAxis((Axis)control.Number),
		RuntimeControlKind.Button => device.HasButton(control.Number),
		_ => device.HasHat(control.Number),
	};

	/// <summary>What a <see cref="RuntimeControlKind.Hat"/> reports for a direction.</summary>
	public static long HatValue(HatDirection? direction) => direction is { } pushed ? (int)pushed + 1 : 0;

	/// <summary>The direction that a <see cref="RuntimeControlKind.Hat"/> has reported.</summary>
	public static HatDirection? HatDirectionOf(long value) => value is >= 1 and <= 8 ? (HatDirection)(value - 1) : null;

	/// <summary>For <see cref="Read"/>. Unsigned, because reading a signed value makes some devices guess and remember how they are centred.</summary>
	internal static AxisBinding? BindingOf(RuntimeControl control) => control.Kind == RuntimeControlKind.Axis
		? new(control.DeviceId, (Axis)control.Number, AxisMode.Unsigned)
		: null;

	/// <param name="device">The control's device.</param>
	/// <param name="state">What the device has reported.</param>
	/// <param name="control">One of <see cref="Of"/>.</param>
	/// <param name="binding">From <see cref="BindingOf"/>, made only once.</param>
	internal static ControlSample Read(JoystickDevice device, in JoystickState state, RuntimeControl control, AxisBinding? binding)
	{
		if (binding is null)
		{
			return control.Kind == RuntimeControlKind.Hat
				? new(true, HatValue(state.Hats[control.Number]))
				: new(true, state.IsButtonPressed(control.Number) ? 1 : 0);
		}

		var axis = device.ReadAxisDebugSample(in state, binding);
		return new(true, axis.RawValue, axis.RangeMin, axis.RangeMax);
	}
}

/// <summary>Reads the controls of joysticks that a profile has but no route uses. The runtime doesn't open those.</summary>
public sealed class JoystickReader
{
	private readonly JoystickDevice _Device;
	private readonly ImmutableArray<AxisBinding?> _Bindings;

	public JoystickReader(JoystickDevice device)
	{
		_Device = device;
		Controls = JoystickControls.Of(device);
		_Bindings = [..Controls.Select(JoystickControls.BindingOf)];
	}

	public ImmutableArray<RuntimeControl> Controls { get; }

	/// <param name="samples">One for each of <see cref="Controls"/>.</param>
	public void Read(Span<ControlSample> samples)
	{
		if (!_Device.TryReadState(out var state, out _))
		{
			samples.Clear();
			return;
		}

		for (var index = 0; index < samples.Length; index++)
		{
			samples[index] = JoystickControls.Read(_Device, in state, Controls[index], _Bindings[index]);
		}
	}
}

public sealed partial class Runtime<TInputDevice, TOutputDevice>
{
	private ImmutableArray<RuntimeControl> _Controls;

	/// <summary>By control, for the joysticks' axes.</summary>
	private AxisBinding?[] _ControlBindings = [];

	ImmutableArray<RuntimeControl> ITraceableRuntime.Controls => Controls;

	ImmutableArray<object?> ITraceableRuntime.ComputedSources => ComputedSources;

	ImmutableArray<IConditionSource> ITraceableRuntime.Conditions => _ConditionSources;

	RuntimeControl? ITraceableRuntime.FindControl(object source)
	{
		switch (source)
		{
			case ButtonBinding button:
				return new(RuntimeControlKind.Button, button.DeviceId, button.ButtonNumber);
			case KeyBinding key:
				return new(RuntimeControlKind.Key, 0, key.Key.Usage);
			case MouseButtonBinding button:
				return new(RuntimeControlKind.MouseButton, 0, button.Button.Index);
			case IConditionSource condition:
				return _ConditionSources.IndexOf(condition) is >= 0 and var place ? new(RuntimeControlKind.Condition, 0, place) : null;
			default:
				return ComputedSources.IndexOf(source, EqualityComparer<object?>.Default) is >= 0 and var number ? ComputedControl(number) : null;
		}
	}

	private ImmutableArray<object?> ComputedSources => _Unused is { } unused ? [.._ComputedSources, ..unused.ComputedSources] : _ComputedSources;

	/// <param name="number">The place in <see cref="ComputedSources"/>.</param>
	private ref readonly ComputedSlot ComputedAt(int number) => ref number < _ComputedSlots.Length
		? ref _ComputedSlots[number]
		: ref _Unused!.Computed[number - _ComputedSlots.Length];

	private RuntimeControl ComputedControl(int number) =>
		new(ComputedAt(number) switch
		{
			{ Axis: not null } => RuntimeControlKind.ComputedAxis, { Value: not null } => RuntimeControlKind.ComputedValue, _ => RuntimeControlKind.ComputedButton,
		}, 0, number);

	private ImmutableArray<RuntimeControl> Controls
	{
		get
		{
			if (_Controls.IsDefault)
			{
				// The keys and buttons in there are those that something names. One that only an unused state names is one too.
				var sources = ComputedSources;
				_Controls =
				[
					.._Devices.SelectMany(static device => JoystickControls.Of(device)),
					..MissingControls(),
					.._MouseAxisSlots.Select(static slot => new RuntimeControl(RuntimeControlKind.MouseAxis, 0, (int)slot.Axis)).Distinct(),
					.._MouseButtonSlots.Concat(_Unused?.MouseButtons ?? [])
						.Select(static slot => new RuntimeControl(RuntimeControlKind.MouseButton, 0, slot.Button.Index)),
					.._KeySlots.Concat(_Unused?.Keys ?? []).Select(static slot => new RuntimeControl(RuntimeControlKind.Key, 0, slot.Usage)),
					..Enumerable.Range(0, sources.Length).Where(index => sources[index] is not null).Select(ComputedControl),
					..Enumerable.Range(0, _ConditionSources.Length).Select(static index => new RuntimeControl(RuntimeControlKind.Condition, 0, index)),
				];
			}

			return _Controls;
		}
	}

	/// <summary>
	/// Of a device that was missing when the runtime was built, nobody knows what it has. What the routes read on it is
	/// known, so that is listed: not available until the device comes, and with values from then on.
	/// </summary>
	private IEnumerable<RuntimeControl> MissingControls()
	{
		for (var index = _Devices.Length; index < _DeviceSlotIds.Length; index++)
		{
			var (at, id) = (index, _DeviceSlotIds[index]);
			foreach (var axis in _JoystickAxisSlots.Where(slot => slot.DeviceIndex == at).Select(static slot => slot.Binding.Axis).Distinct().Order())
			{
				yield return new(RuntimeControlKind.Axis, id, (int)axis);
			}

			foreach (var button in _JoystickButtonSlots.Where(slot => slot.DeviceIndex == at).Select(static slot => slot.ButtonNumber).Distinct().Order())
			{
				yield return new(RuntimeControlKind.Button, id, button);
			}

			foreach (var hat in _JoystickHatSlots.Where(slot => slot.DeviceIndex == at)
				         .Select(static slot => HatStates.NumberOf(slot.Mask)).Distinct().Order())
			{
				yield return new(RuntimeControlKind.Hat, id, hat);
			}
		}
	}

	[MethodImpl(MethodImplOptions.NoInlining)]
	private void RecordControls(RuntimeTrace trace)
	{
		if (_Unused is { } unused)
		{
			ResolveUnused(unused);
		}

		for (var index = 0; index < _Controls.Length; index++)
		{
			var control = _Controls[index];
			var sample = SampleControl(control, _ControlBindings[index]);
			switch (control.Kind)
			{
				case RuntimeControlKind.Axis or RuntimeControlKind.MouseAxis or RuntimeControlKind.ComputedAxis or RuntimeControlKind.ComputedValue:
					trace.RecordAxis(index, sample);
					break;
				case RuntimeControlKind.Hat:
					trace.RecordHat(index, sample);
					break;
				default:
					trace.RecordButton(index, sample);
					break;
			}
		}
	}

	private ControlSample SampleControl(RuntimeControl control, AxisBinding? binding)
	{
		switch (control.Kind)
		{
			case RuntimeControlKind.Axis or RuntimeControlKind.Button or RuntimeControlKind.Hat:
				var deviceIndex = DeviceIndexesById[control.DeviceId];
				ref readonly var state = ref _CurrentStates[deviceIndex];
				return state.HasValue && JoystickControls.IsOn(_DeviceSlots[deviceIndex]!, control)
					? JoystickControls.Read(_DeviceSlots[deviceIndex]!, in Nullable.GetValueRefOrDefaultRef(in state), control, binding)
					: default;
			case RuntimeControlKind.MouseAxis:
				return _MouseState is { } moved
					? new(true, (MouseAxis)control.Number switch
					{
						MouseAxis.X => moved.X,
						MouseAxis.Y => moved.Y,
						_ => moved.Wheel,
					})
					: default;
			case RuntimeControlKind.MouseButton:
				return _MouseState is { } mouse ? new(true, mouse.IsButtonPressed(new(control.Number)) ? 1 : 0) : default;
			case RuntimeControlKind.ComputedAxis or RuntimeControlKind.ComputedValue:
				var axis = ComputedAt(control.Number).Slot;
				return _AxisAvailable[axis] && !IsLetGo(_AxisLost[axis]) ? new(true, 0, Position: _AxisValues[axis]) : default;
			case RuntimeControlKind.ComputedButton:
				var button = ComputedAt(control.Number).Slot;
				return _ButtonsAvailable[button] && !IsLetGo(_ButtonsLost[button]) ? new(true, _ButtonsPressed[button] ? 1 : 0) : default;
			case RuntimeControlKind.Condition:
				ref readonly var condition = ref control.Number < _ConditionSlots.Length
					? ref _ConditionSlots[control.Number]
					: ref _Unused!.Conditions[control.Number - _ConditionSlots.Length];
				return new(true, _ButtonsPressed[condition.Slot] ? 1 : 0);
			default:
				return _KeyboardState is { } keyboard ? new(true, keyboard.IsKeyDown(control.Number) ? 1 : 0) : default;
		}
	}
}
