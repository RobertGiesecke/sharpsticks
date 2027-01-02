using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the zone of an axis can look like. The three arrows are one kind, and differ only in how they begin.</summary>
public enum AxisZoneShape
{
	Rectangle,
	Ellipse,

	/// <summary>An arrow around the grip.</summary>
	Twist,

	/// <summary>An arrow above the grip, from one side to the other.</summary>
	Sides,

	/// <summary>The same seen from its edge: away from the player and down.</summary>
	Forward,
}

/// <summary>A point of an arrow, in shares of the picture's width.</summary>
/// <param name="AlongX">The way along the arrow, with a length of 1.</param>
/// <param name="AlongY"><inheritdoc cref="AlongX" path="/node()"/></param>
/// <param name="Depth">From 1 for the nearest to -1 for the farthest. 0 if the arrow has no far half.</param>
public readonly record struct ArcPoint(double X, double Y, double AlongX, double AlongY, double Depth)
{
	/// <summary>Behind the device.</summary>
	public bool IsBack => Depth < -1e-9;
}

/// <summary>The arrows of axes on a picture (<see cref="AxisArc"/>): where they are, how they are drawn, and what dragging does to them.</summary>
public static class AxisArcs
{
	/// <summary>How many units of a drawing the width of the picture has.</summary>
	public const double Units = 1000.0;

	private const double MostWidth = 0.026;
	internal const double LeastRadius = 0.03;

	/// <summary>The half of a picture that was cut has the same arrow, by a smaller width.</summary>
	internal const double MostRadius = 6.0;

	/// <summary>Between the two ends, in degrees.</summary>
	private const double LeastSweep = 10.0;
	private const double MostSweep = 340.0;

	/// <summary>The least that is taken out of an arrow.</summary>
	private const double LeastGap = 1.0;

	/// <summary>How long a head is, in widths of the band.</summary>
	private const double HeadLength = 1.7;

	// ---- Geometry ------------------------------------------------------------------------------

	/// <summary>A point of the circle.</summary>
	/// <param name="zone">It has an arrow, as in everything below.</param>
	public static ArcPoint At(PictureZone zone, double angle)
	{
		var (arc, surface, (sin, cos)) = (zone.Arc!, ZoneSurface.Of(zone.Tilt), Math.SinCos(double.DegreesToRadians(angle)));
		var ((x, y), (alongX, alongY)) = (surface.ToPicture(cos, sin), surface.ToPicture(-sin, cos));
		var length = double.Hypot(alongX, alongY);
		// What is flat in the picture has no far half.
		return new(arc.X + arc.Radius * x, arc.Y + arc.Radius * y, alongX / length, alongY / length, arc.Behind && zone.Tilt is { } tilt ? -Math.Cos(double.DegreesToRadians(angle - tilt.Towards)) : 0.0);
	}

	/// <summary>The angle at which the axis has a value from -1 to 1. Each piece of a split arrow is for one half of the axis.</summary>
	public static double AngleOf(AxisArc arc, double value)
	{
		var (low, high) = arc.Gap is { } gap ? (gap.From, gap.To) : (Middle(arc), Middle(arc));
		return value < 0.0 ? double.Lerp(low, arc.From, Math.Min(-value, 1.0)) : double.Lerp(high, arc.To, Math.Min(value, 1.0));
	}

	public static double Middle(AxisArc arc) => (arc.From + arc.To) / 2.0;

	/// <summary>The one piece of the band, or the two of a split arrow.</summary>
	private static (double From, double To)[] Pieces(AxisArc arc) => arc.Gap is { } gap ? [(arc.From, gap.From), (gap.To, arc.To)] : [(arc.From, arc.To)];

	/// <summary>Where the handle for the size is: on the middle of the band, or of its longer piece, so that nothing of it is in the gap.</summary>
	private static double SizeAngle(AxisArc arc) => Pieces(arc).MaxBy(static piece => Math.Abs(piece.To - piece.From)) is var (from, to) ? (from + to) / 2.0 : 0.0;

	// Nearer parts are wider.
	private static double WidthAt(AxisArc arc, ArcPoint point) => WidthOf(arc) * (1.0 + 0.3 * point.Depth);

	private static double WidthOf(AxisArc arc) => Math.Min(MostWidth * arc.Scale, arc.Radius * 0.22);

	/// <summary>Where an arrow has its only head.</summary>
	/// <param name="rest">Where the axis rests, from -1 to 1.</param>
	/// <returns>True for the high end, false for the low one. Null if it has both.</returns>
	public static bool? OnlyHead(AxisArc? arc, double rest) => arc is { OneHead: true, Gap: null } && RestsAtEnd(rest) ? rest < 0.0 : null;

	public static bool RestsAtEnd(double rest) => Math.Abs(rest) >= DetailsInput.AtEnd;

	private static IEnumerable<bool> Ends(bool? only) => only is { } end ? [end] : [false, true];

	/// <summary>The band and its heads.</summary>
	/// <param name="only">See <see cref="OnlyHead"/>.</param>
	public static List<(bool IsBack, List<(double X, double Y)> Outline)> Whole(PictureZone zone, bool? only = null) =>
		[..Pieces(zone.Arc!).SelectMany(piece => Band(zone, piece.From, piece.To)), ..Ends(only).Select(isHigh => Head(zone, isHigh))];

	/// <summary>What is lit of an arrow: from where the axis rests to where it is, and the head once it is nearly at the end. Nothing lies in a gap.</summary>
	public static List<(bool IsBack, List<(double X, double Y)> Outline)> Lit(PictureZone zone, double rest, double value, bool? only = null)
	{
		var (arc, low, high) = (zone.Arc!, Math.Min(rest, value), Math.Max(rest, value));
		var parts = new List<(bool IsBack, List<(double X, double Y)> Outline)>();
		if (arc.Gap is not { } gap)
		{
			parts.AddRange(Band(zone, AngleOf(arc, rest), AngleOf(arc, value)));
		}
		else
		{
			if (low < 0.0)
			{
				parts.AddRange(Band(zone, high < 0.0 ? AngleOf(arc, high) : gap.From, AngleOf(arc, low)));
			}

			if (high > 0.0)
			{
				parts.AddRange(Band(zone, low > 0.0 ? AngleOf(arc, low) : gap.To, AngleOf(arc, high)));
			}
		}

		if (Math.Abs(value) > 0.98 && Ends(only).Contains(value > 0.0))
		{
			parts.Add(Head(zone, value > 0.0));
		}

		return parts;
	}

	/// <summary>The band between two angles, in pieces that are wholly in front or wholly behind.</summary>
	public static List<(bool IsBack, List<(double X, double Y)> Outline)> Band(PictureZone zone, double from, double to)
	{
		var pieces = new List<(bool IsBack, List<ArcPoint> Points)>();
		var steps = Math.Max(1, (int)Math.Ceiling(Math.Abs(to - from) / 1.5));
		for (var step = 0; step <= steps; step++)
		{
			var point = At(zone, from + (to - from) * step / steps);
			if (pieces.Count == 0 || pieces[^1].IsBack != point.IsBack)
			{
				pieces.Add((point.IsBack, pieces.Count == 0 ? [] : [pieces[^1].Points[^1]]));
			}

			pieces[^1].Points.Add(point);
		}

		return pieces.ConvertAll(piece =>
		{
			var outline = new List<(double X, double Y)>(piece.Points.Count * 2);
			outline.AddRange(piece.Points.Select(point => Beside(zone.Arc!, point, 0.5)));
			outline.AddRange(piece.Points.AsEnumerable().Reverse().Select(point => Beside(zone.Arc!, point, -0.5)));
			return (piece.IsBack, outline);
		});
	}

	private static (double X, double Y) Beside(AxisArc arc, ArcPoint point, double share, double along = 0.0)
	{
		var width = WidthAt(arc, point);
		return (point.X - point.AlongY * width * share + point.AlongX * width * along, point.Y + point.AlongX * width * share + point.AlongY * width * along);
	}

	// The way on at an end, along the angles.
	private static double WayOf(AxisArc arc, bool isHigh) => Math.Sign(arc.To - arc.From) * (isHigh ? 1.0 : -1.0);

	/// <summary>The head at an end.</summary>
	public static (bool IsBack, List<(double X, double Y)> Outline) Head(PictureZone zone, bool isHigh)
	{
		var (arc, point) = (zone.Arc!, End(zone, isHigh));
		return (point.IsBack, [Beside(arc, point, 1.25), Tip(zone, isHigh), Beside(arc, point, -1.25)]);
	}

	/// <summary>The tip of a head, or a place beyond it.</summary>
	/// <param name="along">In widths of the band.</param>
	public static (double X, double Y) Tip(PictureZone zone, bool isHigh, double along = HeadLength) => Beside(zone.Arc!, End(zone, isHigh), 0.0, along * WayOf(zone.Arc!, isHigh));

	private static ArcPoint End(PictureZone zone, bool isHigh) => At(zone, isHigh ? zone.Arc!.To : zone.Arc!.From);

	/// <summary>Half the size of a plus.</summary>
	private const double SignSize = 0.011;

	/// <summary>Where the plus or the minus of an end is: beyond its head. There the device would be if the arrow goes around it, so it is at the outer side of the head then.</summary>
	public static (double X, double Y) Sign(PictureZone zone, bool isHigh)
	{
		if (ShapeOf(zone) != AxisZoneShape.Twist)
		{
			return Tip(zone, isHigh, 2.6);
		}

		var (arc, point) = (zone.Arc!, End(zone, isHigh));
		var (x, y) = (point.X - arc.X, point.Y - arc.Y);
		var (length, away) = (Math.Max(double.Hypot(x, y), 1e-9), WidthAt(arc, point) * 1.25 + SignSize * arc.Scale * 1.8);
		return (point.X + x / length * away, point.Y + y / length * away);
	}

	/// <summary>How far to the left and to the right the signs of an arrow are, in shares of the picture's width.</summary>
	public static (double Left, double Right) SignsAcross(PictureZone zone, bool? only = null)
	{
		var (low, high, size) = (Sign(zone, only ?? false).X, Sign(zone, only ?? true).X, SignSize * zone.Arc!.Scale);
		return (Math.Min(low, high) - size, Math.Max(low, high) + size);
	}

	/// <summary>A plus and a minus at the heads, as the lines of a drawing. They are in front of everything, or nobody would see which way is which.</summary>
	public static string Signs(PictureZone zone, bool? only = null)
	{
		var size = Math.Round(SignSize * zone.Arc!.Scale * Units, 1);
		var path = new StringBuilder();
		foreach (var isHigh in Ends(only))
		{
			var (x, y) = Sign(zone, isHigh);
			path.Append(CultureInfo.InvariantCulture, $"M{x * Units - size:0.#} {y * Units:0.#}h{size * 2.0}");
			if (isHigh)
			{
				path.Append(CultureInfo.InvariantCulture, $"M{x * Units:0.#} {y * Units - size:0.#}v{size * 2.0}");
			}
		}

		return path.ToString();
	}

	/// <summary>The edges of the band where it is in front, for the line of a label. Of all of it if nothing is.</summary>
	/// <param name="isOuter">The edge that is away from the middle of the circle, or the other one.</param>
	public static ImmutableArray<(double X, double Y)> Edge(PictureZone zone, bool isOuter = true)
	{
		var arc = zone.Arc!;
		var steps = Math.Clamp((int)Math.Ceiling(Math.Abs(arc.To - arc.From) / 2.0), 8, 48);
		var angles = Enumerable.Range(0, steps + 1).Select(step => arc.From + (arc.To - arc.From) * step / steps);
		if (arc.Gap is { } gap)
		{
			var way = Math.Sign(arc.To - arc.From);
			angles = [..angles.Where(angle => (angle - gap.From) * way < 0.0), gap.From, gap.To, ..angles.Where(angle => (angle - gap.To) * way > 0.0)];
		}

		var points = angles.Select(angle => At(zone, angle)).ToList();
		var isAllBack = points.TrueForAll(static point => point.IsBack);
		return [..points.Where(point => isAllBack || !point.IsBack).Select(point =>
		{
			var (one, other) = (Beside(arc, point, 0.5), Beside(arc, point, -0.5));
			return double.Hypot(one.X - arc.X, one.Y - arc.Y) > double.Hypot(other.X - arc.X, other.Y - arc.Y) == isOuter ? one : other;
		})];
	}

	/// <summary>Where the line of a label can end at a head: at its corners and along its sides, but not at the tip, where the sign is.</summary>
	/// <returns>Also how near to the tip each is, up to 1.</returns>
	public static IEnumerable<((double X, double Y) Place, double ToTip, bool IsBack)> HeadSides(PictureZone zone, bool? only = null)
	{
		foreach (var isHigh in Ends(only))
		{
			var (isBack, outline) = Head(zone, isHigh);
			foreach (var corner in ((double X, double Y)[])[outline[0], outline[2]])
			{
				foreach (var part in (double[])[0.0, 0.2, 0.4, 0.6, 0.75])
				{
					yield return ((corner.X * (1.0 - part) + outline[1].X * part, corner.Y * (1.0 - part) + outline[1].Y * part), part, isBack);
				}
			}
		}
	}

	/// <summary>What the line of a label shouldn't go across: the band, the heads, and their signs.</summary>
	public static List<List<(double X, double Y)>> Shapes(PictureZone zone, bool? only = null)
	{
		var shapes = Whole(zone, only).ConvertAll(static part => part.Outline);
		foreach (var isHigh in Ends(only))
		{
			var around = SignSize * zone.Arc!.Scale * 1.4;
			var (x, y) = Sign(zone, isHigh);
			shapes.Add([(x - around, y - around), (x + around, y - around), (x + around, y + around), (x - around, y + around)]);
		}

		return shapes;
	}

	/// <summary>Outlines as the path of a drawing, see <see cref="Units"/>.</summary>
	public static string Path(IEnumerable<(bool IsBack, List<(double X, double Y)> Outline)> parts, bool? isBack = null)
	{
		var path = new StringBuilder();
		foreach (var part in parts)
		{
			if (isBack is { } wanted && part.IsBack != wanted)
			{
				continue;
			}

			for (var index = 0; index < part.Outline.Count; index++)
			{
				path.Append(CultureInfo.InvariantCulture, $"{(index == 0 ? 'M' : 'L')}{part.Outline[index].X * Units:0.#} {part.Outline[index].Y * Units:0.#}");
			}

			path.Append('Z');
		}

		return path.ToString();
	}

	// ---- The zone of an arrow ------------------------------------------------------------------

	/// <summary>The zone at the place of its arrow, as far as that is on the picture.</summary>
	public static PictureZone Boxed(DevicePicture picture, PictureZone zone)
	{
		if (zone.Arc is null)
		{
			return zone;
		}

		var ratio = LinkedZones.RatioOf(picture);
		var outline = Whole(zone).SelectMany(static part => part.Outline).ToList();
		var (left, right) = (Share(outline.Min(static point => point.X)), Share(outline.Max(static point => point.X)));
		var (top, bottom) = (Share(outline.Min(static point => point.Y) * ratio), Share(outline.Max(static point => point.Y) * ratio));
		return PictureEdits.Fit(zone with { X = left, Y = top, Width = right - left, Height = bottom - top });

		static double Share(double value) => Math.Clamp(value, 0.0, 1.0);
	}

	/// <summary>Which shape an arrow looks most like, as that is only stored if it lies by the view of its picture: lying around the grip, seen from the front, or nearly from its edge.</summary>
	/// <remarks>With the picture, <see cref="PictureViews.ShapeIn"/> knows it better.</remarks>
	public static AxisZoneShape ShapeOf(PictureZone zone) => zone switch
	{
		{ Arc.By: { } way } => PictureViews.ShapeOf(way),
		{ Arc: null } => zone.Shape == PictureZoneShape.Ellipse ? AxisZoneShape.Ellipse : AxisZoneShape.Rectangle,
		{ Tilt: not { Lean: >= 35.0 } } => AxisZoneShape.Sides,
		{ Tilt: { } tilt } => Math.Abs(Math.Sin(double.DegreesToRadians(tilt.Towards))) > 0.7 ? AxisZoneShape.Twist : AxisZoneShape.Forward,
	};

	/// <summary>The zone in another shape, about where it is. The stick is tilted around the same foot as it is twisted around, if the picture has an arrow for that below the zone.</summary>
	/// <inheritdoc cref="PictureViews.Shaped"/>
	/// <param name="rest">Where the axis rests. A new arrow of one that rests at an end has one head. Null if that isn't known.</param>
	public static PictureZone Shaped(DevicePicture picture, PictureZone zone, AxisZoneShape shape, double? top = null, bool isPlaced = false, double? rest = null)
	{
		if (shape is AxisZoneShape.Rectangle or AxisZoneShape.Ellipse)
		{
			return zone with { Arc = null, Tilt = zone.Arc is null ? zone.Tilt : null, Shape = shape == AxisZoneShape.Ellipse ? PictureZoneShape.Ellipse : PictureZoneShape.Rectangle };
		}

		// As wide as before, or as the others of the picture.
		var scale = zone.Arc?.Scale ?? picture.Zones.Select(static other => other.Arc?.Scale ?? 1.0).DefaultIfEmpty(1.0).Max();
		var arrow = picture.View is null ? Arrow(picture, zone, shape) : PictureViews.Shaped(picture, zone, shape, top, isPlaced);
		if (arrow.Arc is not { } arc)
		{
			return arrow;
		}

		arrow = arrow with { Arc = arc with { Scale = scale, OneHead = zone.Arc?.OneHead ?? rest is { } place && RestsAtEnd(place) } };
		return arc.Scale != scale ? Boxed(picture, arrow) : arrow;
	}

	private static PictureZone Arrow(DevicePicture picture, PictureZone zone, AxisZoneShape shape)
	{
		var ratio = LinkedZones.RatioOf(picture);
		var (x, y) = (zone.X + zone.Width / 2.0, (zone.Y + zone.Height / 2.0) / ratio);
		if (shape == AxisZoneShape.Twist)
		{
			// What was drawn around the grip is as wide and as flat as the arrow should be.
			return Boxed(picture, zone is { Arc: null, Tilt: null, Width: >= 0.08 and <= 0.5 }
				? Twist(zone, x, y, zone.Width / 2.0, double.RadiansToDegrees(Math.Acos(Math.Clamp(zone.Height / ratio / zone.Width, 0.2, 0.6))))
				: Twist(zone, x, y, 0.13));
		}

		if (zone.Arc is { } before)
		{
			// A twist is at the foot, and its own radius says nothing about how high the stick is.
			return Boxed(picture, Tilted(zone, shape, before.X, before.Y, ShapeOf(zone) == AxisZoneShape.Twist ? Math.Clamp(before.Y * 0.85, 0.15, 0.6) : before.Radius));
		}

		var foot = picture.Zones.Where(other => other.Id != zone.Id && ShapeOf(other) == AxisZoneShape.Twist && Math.Abs(other.Arc!.X - x) < 0.25 && other.Arc.Y - y > 0.12)
			.MinBy(other => Math.Abs(other.Arc!.X - x))?.Arc;
		var radius = Math.Min(0.6, Math.Max(0.15, 1.0 / ratio - y));
		return Boxed(picture, foot is null ? Tilted(zone, shape, x, y + radius, radius) : Tilted(zone, shape, foot.X, foot.Y, foot.Y - y));
	}

	/// <summary>A circle around the grip. Its far half is behind it.</summary>
	internal static PictureZone Twist(PictureZone zone, double x, double y, double radius, double lean = 70.0) => zone with
	{
		Tilt = new() { Lean = lean, Towards = -90.0 }, Arc = new() { X = x, Y = y, Radius = radius, From = 215.0, To = -35.0, Behind = true },
	};

	/// <summary>The stick swings around its foot, so the middle of the circle is there, and the arrow is above the grip. Forward and back it is seen nearly from its edge.</summary>
	internal static PictureZone Tilted(PictureZone zone, AxisZoneShape shape, double x, double y, double radius) => shape == AxisZoneShape.Forward
		? zone with { Tilt = new() { Lean = 63.0 }, Arc = new() { X = x, Y = y, Radius = radius, From = -114.0, To = -60.0, Behind = true } }
		: zone with { Tilt = null, Arc = new() { X = x, Y = y, Radius = radius, From = -106.0, To = -74.0 } };

	/// <summary>The other end is where the axis is high.</summary>
	public static PictureZone Swapped(PictureZone zone) => zone.Arc is { } arc
		? zone with { Arc = arc with { From = arc.To, To = arc.From, Gap = arc.Gap is { } gap ? new() { From = gap.To, To = gap.From } : null } }
		: zone;

	/// <summary>The least that is left of the band in each piece of a split arrow. The head is beyond it, so the piece is always longer than that.</summary>
	private static double LeastPiece(AxisArc arc) => double.RadiansToDegrees(0.5 * WidthOf(arc) / arc.Radius);

	/// <summary>Whether there would be anything to see between the two pieces.</summary>
	public static bool CanSplit(AxisArc arc) => Math.Abs(arc.To - arc.From) - 2.0 * LeastPiece(arc) >= 3.0 * LeastGap;

	/// <summary>The arrow in two pieces, with 40% of it taken out of its middle.</summary>
	public static PictureZone Split(DevicePicture picture, PictureZone zone)
	{
		if (zone.Arc is not { Gap: null } arc || !CanSplit(arc))
		{
			return zone;
		}

		var half = Math.Min(0.4 * Math.Abs(arc.To - arc.From), Math.Abs(arc.To - arc.From) - 2.0 * LeastPiece(arc)) / 2.0 * Math.Sign(arc.To - arc.From);
		return Boxed(picture, zone with { Arc = arc with { OneHead = false, Gap = new() { From = Middle(arc) - half, To = Middle(arc) + half } } });
	}

	/// <summary>The arrow in one piece again.</summary>
	public static PictureZone Joined(DevicePicture picture, PictureZone zone) => zone.Arc is { Gap: not null } arc ? Boxed(picture, zone with { Arc = arc with { Gap = null } }) : zone;

	/// <summary>
	/// The arrow with each end only as far out as its head and its sign are on the picture. Its gap stays, except where the shortest piece beside it would still be
	/// outside: nobody could see that end or take it, so that side of the gap comes in too.
	/// </summary>
	internal static PictureZone Shortened(DevicePicture picture, PictureZone zone)
	{
		var bottom = 1.0 / LinkedZones.RatioOf(picture);
		var middle = zone.Arc?.Gap is { } open ? (open.From + open.To) / 2.0 : 0.0;
		foreach (var isHigh in (ReadOnlySpan<bool>)[false, true])
		{
			while (zone.Arc is { } arc && !IsSeen(isHigh))
			{
				var next = Ended(arc, isHigh, (isHigh ? arc.To : arc.From) - WayOf(arc, isHigh));
				if (arc.Gap is null)
				{
					// The axis is in the middle where the arrow is, so that has to stay where it is.
					next = Ended(next, !isHigh, (isHigh ? arc.From : arc.To) - WayOf(arc, !isHigh));
				}

				if (Math.Abs(next.To - next.From) >= Math.Abs(arc.To - arc.From) - 1e-6)
				{
					var way = WayOf(arc, isHigh);
					if (arc.Gap is not { } gap || ((isHigh ? gap.To : gap.From) - middle) * way < 2.0 * LeastGap)
					{
						break;
					}

					next = isHigh ? arc with { To = arc.To - way, Gap = gap with { To = gap.To - way } } : arc with { From = arc.From - way, Gap = gap with { From = gap.From - way } };
				}

				zone = zone with { Arc = next };
			}
		}

		return Boxed(picture, zone);

		bool IsSeen(bool isHigh)
		{
			var (x, y) = Sign(zone, isHigh);
			var size = SignSize * zone.Arc!.Scale;
			return IsOn(x - size, y - size) && IsOn(x + size, y + size) && Head(zone, isHigh).Outline.TrueForAll(point => IsOn(point.X, point.Y));
		}

		bool IsOn(double x, double y) => x is >= 0.0 and <= 1.0 && y >= 0.0 && y <= bottom;
	}

	/// <summary>The arrow at another place. Its middle stays on the picture.</summary>
	/// <param name="x">How far to the right, as a share of the picture's width.</param>
	/// <param name="y">How far down, as a share of its height.</param>
	public static PictureZone Moved(DevicePicture picture, PictureZone zone, double x, double y)
	{
		var (middleX, middleY) = ZoneTilts.MiddleOf(zone);
		(x, y) = (Math.Clamp(x, -middleX, 1.0 - middleX), Math.Clamp(y, -middleY, 1.0 - middleY));
		return zone.Arc is { } arc ? Boxed(picture, zone with { Arc = arc with { X = arc.X + x, Y = arc.Y + y / LinkedZones.RatioOf(picture) } }) : zone;
	}

	// ---- Handles -------------------------------------------------------------------------------

	/// <summary>Where a handle is: at a head, at an inner end, or on the middle of the band.</summary>
	public static (double X, double Y) HandleOf(PictureZone zone, ZonePart part)
	{
		if (part is ZonePart.ArcFrom or ZonePart.ArcTo)
		{
			return Tip(zone, part == ZonePart.ArcTo, 0.6);
		}

		var at = At(zone, part switch
		{
			ZonePart.GapFrom when zone.Arc!.Gap is { } gap => gap.From,
			ZonePart.GapTo when zone.Arc!.Gap is { } gap => gap.To,
			_ => SizeAngle(zone.Arc!),
		});
		return (at.X, at.Y);
	}

	/// <summary>The arrow after one of its handles was dragged.</summary>
	/// <param name="start">As it was before.</param>
	/// <param name="now">As it is so far: an end goes on from there, and doesn't jump to the other half of the ellipse.</param>
	/// <param name="x">How far the pointer is from where it went down, as a share of the picture's width.</param>
	/// <param name="y">The same down, as a share of its height.</param>
	/// <param name="isBoth">With Shift: the other inner end goes along, so that the gap is moved.</param>
	public static PictureZone Dragged(DevicePicture picture, PictureZone start, PictureZone now, ZonePart part, double x, double y, bool isBoth = false)
	{
		if (start.Arc is not { } arc)
		{
			return start;
		}

		var from = HandleOf(start, part);
		var to = (X: from.X + x, Y: from.Y + y / LinkedZones.RatioOf(picture));
		return Boxed(picture, start with { Arc = part switch
		{
			ZonePart.ArcFrom => Ended(arc, false, Nearest((now.Arc ?? arc).From, tried => Tip(start with { Arc = arc with { From = tried } }, false, 0.6))),
			ZonePart.ArcTo => Ended(arc, true, Nearest((now.Arc ?? arc).To, tried => Tip(start with { Arc = arc with { To = tried } }, true, 0.6))),
			ZonePart.GapFrom => Opened(arc, false, Nearest((now.Arc?.Gap ?? arc.Gap)?.From ?? 0.0, Inner), isBoth),
			ZonePart.GapTo => Opened(arc, true, Nearest((now.Arc?.Gap ?? arc.Gap)?.To ?? 0.0, Inner), isBoth),
			ZonePart.ArcSize => Sized(),
			_ => arc,
		} });

		(double X, double Y) Inner(double angle) => At(start, angle) is var point ? (point.X, point.Y) : default;

		double Nearest(double angle, Func<double, (double X, double Y)> at)
		{
			var (best, least) = (angle, double.MaxValue);
			for (var step = -80; step <= 80; step++)
			{
				var tried = angle + step * 0.5;
				var (atX, atY) = at(tried);
				var distance = Math.Pow(atX - to.X, 2.0) + Math.Pow(atY - to.Y, 2.0);
				if (distance < least)
				{
					(best, least) = (tried, distance);
				}
			}

			return best;
		}

		// Outwards it gets larger, and along the circle both ends go along.
		AxisArc Sized()
		{
			var (atX, atY) = ZoneSurface.Of(start.Tilt).FromPicture(to.X - arc.X, to.Y - arc.Y);
			var over = double.RadiansToDegrees(Math.Atan2(atY, atX)) - SizeAngle(arc);
			return Shifted(arc with { Radius = Math.Clamp(double.Hypot(atX, atY), LeastRadius, MostRadius) }, over - 360.0 * Math.Round(over / 360.0));
		}
	}

	/// <summary>The arrow after an arrow key on one of its handles.</summary>
	/// <param name="x">-1 or 1 for the keys to the sides.</param>
	/// <param name="y">-1 for up, 1 for down.</param>
	/// <param name="isLarge">With Shift. For an inner end it means the same as while dragging: the other one goes along.</param>
	public static PictureZone Nudged(DevicePicture picture, PictureZone zone, ZonePart part, int x, int y, bool isLarge)
	{
		if (zone.Arc is not { } arc)
		{
			return zone;
		}

		var (steps, way) = (isLarge ? 5.0 : 1.0, x - y);
		return Boxed(picture, zone with { Arc = part switch
		{
			ZonePart.ArcFrom => Ended(arc, false, arc.From + 2.0 * steps * way),
			ZonePart.ArcTo => Ended(arc, true, arc.To + 2.0 * steps * way),
			ZonePart.GapFrom when arc.Gap is { } gap => Opened(arc, false, gap.From + way, isLarge),
			ZonePart.GapTo when arc.Gap is { } gap => Opened(arc, true, gap.To + way, isLarge),
			ZonePart.ArcSize when x != 0 => Shifted(arc, 2.0 * steps * x),
			ZonePart.ArcSize => arc with { Radius = Math.Clamp(arc.Radius * (1.0 - 0.02 * steps * y), LeastRadius, MostRadius) },
			_ => arc,
		} });
	}

	// Both ends, and no angle far from 0.
	private static AxisArc Shifted(AxisArc arc, double over)
	{
		over -= 360.0 * Math.Round((Middle(arc) + over) / 360.0);
		return arc with { From = arc.From + over, To = arc.To + over, Gap = arc.Gap is { } gap ? new() { From = gap.From + over, To = gap.To + over } : null };
	}

	/// <summary>The arrow with an inner end at another angle. Both pieces stay at least as long as their heads, and apart.</summary>
	/// <param name="isBoth">The gap is moved, and not made larger or smaller.</param>
	private static AxisArc Opened(AxisArc arc, bool isHigh, double angle, bool isBoth)
	{
		if (arc.Gap is not { } gap)
		{
			return arc;
		}

		// Along the arrow, from its low end.
		var (way, length, least) = (Math.Sign(arc.To - arc.From), Math.Abs(arc.To - arc.From), LeastPiece(arc));
		var (low, high, to) = ((gap.From - arc.From) * way, (gap.To - arc.From) * way, (angle - arc.From) * way);
		if (isBoth)
		{
			var over = Within(to - (isHigh ? high : low), least - low, length - least - high);
			(low, high) = (low + over, high + over);
		}
		else if (isHigh)
		{
			high = Within(to, low + LeastGap, length - least);
		}
		else
		{
			low = Within(to, least, high - LeastGap);
		}

		return arc with { Gap = new() { From = arc.From + low * way, To = arc.From + high * way } };

		// A small arrow can have pieces that are shorter than wanted already. They get no shorter then.
		static double Within(double value, double least, double most) => least > most ? Math.Clamp(value, Math.Min(least, 0.0), Math.Max(most, 0.0)) : Math.Clamp(value, least, most);
	}

	// The ends stay apart, and don't change their order: that is what "Swap" is for.
	private static AxisArc Ended(AxisArc arc, bool isHigh, double angle)
	{
		var (other, way) = (isHigh ? arc.From : arc.To, WayOf(arc, isHigh));
		var least = arc.Gap is { } gap ? Math.Min(((isHigh ? gap.To : gap.From) - other) * way + LeastPiece(arc), MostSweep) : LeastSweep;
		var ended = other + Math.Clamp((angle - other) * way, least, MostSweep) * way;
		return isHigh ? arc with { To = ended } : arc with { From = ended };
	}
}
