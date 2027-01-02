namespace SharpSticks.InputAbstractions;

/// <summary>One point of a <see cref="PointsCurve"/>.</summary>
/// <param name="In">Where the input is, from -1 to 1.</param>
/// <param name="Out">Where the output is then, from -1 to 1.</param>
public readonly record struct CurvePoint(double In, double Out);

/// <summary>
/// A curve through any number of points, for whatever an <see cref="AxisCurve"/> can't do:
/// <c>new PointsCurve { Points = [new(0, 0), new(0.5, 0.2), new(1, 1)], SameOnBothSides = true }</c>.
/// Before the first point and after the last one, the output stays where it is there.
/// </summary>
/// <remarks>
/// A frame looks up the part between two points in a table that is made with the curve. So a curve with many points takes no longer than one
/// with two.
/// </remarks>
public sealed record PointsCurve : IAxisModifier
{
	/// <summary>From the lowest input to the highest one. At least two.</summary>
	public required ImmutableArray<CurvePoint> Points { get; init; }

	/// <summary>
	/// Goes in a bow from point to point and not straight. It never goes beyond the two points that it is between, so it also rises all the way
	/// if the points do.
	/// </summary>
	public bool Rounded { get; init; }

	/// <summary>The points are those for 0 to 1, and below 0 it is the same the other way round.</summary>
	public bool SameOnBothSides { get; init; }

	/// <summary>
	/// Names the curve for <see cref="CurveTuning"/>, as <see cref="AxisCurve.Id"/> does. In a runtime that was built for live tuning, all of it can
	/// then change while it runs.
	/// </summary>
	public string? Id { get; init; }

	/// <summary>A deadzone with four values: where the low end is reached, where the center begins and ends, and where the high end is reached.</summary>
	/// <exception cref="ArgumentException">The values don't rise.</exception>
	public static PointsCurve Deadzone(double low, double centerLow, double centerHigh, double high)
	{
		var curve = new PointsCurve
		{
			Points = centerLow.Equals(centerHigh) ? [new(low, -1.0), new(centerLow, 0.0), new(high, 1.0)] : [new(low, -1.0), new(centerLow, 0.0), new(centerHigh, 0.0), new(high, 1.0)],
		};
		return curve.FindFault() is { Problem: var problem } ? throw new ArgumentException(problem) : curve;
	}

	/// <summary>The first thing that is wrong with the points.</summary>
	/// <returns>Which point, and a sentence about it. Null if all is well.</returns>
	public (int Index, string Problem)? FindFault()
	{
		if (Points.IsDefault || Points.Length < 2)
		{
			return (0, "A curve needs at least two points.");
		}

		var lowest = SameOnBothSides ? 0.0 : -1.0;
		for (var index = 0; index < Points.Length; index++)
		{
			var (from, to) = Points[index];
			if (!(from >= lowest && from <= 1.0))
			{
				return (index, SameOnBothSides ? "With the same on both sides, the input of a point is from 0 to 1." : "The input of a point is from -1 to 1.");
			}

			if (!(to >= -1.0 && to <= 1.0))
			{
				return (index, "The output of a point is from -1 to 1.");
			}

			if (index > 0 && from <= Points[index - 1].In)
			{
				return (index, "Each point needs a higher input than the one before it.");
			}
		}

		return null;
	}

	public void FillDevices(ICollection<int> deviceIds)
	{
	}

	/// <exception cref="InvalidOperationException">The points don't fit together.</exception>
	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice
	{
		if (FindFault() is { } fault)
		{
			throw new InvalidOperationException($"Point {fault.Index + 1} of a curve: {fault.Problem}");
		}

		// It keeps nothing of a route, so all with the same id share one.
		return Id is { } id && context.LiveTuning is { } tuning ? tuning.GetOrAdd(id, () => new RuntimeModifier(this)) : new RuntimeModifier(this);
	}

	// The array itself only compares as equal if it is the same one.
	public bool Equals(PointsCurve? other) => other is not null && Rounded == other.Rounded && SameOnBothSides == other.SameOnBothSides && Id == other.Id
		&& (Points.IsDefault || other.Points.IsDefault ? Points.IsDefault == other.Points.IsDefault : Points.AsSpan().SequenceEqual(other.Points.AsSpan()));

	public override int GetHashCode()
	{
		var hash = new HashCode();
		hash.Add(Rounded);
		hash.Add(SameOnBothSides);
		hash.Add(Id);
		foreach (var point in Points.IsDefault ? [] : Points)
		{
			hash.Add(point);
		}

		return hash.ToHashCode();
	}

	private sealed class RuntimeModifier(PointsCurve curve) : IRuntimeAxisModifier, ITunableModifier
	{
		private PointsTable _Table = new(curve);

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update) => _Table.Read(input);

		public object? Prepare(IAxisModifier parameters) => parameters is PointsCurve points && points.FindFault() is null ? new PointsTable(points) : null;

		public void Take(object prepared) => _Table = (PointsTable)prepared;
	}
}

/// <summary>The parts of a <see cref="PointsCurve"/>, and where to find the one for an input at once. Never changes after it was made.</summary>
internal sealed class PointsTable
{
	/// <summary>More points than this closer together than a 2000th of the travel take a step each to find. No stick is that exact.</summary>
	private const int MostPlaces = 4096;

	/// <summary>From one point to the next one: <c>Out + t * (Slope + t * (Bend + t * Twist))</c>, with t from the input of the first point.</summary>
	private readonly record struct Part(double In, double End, double Out, double Slope, double Bend, double Twist, double Lowest, double Highest);

	private readonly Part[] _Parts;

	/// <summary>The travel in places of the same width, and the part that each of them begins in. They are so narrow that no second point is in one.</summary>
	private readonly int[] _Places;

	private readonly double _Start;
	private readonly double _End;
	private readonly double _Scale;
	private readonly double _First;
	private readonly double _Last;
	private readonly bool _IsSameOnBothSides;

	/// <param name="curve">Without a fault.</param>
	public PointsTable(PointsCurve curve)
	{
		var points = curve.Points.AsSpan();
		_IsSameOnBothSides = curve.SameOnBothSides;
		(_Start, _First) = points[0];
		(_End, _Last) = points[^1];
		_Parts = new Part[points.Length - 1];
		var slopes = curve.Rounded ? SlopesOf(points, curve.SameOnBothSides) : null;
		var narrowest = double.PositiveInfinity;
		for (var index = 0; index < _Parts.Length; index++)
		{
			var (from, to) = (points[index], points[index + 1]);
			var width = to.In - from.In;
			narrowest = Math.Min(narrowest, width);
			var line = (to.Out - from.Out) / width;
			var (slope, bend, twist) = slopes is null
				? (line, 0.0, 0.0)
				: (slopes[index], (3.0 * line - 2.0 * slopes[index] - slopes[index + 1]) / width, (slopes[index] + slopes[index + 1] - 2.0 * line) / (width * width));
			_Parts[index] = new(from.In, to.In, from.Out, slope, bend, twist, Math.Min(from.Out, to.Out), Math.Max(from.Out, to.Out));
		}

		var count = (int)Math.Clamp(Math.Ceiling((_End - _Start) / narrowest), 1.0, MostPlaces);
		_Scale = count / (_End - _Start);
		// One more, for an input that is rounded up to the end.
		_Places = new int[count + 1];
		for (int place = 0, part = 0; place < _Places.Length; place++)
		{
			// A little before it, because an input just below it can be rounded to it.
			var start = _Start + place / _Scale - 1e-9;
			while (part < _Parts.Length - 1 && _Parts[part].End <= start)
			{
				part++;
			}

			_Places[place] = part;
		}
	}

	public double Read(double input) => _IsSameOnBothSides && input < 0.0 ? -ReadSide(-input) : ReadSide(input);

	private double ReadSide(double input)
	{
		if (input >= _End)
		{
			return _Last;
		}

		if (!(input > _Start))
		{
			return _First;
		}

		var index = _Places[(int)((input - _Start) * _Scale)];
		while (input >= _Parts[index].End)
		{
			index++;
		}

		ref readonly var part = ref _Parts[index];
		var along = input - part.In;
		// The bow stays between its points by how it is made. This is for the last digit.
		return Math.Clamp(part.Out + along * (part.Slope + along * (part.Bend + along * part.Twist)), part.Lowest, part.Highest);
	}

	/// <summary>
	/// How steep a rounded curve is at each point: between those of the lines beside it, nearer to the flatter one, and flat where it turns
	/// around. With these slopes, a cubic curve never leaves the two points that it is between (Fritsch and Butland, 1984).
	/// </summary>
	private static double[] SlopesOf(ReadOnlySpan<CurvePoint> points, bool isSameOnBothSides)
	{
		var slopes = new double[points.Length];
		if (points.Length == 2)
		{
			slopes.AsSpan().Fill(Line(points, 0));
			return slopes;
		}

		for (var index = 1; index < points.Length - 1; index++)
		{
			var (before, after) = (Width(points, index - 1), Width(points, index));
			var (lineBefore, lineAfter) = (Line(points, index - 1), Line(points, index));
			slopes[index] = lineBefore * lineAfter <= 0.0
				? 0.0
				: 3.0 * (before + after) / ((2.0 * after + before) / lineBefore + (after + 2.0 * before) / lineAfter);
		}

		// On the other side it goes on just as steep, so there is no corner in the center.
		slopes[0] = isSameOnBothSides && points[0] == default ? Line(points, 0) : SlopeAtEnd(Width(points, 0), Width(points, 1), Line(points, 0), Line(points, 1));
		slopes[^1] = SlopeAtEnd(Width(points, points.Length - 2), Width(points, points.Length - 3), Line(points, points.Length - 2), Line(points, points.Length - 3));
		return slopes;
	}

	private static double Width(ReadOnlySpan<CurvePoint> points, int index) => points[index + 1].In - points[index].In;

	private static double Line(ReadOnlySpan<CurvePoint> points, int index) => (points[index + 1].Out - points[index].Out) / Width(points, index);

	/// <param name="width">Of the part at the end.</param>
	/// <param name="nextWidth">Of the part beside it.</param>
	/// <param name="line">How steep the line of the part at the end is.</param>
	/// <param name="nextLine">The same of the part beside it.</param>
	private static double SlopeAtEnd(double width, double nextWidth, double line, double nextLine)
	{
		var slope = ((2.0 * width + nextWidth) * line - width * nextLine) / (width + nextWidth);
		return slope * line <= 0.0 ? 0.0
			: Math.Abs(slope) > 3.0 * Math.Abs(line) ? 3.0 * line
			: slope;
	}
}

public static class PointsCurveExtensions
{
	/// <summary>Farther from the curve than this, another point is added.</summary>
	private const double Exactness = 0.003;

	/// <summary>A curve with more of them is no longer handy to drag.</summary>
	private const int MostPoints = 12;

	/// <summary>
	/// The same curve with points, to go on from there. As few as it takes, so that they can be dragged. What goes beyond 1 is cut off, as an
	/// output does. It has no <see cref="PointsCurve.Id"/>.
	/// </summary>
	public static PointsCurve ToPoints(this AxisCurve curve)
	{
		var points = new List<CurvePoint> { default, At(1.0) };
		if (curve.IsSaturating)
		{
			points.Insert(1, At(curve.Saturation));
		}

		var result = new PointsCurve { Points = [..points], SameOnBothSides = true, Rounded = !curve.IsLinear && !curve.IsFlat };
		while (points.Count < MostPoints)
		{
			var table = new PointsTable(result);
			var (worst, at) = (Exactness, 0.0);
			for (var step = 1; step < 200; step++)
			{
				var input = step / 200.0;
				var distance = Math.Abs(table.Read(input) - Value(input));
				if (distance > worst)
				{
					(worst, at) = (distance, input);
				}
			}

			var place = points.FindIndex(point => point.In >= at);
			if (at <= 0.0 || points[place].In.Equals(at))
			{
				break;
			}

			points.Insert(place, At(at));
			result = result with { Points = [..points] };
		}

		return result;

		// Rounded to what a person would type. The exactness is far above that.
		CurvePoint At(double input) => new(input, Math.Round(Value(input), 4));

		double Value(double input)
		{
			var travel = Math.Min(input / curve.Saturation, 1.0);
			var bent = curve.IsLinear ? travel : curve.LinearShare * travel + (1.0 - curve.LinearShare) * Math.Pow(travel, curve.Exponent);
			return Math.Clamp(curve.Max * bent, -1.0, 1.0);
		}
	}
}
