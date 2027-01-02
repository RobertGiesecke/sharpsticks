using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Changes to a curve with points. The points stay in order: one can't be dragged past the next.</summary>
public static class PointEdits
{
	/// <summary>Two points are at least this far from each other.</summary>
	public const double Closest = 0.001;

	/// <summary>Where the points begin.</summary>
	public static double LowestOf(PointCurveDto curve) => curve.SameOnBothSides == true ? 0.0 : -1.0;

	/// <summary>A curve as points, to go on from there. Its name stays.</summary>
	public static PointCurveDto From(CurveDto curve) => PointCurveDto.Of(Curves.ToCurve(curve).ToPoints()) with { Name = curve.Name, AutoName = curve.AutoName };

	/// <summary>Where a point can go between those beside it.</summary>
	public static (double Min, double Max) RoomOf(PointCurveDto curve, int index)
	{
		var points = curve.Points.OrEmpty();
		var min = index > 0 ? points[index - 1].In + Closest : LowestOf(curve);
		var max = index < points.Length - 1 ? points[index + 1].In - Closest : 1.0;
		// Points that are in the wrong order already have no room, and then anything goes.
		return min <= max ? (Math.Round(min, 4), Math.Round(max, 4)) : (LowestOf(curve), 1.0);
	}

	/// <param name="curve">The curve.</param>
	/// <param name="index">Which point.</param>
	/// <param name="x">Its input.</param>
	/// <param name="y">Its output.</param>
	/// <param name="digits">How exactly.</param>
	public static PointCurveDto Move(PointCurveDto curve, int index, double x, double y, int digits = 4)
	{
		var (min, max) = RoomOf(curve, index);
		return curve with { Points = curve.Points.SetItem(index, new() { In = Math.Clamp(Math.Round(x, digits), min, max), Out = Math.Clamp(Math.Round(y, digits), -1.0, 1.0) }) };
	}

	/// <returns>The curve with one point more, and which one that is. Null if another one is there.</returns>
	public static (PointCurveDto Curve, int Index)? Add(PointCurveDto curve, double x, double y)
	{
		var points = curve.Points.OrEmpty();
		x = Math.Clamp(Math.Round(x, 3), LowestOf(curve), 1.0);
		if (points.Length >= CurveTunes.MostPoints || points.Any(point => Math.Abs(point.In - x) < Closest))
		{
			return null;
		}

		var index = points.Count(point => point.In < x);
		return (curve with { Points = points.Insert(index, new() { In = x, Out = Math.Clamp(Math.Round(y, 3), -1.0, 1.0) }) }, index);
	}

	/// <summary>One more point on the curve as it is, in the widest gap.</summary>
	public static (PointCurveDto Curve, int Index)? AddInGap(PointCurveDto curve)
	{
		double[] places = [LowestOf(curve), ..curve.ToDrawnCurve().Points.Select(static point => point.In), 1.0];
		var (from, to) = places.Zip(places.Skip(1)).MaxBy(static gap => Math.Round(gap.Second - gap.First, 6));
		var middle = Math.Round((from + to) / 2.0, 2);
		return to - from < 2.0 * Closest ? null : Add(curve, middle, Read(curve, middle));
	}

	/// <returns>The same curve if it has only two.</returns>
	public static PointCurveDto Remove(PointCurveDto curve, int index) => curve.Points.OrEmpty().Length <= 2 ? curve : curve with { Points = curve.Points.RemoveAt(index) };

	/// <summary>
	/// With both sides the same, the points of the upper side are for both. Without that, the other side gets points of its own, where the curve
	/// was there.
	/// </summary>
	public static PointCurveDto WithBothSides(PointCurveDto curve, bool isSame)
	{
		if ((curve.SameOnBothSides == true) == isSame)
		{
			return curve;
		}

		var points = curve.ToDrawnCurve().Points;
		if (!isSame)
		{
			var mirrored = points.Where(static point => point.In > 0.0).Reverse().Select(static point => new CurvePoint(-point.In, -point.Out));
			// A jump at the center stays one.
			var center = points[0] is { In: 0.0, Out: not 0.0 and var jump } ? [new CurvePoint(-Closest, -jump)] : ImmutableArray<CurvePoint>.Empty;
			return curve with { SameOnBothSides = null, Points = [..mirrored.Concat(center).Concat(points).Select(Of)] };
		}

		List<CurvePointDto> upper = [..points.Where(static point => point.In >= 0.0).Select(Of)];
		if (upper is not [{ In: 0.0 }, ..])
		{
			upper.Insert(0, new() { In = 0.0, Out = Math.Round(Read(curve, 0.0), 4) });
		}

		if (upper.Count < 2)
		{
			upper.Add(new() { In = 1.0, Out = Math.Round(Read(curve, 1.0), 4) });
		}

		return curve with { SameOnBothSides = true, Points = [..upper] };

		static CurvePointDto Of(CurvePoint point) => new() { In = point.In, Out = point.Out };
	}

	public static double Read(PointCurveDto curve, double input) => Curves.Runtime(curve.ToDrawnCurve()).Apply(input, null!, ApplyMode.Peek);

	/// <summary>The curve in the graph of the details. Through each point, so that its corners are sharp.</summary>
	public static string Path(PointCurveDto curve)
	{
		var drawn = curve.ToDrawnCurve();
		var runtime = Curves.Runtime(drawn);
		var corners = drawn.Points.Select(static point => point.In);
		var text = new StringBuilder();
		foreach (var x in Enumerable.Range(0, Curves.Points).Select(static index => -1.0 + 2.0 * index / (Curves.Points - 1))
			         .Concat(corners).Concat(drawn.SameOnBothSides ? corners.Select(static x => -x) : []).Distinct().Order())
		{
			text.Append(text.Length == 0 ? 'M' : 'L').Append(Curves.GraphX(x).ToString("0.##", CultureInfo.InvariantCulture)).Append(' ')
				.Append(Curves.GraphY(Math.Clamp(runtime.Apply(x, null!, ApplyMode.Peek), -1.0, 1.0)).ToString("0.##", CultureInfo.InvariantCulture));
		}

		return text.ToString();
	}
}
