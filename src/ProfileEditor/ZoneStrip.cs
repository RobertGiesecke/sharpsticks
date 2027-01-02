using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The strip that zones are drawn on: the range that the route reads. From 0 to 1, the low end of the
/// travel is on the left, so an axis that rests at its high end has its 0 on the right.
/// </summary>
public readonly record struct ZoneStrip(double Left, double Right)
{
	private const double Start = 12.0;
	private const double Width = 364.0;

	/// <summary>What the value is like. Null for an axis.</summary>
	public NumberFacts? Number { get; init; }

	/// <summary>
	/// It has a cell for each number then, and a zone goes from the start of its first cell to the end of its last one. So on the strip, the zone
	/// "1 to 2" goes from 1 to 3. See <see cref="Place"/>.
	/// </summary>
	public bool IsWhole => Number is { IsWhole: true };

	/// <summary>How many zones there can be.</summary>
	public int Most => IsWhole ? (int)Math.Min(AxisZoneEdits.Most, Highest - Lowest) : AxisZoneEdits.Most;

	/// <summary>Nobody could see a zone in less.</summary>
	public double Least => Number is null ? 0.01 : IsWhole ? 1.0 : Step;

	/// <summary>How far one click on the arrows of a field goes.</summary>
	public double Step => Number is { } number ? ValueNumbers.Step(number) : 0.01;

	/// <summary>A value with its zones: over the usual range, and further if a zone is there.</summary>
	/// <param name="number">What the value is like.</param>
	/// <param name="zones">Their numbers, as they are stored.</param>
	public static ZoneStrip Of(NumberFacts number, IEnumerable<(double Min, double Max)> zones)
	{
		var (from, to) = ValueNumbers.Range(number);
		foreach (var (min, max) in zones)
		{
			(from, to) = (Math.Min(from, min), Math.Max(to, max));
		}

		return number.IsWhole ? new(Math.Floor(from), Math.Ceiling(to) + 1.0) { Number = number } : new(from, to) { Number = number };
	}

	/// <summary>Where a zone is on the strip.</summary>
	public (double Min, double Max) Place(double min, double max) => IsWhole ? (min, max + 1.0) : (min, max);

	/// <summary>The opposite: what is stored for a zone that is there.</summary>
	public (double Min, double Max) Stored(double min, double max) => IsWhole ? (min, max - 1.0) : (min, max);

	/// <summary>Where a number is. A whole one is in the middle of its cell.</summary>
	public double Place(double value) => IsWhole ? value + 0.5 : value;

	/// <summary>An edge in steps that are easy to read.</summary>
	/// <param name="value">On the strip.</param>
	/// <param name="isFine">Finer steps. Whole numbers have none.</param>
	public double Round(double value, bool isFine)
	{
		// Adding zero turns -0 into 0.
		if (Number is null)
		{
			return Math.Round(value, isFine ? 3 : 2) + 0.0;
		}

		var step = IsWhole ? 1.0 : isFine ? Step / 10.0 : Step;
		return Math.Round(Math.Round(value / step) * step, 9) + 0.0;
	}

	/// <summary>The name of a zone that has none, such as "1 to 2", "3" or "50 to 100 m".</summary>
	/// <param name="min">As it is stored.</param>
	/// <param name="max">As it is stored.</param>
	public string Text(double min, double max) => Number is { } number ? ValueNumbers.Zone(min, max, number.Unit) : AxisZoneEdits.Text(min, max);

	/// <summary>The numbers below the strip: its ends and its middle, or each whole number below its cell.</summary>
	public IEnumerable<(double X, string Text, string Anchor)> Scale()
	{
		if (!IsWhole)
		{
			var (left, right) = (DetailsText.Short(Left), DetailsText.Short(Right));
			return [(Start, left, "start"), (Start + Width / 2.0, DetailsText.Short(Middle), "middle"), (Start + Width, Number?.Unit is { } unit ? $"{right} {unit}" : right, "end")];
		}

		// As many as there is room for, always with the first one.
		var (strip, lowest, count) = (this, Lowest, (int)(Highest - Lowest));
		var width = Math.Max(DetailsText.Short(Lowest).Length, DetailsText.Short(Highest - 1.0).Length) * 7.0 + 10.0;
		var step = Math.Max(1, (int)Math.Ceiling(width * count / Width));
		return Enumerable.Range(0, count).Where(index => index % step == 0).Select(index => (strip.X(lowest + index + 0.5), DetailsText.Short(lowest + index), "middle")).ToArray();
	}

	/// <summary>Where one cell ends and the next one begins. Nothing if there are too many to tell them apart.</summary>
	public IEnumerable<double> Cells()
	{
		var (strip, lowest, count) = (this, Lowest, (int)(Highest - Lowest));
		return !IsWhole || count > 64 ? [] : Enumerable.Range(1, count - 1).Select(index => strip.X(lowest + index)).ToArray();
	}

	/// <param name="source">The axis as the route reads it, see <see cref="RouteReading"/>.</param>
	public static ZoneStrip Of(AxisSourceDto source) => source switch
	{
		DeviceAxisSourceDto { Mode: AxisMode.Unsigned, Invert: true } => new(1.0, 0.0),
		DeviceAxisSourceDto { Mode: AxisMode.Unsigned } => new(0.0, 1.0),
		_ => new(-1.0, 1.0),
	};

	public double Lowest => Math.Min(Left, Right);
	public double Highest => Math.Max(Left, Right);
	public double Middle => (Left + Right) / 2.0;

	/// <summary>How much the value changes over a distance in the drawing.</summary>
	public double Distance(double x) => x / Width * (Right - Left);

	public double X(double value) => Start + Math.Clamp((value - Left) / (Right - Left), 0.0, 1.0) * Width;
	public double ValueAt(double x) => Left + Math.Clamp((x - Start) / Width, 0.0, 1.0) * (Right - Left);

	/// <summary>
	/// Where on the strip a zone is true, as the start and the width of each part in the drawing: between its
	/// edges, or with an inverted one what is left and right of them.
	/// </summary>
	public (double X, double Width)[] TrueParts(double min, double max, bool isInverted)
	{
		var (from, to) = (Math.Min(X(min), X(max)), Math.Max(X(min), X(max)));
		if (!isInverted)
		{
			return [(from, to - from)];
		}

		(double X, double Width)[] outside = [(Start, from - Start), (to, Start + Width - to)];
		return [..outside.Where(static part => part.Width > 0.0)];
	}
}
