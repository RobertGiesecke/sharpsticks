using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Axes that are made from a value, see <see cref="ValueAxisSource"/>: new ones, and what their form changes.</summary>
internal static class ValueAxes
{
	/// <summary>A point in between is at least this far from the ends and from the center.</summary>
	private const double Least = 0.01;

	public static bool IsCentered(ComputedSourceDto axis) => axis.Type == BuiltInSources.CenteredValueAxis;

	/// <summary>"CrimeStat axis", or the name that the user gave it.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="axis">Without a name.</param>
	public static string Name(ProfileDocument document, ComputedSourceDto axis) => ValueOf(document, axis) is { } value ? $"{value} axis" : "Axis from a value";

	/// <summary>What the value is called that it follows. Null if it has none, or something else than a value.</summary>
	public static string? ValueOf(ProfileDocument document, ComputedSourceDto axis) =>
		BuiltInSources.AxisIn(axis) is ComputedAxisSourceDto { Source: var id } && ComputedInputs.Find(document, id) is { } value && !BuiltInSources.IsAxis(value)
			? DirectSources.IsDirect(id) ? CustomNames.Direct(document, value).Name : ComputedInputs.Name(document, value)
			: null;

	/// <summary>A new one over the usual range of the value. Whoever needs an axis gets that.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="value">The value, which can also be one that the profile doesn't have yet.</param>
	public static Picked<object> New(Workspace work, Picked<object> value)
	{
		// The value can be new too, and then it takes an id of its own.
		var whole = value.Apply(work.Document);
		var id = ModeEdits.NewId(whole, "cs");
		var number = ComputedInputs.NumberOf(whole, work.Kinds, value.Value) ?? new();
		return new(new ComputedAxisSourceDto { Source = id }, document =>
		{
			document = value.Apply(document);
			return document with
			{
				Computed = (document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty).SetItem(id, new()
				{
					Type = BuiltInSources.ValueAxis,
					Settings = new() { [BuiltInSources.Settings.Value] = States.Node((AxisSourceDto)value.Value), [BuiltInSources.Settings.Points] = BuiltInSources.ToJson(Usual(number)) },
				}),
			};
		});
	}

	private static ImmutableArray<ValueAxisPoint> Usual(NumberFacts number) => ValueNumbers.Range(number) is var (from, to) ? [new(from, 0.0), new(to, 1.0)] : [];

	/// <summary>Another value. Numbers that somebody has chosen stay, but what was usual for the one before says nothing about this one.</summary>
	/// <param name="axis">The axis.</param>
	/// <param name="value">The new value.</param>
	/// <param name="before">What the one before is like.</param>
	/// <param name="now">What the new one is like.</param>
	public static ComputedSourceDto WithValue(ComputedSourceDto axis, AxisSourceDto value, NumberFacts? before, NumberFacts now)
	{
		var settings = axis.Settings.DeepClone().AsObject();
		settings[BuiltInSources.Settings.Value] = States.Node(value);
		var changed = axis with { Settings = settings };
		return before is not null && !IsCentered(axis) && BuiltInSources.PointsIn(axis) is { } points && points.SequenceEqual(Usual(before)) ? With(changed, Usual(now)) : changed;
	}

	public static ComputedSourceDto With(ComputedSourceDto axis, ImmutableArray<ValueAxisPoint> points)
	{
		var settings = axis.Settings.DeepClone().AsObject();
		settings[BuiltInSources.Settings.Points] = BuiltInSources.ToJson(points);
		return axis with { Settings = settings };
	}

	/// <param name="axis">The axis.</param>
	/// <param name="smoothing">Null for none.</param>
	public static ComputedSourceDto WithSmoothing(ComputedSourceDto axis, SmoothingDto? smoothing)
	{
		var settings = axis.Settings.DeepClone().AsObject();
		settings.Remove(BuiltInSources.Settings.Smoothing);
		if (smoothing is not null)
		{
			settings[BuiltInSources.Settings.Smoothing] = BuiltInSources.ToJson(smoothing);
		}

		return axis with { Settings = settings };
	}

	/// <summary>The other kind of axis, with the same numbers in the same places between its ends.</summary>
	public static ComputedSourceDto WithKind(ComputedSourceDto axis, ImmutableArray<ValueAxisPoint> points, bool isCentered)
	{
		if (IsCentered(axis) == isCentered)
		{
			return axis;
		}

		var moved = points.Select(point => point with { At = Place(isCentered ? point.At * 2.0 - 1.0 : (point.At + 1.0) / 2.0) }).ToList();
		var middle = isCentered ? 0.0 : 0.5;
		var index = moved.FindIndex(point => point.At == middle);
		if (isCentered && index < 0 && moved.Count > 1)
		{
			// On the line as it is, so that nothing moves that somebody has set up.
			var after = moved.FindIndex(static point => point.At > 0.0);
			if (after > 0)
			{
				moved.Insert(after, new(Plain(Between(moved[after - 1], moved[after], 0.0)), 0.0));
			}
		}
		else if (!isCentered && index > 0 && index < moved.Count - 1 && moved[index].Number == Plain(Between(moved[index - 1], moved[index + 1], middle)))
		{
			// A center that doesn't bend the line says nothing anymore.
			moved.RemoveAt(index);
		}

		return With(axis with { Type = isCentered ? BuiltInSources.CenteredValueAxis : BuiltInSources.ValueAxis }, [..moved]);

		static double Between(ValueAxisPoint from, ValueAxisPoint to, double at) => from.Number + (to.Number - from.Number) * ((at - from.At) / (to.At - from.At));
	}

	/// <summary>The other way round, also for negative numbers such as sinking.</summary>
	public static ImmutableArray<ValueAxisPoint> Swapped(ImmutableArray<ValueAxisPoint> points)
	{
		if (points.IsEmpty)
		{
			return points;
		}

		var (low, high) = (points.Min(static point => point.Number), points.Max(static point => point.Number));
		return [..points.Select(point => point with { Number = Plain(low + high - point.Number) })];
	}

	/// <summary>With another point in the widest gap between two numbers. Null if there is no room in any.</summary>
	/// <param name="points">The points, without a fault.</param>
	/// <param name="isWhole">The value is always a whole number, so a point between two of them would do nothing.</param>
	public static ImmutableArray<ValueAxisPoint>? WithMore(ImmutableArray<ValueAxisPoint> points, bool isWhole)
	{
		foreach (var index in Enumerable.Range(1, points.Length - 1).OrderByDescending(index => Math.Abs(points[index].Number - points[index - 1].Number)))
		{
			var (from, to) = (points[index - 1], points[index]);
			var number = (from.Number + to.Number) / 2.0;
			number = isWhole ? Math.Round(number, MidpointRounding.AwayFromZero) : Plain(number);
			if (to.At - from.At >= 2.0 * Least && number > Math.Min(from.Number, to.Number) && number < Math.Max(from.Number, to.Number))
			{
				return points.Insert(index, new(number, Math.Round((from.At + to.At) / 2.0, 2)));
			}
		}

		return null;
	}

	/// <summary>Which number to mark when they don't rise or fall all the way: the one that was typed last if the others are in order, or else the first that breaks it.</summary>
	/// <param name="points">With a fault.</param>
	/// <param name="typed">The one that was typed last. Null if nobody has.</param>
	public static int Wrong(ImmutableArray<ValueAxisPoint> points, int fault, int? typed)
	{
		return typed is { } index && index < points.Length && IsInOrder(points.RemoveAt(index)) ? index : fault;

		static bool IsInOrder(ImmutableArray<ValueAxisPoint> points)
		{
			var steps = points.Skip(1).Zip(points, static (point, before) => Math.Sign(point.Number - before.Number)).Distinct().ToList();
			return steps is [] or [not 0];
		}
	}

	/// <summary>The ends and the center of the axis are where they are. Only their numbers can be changed.</summary>
	public static bool IsFixed(ValueAxisPoint point, bool isCentered) => point.At is 1.0 or 0.0 || isCentered && point.At == -1.0;

	public static ImmutableArray<ValueAxisPoint> WithNumber(ImmutableArray<ValueAxisPoint> points, int index, double number) => points.SetItem(index, points[index] with { Number = Plain(number) });

	/// <summary>Another place for a point in between. It can go past another one, whose numbers then show what is wrong.</summary>
	public static ImmutableArray<ValueAxisPoint> WithPlace(ImmutableArray<ValueAxisPoint> points, int index, double at, bool isCentered) =>
		[..points.SetItem(index, points[index] with { At = Place(Math.Clamp(at, (isCentered ? -1.0 : 0.0) + Least, 1.0 - Least)) }).OrderBy(static point => point.At)];

	/// <summary>A point that is dragged in the graph. It stays between its neighbors.</summary>
	/// <param name="points">As they were when the drag began.</param>
	/// <param name="index">The point.</param>
	/// <param name="number">Where the pointer is.</param>
	/// <param name="at">Where the pointer is.</param>
	/// <param name="step">The distance between two numbers, see <see cref="ZoneStrip.Step"/>.</param>
	/// <param name="isCentered">The kind of axis.</param>
	public static ImmutableArray<ValueAxisPoint> Dragged(ImmutableArray<ValueAxisPoint> points, int index, double number, double at, double step, bool isCentered)
	{
		var point = points[index];
		double[] others = [..points.Where((_, other) => other != index).Select(static other => other.Number)];
		var (low, high) = (others.Where(other => other < point.Number).Append(double.NegativeInfinity).Max(), others.Where(other => other > point.Number).Append(double.PositiveInfinity).Min());
		// On a neighbor itself it can't be.
		var least = low + step > high - step ? point.Number : low + step;
		var most = low + step > high - step ? point.Number : high - step;
		number = Math.Clamp(Plain(Math.Round(number / step) * step), least, most);
		if (!IsFixed(point, isCentered))
		{
			at = Math.Clamp(Math.Round(at, 2), points[index - 1].At + Least, points[index + 1].At - Least);
			point = point with { At = Place(at) };
		}

		return points.SetItem(index, point with { Number = Plain(number) });
	}

	// Adding zero turns -0 into 0.
	private static double Place(double at) => Math.Round(at, 3) + 0.0;
	private static double Plain(double number) => Math.Round(number, 9) + 0.0;
}

/// <summary>Where the graph of such an axis has its numbers, from left to right, and its places, from the bottom to the top.</summary>
public readonly record struct ValueAxisPlot(double From, double To, bool IsCentered)
{
	public const double Width = 388.0, Height = 142.0, Left = 30.0, Right = 376.0;

	/// <summary>A bit more than the numbers of the points, to show that the axis stays at its ends.</summary>
	public static ValueAxisPlot Of(ImmutableArray<ValueAxisPoint> points, bool isCentered)
	{
		var (low, high) = points.IsEmpty ? (0.0, 1.0) : (points.Min(static point => point.Number), points.Max(static point => point.Number));
		var more = (high > low ? high - low : 1.0) * 0.12;
		return new(low - more, high + more, isCentered);
	}

	public double X(double number) => Left + Math.Clamp((number - From) / (To - From), 0.0, 1.0) * (Right - Left);
	public double Y(double at) => IsCentered ? 62.0 - at * 48.0 : 110.0 - at * 96.0;
	public double NumberAt(double x) => From + (x - Left) / (Right - Left) * (To - From);
	public double PlaceAt(double y) => IsCentered ? (62.0 - y) / 48.0 : (110.0 - y) / 96.0;
}
