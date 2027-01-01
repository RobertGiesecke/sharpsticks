using System.Collections.Concurrent;
using System.ComponentModel;
using System.Numerics;

namespace SharpSticks.InputAbstractions;

/// <summary>Where a value is between two others, in the steps that its type has. The editor and the runtime work it out here, so both say the same.</summary>
public static class AxisSteps
{
	/// <param name="low">The value at the low end. It is that exactly, also if it is between two steps.</param>
	/// <param name="high">The value at the high end, as exactly.</param>
	/// <param name="at">From 0, the low end, to 1.</param>
	/// <param name="step">0 if the value has no steps.</param>
	/// <param name="origin">A value that a step begins at.</param>
	public static double Between(double low, double high, double at, double step = 0.0, double origin = 0.0)
	{
		if (at <= 0.0)
		{
			return low;
		}

		if (at >= 1.0)
		{
			return high;
		}

		var value = low + (high - low) * at;
		return step > 0.0
			? Math.Clamp(origin + Math.Round((value - origin) / step, MidpointRounding.AwayFromZero) * step, Math.Min(low, high), Math.Max(low, high))
			: value;
	}

	/// <summary>The same for a value that can only be one of a few.</summary>
	/// <param name="low">The value at the low end.</param>
	/// <param name="high">The value at the high end.</param>
	/// <param name="at">From 0, the low end, to 1.</param>
	/// <param name="choices">In any order.</param>
	public static double Nearest(double low, double high, double at, ReadOnlySpan<double> choices)
	{
		var value = Between(low, high, at);
		if (at is <= 0.0 or >= 1.0)
		{
			return value;
		}

		var nearest = low;
		foreach (var choice in choices)
		{
			if (choice >= Math.Min(low, high) && choice <= Math.Max(low, high) && Math.Abs(choice - value) < Math.Abs(nearest - value))
			{
				nearest = choice;
			}
		}

		return Math.Abs(high - value) < Math.Abs(nearest - value) ? high : nearest;
	}

	/// <summary>For the generated code.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public static double[] OfSpan<T>(ReadOnlySpan<T> choices) where T : INumberBase<T>
	{
		var numbers = new double[choices.Length];
		for (var index = 0; index < numbers.Length; index++)
		{
			numbers[index] = double.CreateChecked(choices[index]);
		}

		return numbers;
	}

	/// <summary>For the generated code.</summary>
	[EditorBrowsable(EditorBrowsableState.Never)]
	public static double[] OfList<T>(IEnumerable<T> choices) where T : INumberBase<T> => [..choices.Select(double.CreateChecked)];
}

/// <summary>
/// How the values of outputs go from one to another, for rules that follow an axis. The source generator adds those of the outputs with
/// <see cref="FollowsAxisAttribute"/> as soon as their assembly is used.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class AxisBlends
{
	private static readonly ConcurrentDictionary<Type, Delegate> _All = new();

	/// <param name="between">
	/// Gets the values at the low and the high end, and where the axis is, from 0 to 1. It is called on the frame loop. At 0 and 1, whatever
	/// can follow an axis is exactly as at that end. The rest is always as at the low end.
	/// </param>
	public static void Add<TOutput, T>(Func<T, T, double, T> between) where TOutput : OutputTarget<T> where T : struct => _All[typeof(TOutput)] = between;

	/// <returns>Null if nothing in its values can follow an axis.</returns>
	internal static Func<T, T, double, T>? Find<T>(OutputTarget<T> output) where T : struct => _All.GetValueOrDefault(output.GetType()) as Func<T, T, double, T>;
}
