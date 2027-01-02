namespace SharpSticks.InputAbstractions;

/// <summary>What gives a number, and so can be compared: an axis by its place, or a value by what was measured.</summary>
public interface INumberSource : IFillDevices;

/// <summary>
/// An axis input as declared in a profile (a joystick axis via <see cref="AxisBinding"/>).
/// Only used while the runtime is built: each distinct source is registered once with
/// <see cref="IRuntimeContext.RegisterAxisSource"/> and read per frame through the
/// returned <see cref="AxisSourceSlot"/>, so the frame loop never dispatches on it.
/// </summary>
public interface IAxisSource : INumberSource;

/// <summary>
/// A button input as declared in a profile (a joystick button via <see cref="ButtonBinding"/>).
/// Build-time only, like <see cref="IAxisSource"/>; read per frame through a
/// <see cref="ButtonSourceSlot"/>.
/// </summary>
public interface IButtonSource : IFillDevices;

/// <summary>Index of a registered <see cref="IAxisSource"/> in the per-frame <see cref="InputFrame"/>.</summary>
public readonly record struct AxisSourceSlot(int Index);

/// <summary>Index of a registered <see cref="IComputedValueSource"/> in the per-frame <see cref="InputFrame"/>.</summary>
public readonly record struct ValueSourceSlot(int Index);

/// <summary>Index of a registered <see cref="IButtonSource"/> in the per-frame <see cref="InputFrame"/>.</summary>
public readonly record struct ButtonSourceSlot(int Index);

/// <summary>Why a source has no value of its own.</summary>
[Flags]
internal enum LossCause : byte
{
	None = 0,
	Device = 1,

	/// <summary>An <see cref="IOutsideRuntimeSource"/> has no data.</summary>
	Outside = 2,
}

/// <summary>
/// The inputs of one frame. Before routes and modifiers run, the runtime evaluates every
/// registered source exactly once into flat arrays (one tight loop per source kind);
/// consumers then read by slot, so they neither know nor dispatch on what kind of input
/// a slot holds. A source whose device state could not be read this frame is
/// unavailable: its axis value reads as 0 and its button as released.
/// </summary>
public sealed class InputFrame
{
	private readonly double[] _AxisValues;
	private readonly bool[] _AxisAvailable;
	private readonly bool[] _ButtonsPressed;
	private readonly bool[] _ButtonsAvailable;

	/// <summary>
	/// The arrays are owned and filled by the runtime each frame; the frame only reads them.
	/// </summary>
	public InputFrame(
		JoystickState?[] joystickStates,
		double[] axisValues,
		bool[] axisAvailable,
		bool[] buttonsPressed,
		bool[] buttonsAvailable)
	{
		JoystickStates = joystickStates;
		_AxisValues = axisValues;
		_AxisAvailable = axisAvailable;
		_ButtonsPressed = buttonsPressed;
		_ButtonsAvailable = buttonsAvailable;
	}

	/// <summary>Raw joystick states this frame, indexed like <see cref="IRuntimeContext.DeviceIndexesById"/>.</summary>
	public JoystickState?[] JoystickStates { get; }

	/// <summary>Normalized value of the source; 0 while it is unavailable.</summary>
	public double GetAxisValue(AxisSourceSlot slot) => _AxisValues[slot.Index];

	public bool IsAxisAvailable(AxisSourceSlot slot) => _AxisAvailable[slot.Index];

	/// <summary>By source, as the values. Null where nothing can be lost. Filled by the runtime, as the other arrays.</summary>
	internal LossCause[]? AxesLost { get; init; }

	/// <summary>Whether the axis only reads where it rests because its device or its data is gone. It is available then all the same.</summary>
	internal bool IsAxisLost(AxisSourceSlot slot) => AxesLost is { } lost && lost[slot.Index] != LossCause.None;

	/// <summary>The number as it was measured, in its own unit; 0 while there is none.</summary>
	public double GetValue(ValueSourceSlot slot) => _AxisValues[slot.Index];

	public bool IsValueAvailable(ValueSourceSlot slot) => _AxisAvailable[slot.Index];

	/// <summary>Whether the button is held; false while it is unavailable.</summary>
	public bool IsButtonPressed(ButtonSourceSlot slot) => _ButtonsPressed[slot.Index];

	public bool IsButtonAvailable(ButtonSourceSlot slot) => _ButtonsAvailable[slot.Index];

	/// <inheritdoc cref="AxesLost"/>
	internal LossCause[]? ButtonsLost { get; init; }

	/// <summary>Whether the button only reads as released because its device or its data is gone.</summary>
	internal bool IsButtonLost(ButtonSourceSlot slot) => ButtonsLost is { } lost && lost[slot.Index] != LossCause.None;
}