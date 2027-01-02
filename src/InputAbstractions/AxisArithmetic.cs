using System.Runtime.CompilerServices;

namespace SharpSticks.InputAbstractions;

/// <summary>
/// The arithmetic around an axis modifier, in the one place that the devices, the runtime and
/// <see cref="AxisSimulator"/> all call. A graph drawn by the simulator therefore can't differ from what
/// the game gets. All of it is small enough to be inlined into the frame loop.
/// </summary>
public static class AxisArithmetic
{
	/// <summary>The largest deadzone that leaves any travel.</summary>
	public const double LargestDeadzone = 0.99;

	/// <summary>
	/// The position of an axis over its whole travel, from -1 to 1, as a binding of this mode counts it:
	/// unchanged when signed, from 0 to 1 when unsigned.
	/// </summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static double FromTravel(double travel, AxisMode mode)
	{
		travel = Math.Clamp(travel, -1.0, 1.0);
		return mode == AxisMode.Unsigned ? (travel + 1.0) / 2.0 : travel;
	}

	/// <summary>Invert and deadzone of a binding, on a value that is already in the range of its mode.</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static double Read(double value, AxisMode mode, bool invert, double deadzone)
	{
		if (invert)
		{
			value = Invert(value, mode);
		}

		deadzone = Math.Clamp(deadzone, 0.0, LargestDeadzone);
		return deadzone > 0.0 ? Deadzone(value, mode, deadzone) : value;
	}

	/// <summary>All that a binding does with a value that is already in the range of its mode: its ends, invert and deadzone.</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static double Read(double value, AxisBinding binding) =>
		Read(binding.Ends is { } ends ? Stretch(value, binding.Mode, ends) : value, binding.Mode, binding.Invert, binding.Deadzone);

	/// <summary>A value as if the axis got from one end of its travel to the other.</summary>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private static double Stretch(double value, AxisMode mode, AxisEnds ends) =>
		mode == AxisMode.Unsigned ? (ends.Stretch(value * 2.0 - 1.0) + 1.0) / 2.0 : ends.Stretch(value);

	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static double Invert(double value, AxisMode mode) => mode == AxisMode.Signed ? -value : 1.0 - value;

	/// <param name="value">In the range of the mode.</param>
	/// <param name="mode">Signed has the deadzone around 0, unsigned at 0.</param>
	/// <param name="deadzone">Above 0 and below 1.</param>
	public static double Deadzone(double value, AxisMode mode, double deadzone)
	{
		if (mode == AxisMode.Signed)
		{
			var magnitude = Math.Abs(value);
			return magnitude <= deadzone ? 0.0 : Math.CopySign((magnitude - deadzone) / (1.0 - deadzone), value);
		}

		return value <= deadzone ? 0.0 : (value - deadzone) / (1.0 - deadzone);
	}

	/// <summary>The lowest value that an axis can read: -1, or 0 for one from 0 to 1.</summary>
	public static double Lowest(IAxisSource axis) =>
		axis is AxisBinding { Mode: AxisMode.Unsigned } or IUncenteredComputedAxisSource or ComputedAxisBinding { Source: IUncenteredComputedAxisSource } ? 0.0 : -1.0;

	/// <summary>Scale and offset of a route. The result goes into its modifier.</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static double Route(double value, double scale, double offset) => value * scale + offset;

	/// <summary>What an output axis can show of a value.</summary>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public static double Output(double value) => Math.Clamp(value, -1.0, 1.0);
}
