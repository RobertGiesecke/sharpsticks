using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.InputAbstractions;

/// <summary>
/// The system mouse as read by the runtime. Not a <see cref="JoystickDevice"/>: its axes are
/// relative, so the state carries running counts and the runtime turns them into per-frame
/// movement.
/// </summary>
public abstract class MouseDevice : IDisposable
{
	/// <summary>Signalled when the mouse moved or a button changed.</summary>
	public abstract WaitHandle DataAvailable { get; }

	/// <summary>
	/// Reads the counts accumulated since the device was opened. Never resets them, so two
	/// reads give the movement in between, however many reports arrived.
	/// </summary>
	public abstract bool TryReadState(out MouseState state, out string? error);

	public abstract void Dispose();
}

/// <summary>
/// Running mouse counts since the device was opened, plus the held buttons (bit
/// <c>Index - 1</c> per <see cref="MouseButton"/>). <see cref="Wheel"/> is in wheel units
/// (120 per notch on Windows).
/// </summary>
public readonly record struct MouseState(long X, long Y, long Wheel, ulong Buttons)
{
	public bool IsButtonPressed(MouseButton button) =>
		(uint)(button.Index - 1) < 64 && (Buttons & (1UL << (button.Index - 1))) != 0;

	public MouseState WithButton(MouseButton button, bool pressed)
	{
		if ((uint)(button.Index - 1) >= 64)
		{
			throw new ArgumentOutOfRangeException(nameof(button), button, "Mouse buttons are 1..64.");
		}

		var bit = 1UL << (button.Index - 1);
		return this with { Buttons = pressed ? Buttons | bit : Buttons & ~bit };
	}
}

public enum MouseAxis
{
	X,
	Y,
	Wheel,
}

public enum MouseAxisMode
{
	/// <summary>
	/// Movement drives a stick position: it moves by <c>counts / CountsPerUnit</c>, clamps
	/// at ±1 and holds where the mouse left it until <see cref="MouseAxisBinding.Recenter"/>
	/// is pressed.
	/// </summary>
	VirtualStick,

	/// <summary>
	/// The movement since the previous frame, scaled by <c>1 / CountsPerUnit</c>, not
	/// clamped; 0 in a frame without movement. For modifiers that integrate the mouse
	/// themselves.
	/// </summary>
	Delta,
}

/// <summary>A system mouse axis as an <see cref="IAxisSource"/>. Start from <see cref="Mouse"/>.</summary>
public sealed record MouseAxisBinding : IAxisSource
{
	public const double DefaultCountsPerUnit = 1000;

	public required MouseAxis Axis { get; init; }

	[AdvancedSetting]
	public MouseAxisMode Mode { get; init; } = MouseAxisMode.VirtualStick;

	/// <summary>
	/// Counts for a full deflection (<see cref="MouseAxisMode.VirtualStick"/>) or for 1.0
	/// (<see cref="MouseAxisMode.Delta"/>). Must be positive.
	/// </summary>
	public double CountsPerUnit { get; init; } = DefaultCountsPerUnit;

	public bool Invert { get; init; }

	/// <summary>Virtual stick only: while pressed, the position is held at 0.</summary>
	public IButtonSource? Recenter { get; init; }

	//TODO: a Rate mode (output follows mouse speed and decays to 0) if a profile needs one.

	public void FillDevices(ICollection<int> deviceIds) => Recenter?.FillDevices(deviceIds);

	/// <summary>Per-frame movement in units of <paramref name="countsPerUnit"/>.</summary>
	public MouseAxisBinding AsDelta(double countsPerUnit = 1) =>
		this with { Mode = MouseAxisMode.Delta, CountsPerUnit = countsPerUnit, Recenter = null };

	public MouseAxisBinding AsVirtualStick(double countsPerFullDeflection = DefaultCountsPerUnit,
		IButtonSource? recenter = null) =>
		this with { Mode = MouseAxisMode.VirtualStick, CountsPerUnit = countsPerFullDeflection, Recenter = recenter };

	public MouseAxisBinding Inverted() => this with { Invert = !Invert };
}

/// <summary>A system mouse button as an <see cref="IButtonSource"/>.</summary>
public sealed record MouseButtonBinding(MouseButton Button) : IButtonSource
{
	public void FillDevices(ICollection<int> deviceIds)
	{
	}
}

/// <summary>Entry points for the system mouse: <c>Mouse.X.RouteTo(...)</c>, <c>Mouse.Right.UseLayer(...)</c>.</summary>
public static class Mouse
{
	/// <summary>Horizontal movement as a virtual stick (right is positive).</summary>
	public static MouseAxisBinding X { get; } = new() { Axis = MouseAxis.X };

	/// <summary>Vertical movement as a virtual stick (down is positive, as the OS reports it).</summary>
	public static MouseAxisBinding Y { get; } = new() { Axis = MouseAxis.Y };

	/// <summary>Wheel as a virtual stick, in wheel units (120 per notch on Windows).</summary>
	public static MouseAxisBinding Wheel { get; } = new() { Axis = MouseAxis.Wheel };

	public static MouseButtonBinding Left { get; } = new(NamedMouseButton.Left);
	public static MouseButtonBinding Right { get; } = new(NamedMouseButton.Right);
	public static MouseButtonBinding Middle { get; } = new(NamedMouseButton.Middle);
	public static MouseButtonBinding X1 { get; } = new(NamedMouseButton.X1);
	public static MouseButtonBinding X2 { get; } = new(NamedMouseButton.X2);

	public static MouseButtonBinding Button(MouseButton button) => new(button);
}