using System.Globalization;

namespace SharpSticks.Profiles;

// Curves through points, whose names depend on how many they have, and axes that stay where they are.
public static partial class CurveTunes
{
	/// <summary>The numbers of an axis that stays where it is. Not in any file: there they are among its settings.</summary>
	internal sealed record MovedNumbersDto : ModifierDto
	{
		public double Start { get; init; }
		public double Min { get; init; } = -1.0;
		public double Max { get; init; } = 1.0;
		public double PerSecond { get; init; } = 1.0;

		public static MovedNumbersDto Of(ComputedSourceDto axis) => new()
		{
			Start = BuiltInSources.StartOf(axis),
			Min = BuiltInSources.NumberIn(axis.Settings[BuiltInSources.Settings.Min]) ?? -1.0,
			Max = BuiltInSources.NumberIn(axis.Settings[BuiltInSources.Settings.Max]) ?? 1.0,
			PerSecond = BuiltInSources.NumberIn(axis.Settings[BuiltInSources.Settings.PerSecond]) ?? 1.0,
		};

		public MovedAxis ToAxis() => new() { Start = Start, Lowest = Min, Highest = Max, PerSecond = PerSecond };
	}

	// What a message says of a curve through points, beside the input and the output of each.
	private const string Count = "count";
	private const string Rounded = "rounded";
	private const string SameOnBothSides = "sameOnBothSides";

	/// <summary>More than anybody drags. It keeps a broken message from asking for a table without end.</summary>
	public const int MostPoints = 256;

	/// <summary>
	/// A whole curve through points as the numbers of a message: <c>count</c>, <c>in0</c>, <c>out0</c> and so on, and the two switches as 0 or 1.
	/// </summary>
	public static Dictionary<string, double> ValuesOf(PointCurveDto curve)
	{
		var points = curve.Points.OrEmpty();
		var values = new Dictionary<string, double>(StringComparer.Ordinal)
		{
			[Count] = points.Length, [Rounded] = curve.Rounded == true ? 1.0 : 0.0, [SameOnBothSides] = curve.SameOnBothSides == true ? 1.0 : 0.0,
		};
		for (var index = 0; index < points.Length; index++)
		{
			values[In(index)] = points[index].In;
			values[Out(index)] = points[index].Out;
		}

		return values;
	}

	private static string In(int index) => "in" + index.ToString(CultureInfo.InvariantCulture);
	private static string Out(int index) => "out" + index.ToString(CultureInfo.InvariantCulture);

	private static PointCurveDto? WithPoints(PointCurveDto curve, IReadOnlyDictionary<string, double> values, out (string Code, string Message) refusal)
	{
		var before = curve.Points.OrEmpty();
		var count = values.TryGetValue(Count, out var given) ? given : before.Length;
		if (!(count is >= 2.0 and <= MostPoints) || count != Math.Floor(count))
		{
			refusal = ("curve.value", $"A curve has from 2 to {MostPoints} points.");
			return null;
		}

		var used = values.Keys.Count(static name => name is Count or Rounded or SameOnBothSides);
		var points = ImmutableArray.CreateBuilder<CurvePointDto>((int)count);
		for (var index = 0; index < (int)count; index++)
		{
			var old = index < before.Length ? before[index] : null;
			points.Add(new() { In = Read(In(index), old?.In), Out = Read(Out(index), old?.Out) });
		}

		if (used != values.Count)
		{
			refusal = ("curve.value", "A curve with points has no such number.");
			return null;
		}

		var changed = curve with { Points = points.MoveToImmutable(), Rounded = Switch(Rounded, curve.Rounded), SameOnBothSides = Switch(SameOnBothSides, curve.SameOnBothSides) };
		var fault = changed.ToCurve().FindFault();
		refusal = fault is var (place, problem) ? ("curve.value", $"Point {place + 1}: {problem}") : default;
		return fault is null ? changed : null;

		// What is missing is no number, and then the point has a fault.
		double Read(string name, double? old)
		{
			if (!values.TryGetValue(name, out var value))
			{
				return old ?? double.NaN;
			}

			used++;
			return value;
		}

		bool? Switch(string name, bool? old) => !values.TryGetValue(name, out var value) ? old : value != 0.0 ? true : null;
	}

	/// <summary>What is wrong with numbers that are fine on their own. Null if nothing is.</summary>
	private static string? FaultOf(ModifierDto modifier) => modifier switch
	{
		RoundDeadzoneDto deadzone when (deadzone.Inner ?? RoundDeadzoneDto.UsualInner) >= (deadzone.Outer ?? 1.0) => "The outer radius has to be above the inner one.",
		MovedNumbersDto moved when !(moved.Min >= -1.0 && moved.Max <= 1.0 && moved.Min < moved.Max) => "The lower end has to be below the upper one, and both are from -1 to 1.",
		MovedNumbersDto moved when !(moved.Start >= moved.Min && moved.Start <= moved.Max) => "It has to start between its ends.",
		_ => null,
	};
}
