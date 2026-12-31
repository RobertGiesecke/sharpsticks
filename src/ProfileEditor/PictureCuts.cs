using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A line across a picture, between two places on its edge. In shares of its width and height.</summary>
public readonly record struct CutLine(double X1, double Y1, double X2, double Y2)
{
	/// <summary>Above 0 on the first side, which is the left or the upper one.</summary>
	/// <param name="ratio">The width of the picture by its height.</param>
	public double SideOf(double x, double y, double ratio) => (X2 - X1) * (y - Y1) / ratio - (Y2 - Y1) / ratio * (x - X1);
}

/// <summary>A picture that was cut out of another one.</summary>
/// <param name="File">See <see cref="DevicePicture.File"/>.</param>
/// <param name="Left">Where it was, in shares of the other one, as the three behind it.</param>
public sealed record CutPart(string File, int Width, int Height, double Left, double Top, double Across, double Down);

/// <summary>Cuts a picture in two: the line, which zone goes where, and both pictures after it.</summary>
public static class PictureCuts
{
	/// <summary>Less than this isn't left on either side, as a share of the picture.</summary>
	private const double LeastSide = 0.03;

	private const double KeyStep = 0.01;

	/// <summary>From top to bottom, or from side to side.</summary>
	public static CutLine Straight(double at, bool isAcross = false) => isAcross ? new(1.0, at, 0.0, at) : new(at, 0.0, at, 1.0);

	// ---- The line ------------------------------------------------------------------------------

	/// <summary>The line at another place, just as slanted. Where that would leave nothing on a side, it stays.</summary>
	/// <param name="x">How far to the right, as a share of the width.</param>
	/// <param name="y">How far down, as a share of the height.</param>
	public static CutLine Moved(CutLine line, double x, double y)
	{
		// Both ends go on along the line until they are on the edge again.
		var (fromX, fromY, wayX, wayY) = (line.X1 + x, line.Y1 + y, line.X2 - line.X1, line.Y2 - line.Y1);
		var (enter, leave) = (double.NegativeInfinity, double.PositiveInfinity);
		foreach (var (from, way) in (ReadOnlySpan<(double, double)>)[(fromX, wayX), (fromY, wayY)])
		{
			if (Math.Abs(way) < 1e-9)
			{
				if (from is < 0.0 or > 1.0)
				{
					return line;
				}

				continue;
			}

			var (one, other) = (-from / way, (1.0 - from) / way);
			(enter, leave) = (Math.Max(enter, Math.Min(one, other)), Math.Min(leave, Math.Max(one, other)));
		}

		return enter < leave && double.IsFinite(enter) && double.IsFinite(leave) ? Tried(line, new(In(fromX + wayX * enter), In(fromY + wayY * enter), In(fromX + wayX * leave), In(fromY + wayY * leave))) : line;
	}

	/// <summary>The line with one end at the place of the edge that is nearest to a point.</summary>
	public static CutLine Ended(CutLine line, bool isSecond, double x, double y, double ratio)
	{
		(x, y) = (In(x), In(y));
		var sides = ((double Away, double X, double Y)[])[(x, 0.0, y), (1.0 - x, 1.0, y), (y / ratio, x, 0.0), ((1.0 - y) / ratio, x, 1.0)];
		var (_, atX, atY) = sides.MinBy(static side => side.Away);
		return Tried(line, isSecond ? line with { X2 = atX, Y2 = atY } : line with { X1 = atX, Y1 = atY });
	}

	/// <summary>The line, or one end of it, after an arrow key.</summary>
	/// <param name="end">Null for the whole line, otherwise whether it is the second end.</param>
	public static CutLine Nudged(CutLine line, bool? end, int x, int y, bool isLarge, double ratio)
	{
		var step = isLarge ? KeyStep * 5.0 : KeyStep;
		return end is not { } isSecond ? Moved(line, x * step, y * step)
			: Ended(line, isSecond, (isSecond ? line.X2 : line.X1) + x * step, (isSecond ? line.Y2 : line.Y1) + y * step, ratio);
	}

	private static double In(double value) => Math.Clamp(value, 0.0, 1.0);

	private static CutLine Tried(CutLine before, CutLine line) => FirstSide(line).Area is >= LeastSide and <= 1.0 - LeastSide ? line : before;

	/// <summary>How large the side is where <see cref="CutLine.SideOf"/> is above 0, and where its middle is.</summary>
	private static (double Area, double X, double Y) FirstSide(CutLine line)
	{
		var corners = ((double X, double Y)[])[(0.0, 0.0), (1.0, 0.0), (1.0, 1.0), (0.0, 1.0)];
		var kept = new List<(double X, double Y)>(6);
		for (var index = 0; index < corners.Length; index++)
		{
			var (one, other) = (corners[index], corners[(index + 1) % corners.Length]);
			var (from, to) = (line.SideOf(one.X, one.Y, 1.0), line.SideOf(other.X, other.Y, 1.0));
			if (from >= 0.0)
			{
				kept.Add(one);
			}

			if (from > 0.0 != to > 0.0 && from != to)
			{
				var share = from / (from - to);
				kept.Add((one.X + (other.X - one.X) * share, one.Y + (other.Y - one.Y) * share));
			}
		}

		var (area, x, y) = (0.0, 0.0, 0.0);
		for (var index = 0; index < kept.Count; index++)
		{
			var (one, other) = (kept[index], kept[(index + 1) % kept.Count]);
			var part = one.X * other.Y - other.X * one.Y;
			(area, x, y) = (area + part / 2.0, x + (one.X + other.X) * part / 6.0, y + (one.Y + other.Y) * part / 6.0);
		}

		return area < 1e-9 ? default : (area, x / area, y / area);
	}

	/// <summary>The same line, so that its first side is the left or the upper one.</summary>
	/// <returns>Also whether the two are beside each other, and not one above the other.</returns>
	public static (CutLine Line, bool IsBeside) InOrder(CutLine line, double ratio)
	{
		// The middle of all of it is the mean of both, so the other one is on the opposite side.
		var (_, x, y) = FirstSide(line);
		var (toRight, down) = (0.5 - x, (0.5 - y) / ratio);
		var isBeside = Math.Abs(toRight) >= Math.Abs(down);
		return ((isBeside ? toRight : down) >= 0.0 ? line : new(line.X2, line.Y2, line.X1, line.Y1), isBeside);
	}

	// ---- What goes where -----------------------------------------------------------------------

	/// <summary>Whether a zone goes to the first side: the one where its middle is, or for an arrow its foot.</summary>
	/// <param name="line">From <see cref="InOrder"/>.</param>
	public static bool IsFirst(CutLine line, PictureZone zone, double ratio)
	{
		var (x, y) = zone.Arc is { } arc ? (arc.X, arc.Y * ratio) : ZoneTilts.MiddleOf(zone);
		return line.SideOf(x, y, ratio) >= 0.0;
	}

	/// <summary>What must not be cut off when a side is made smaller: all of its zones. As left, top, right and bottom, or nothing without a zone.</summary>
	public static double[] BoxOf(CutLine line, DevicePicture picture, bool isFirst)
	{
		// The signs of an arrow are beyond its heads.
		const double around = 0.03;
		var ratio = LinkedZones.RatioOf(picture);
		var points = picture.Zones.Where(zone => IsFirst(line, zone, ratio) == isFirst).SelectMany(zone =>
		{
			if (zone.Arc is not null)
			{
				return [(zone.X - around, zone.Y - around * ratio), (zone.X + zone.Width + around, zone.Y + zone.Height + around * ratio)];
			}

			var (x, y) = ZoneTilts.MiddleOf(zone);
			return ZoneTilts.Outline(zone, zone.Width, zone.Height / ratio).Select(point => (X: x + point.X, Y: y + point.Y * ratio));
		}).ToList();
		return points.Count == 0 ? [] : [In(points.Min(static point => point.X)), In(points.Min(static point => point.Y)), In(points.Max(static point => point.X)), In(points.Max(static point => point.Y))];
	}

	/// <summary>Puts the two pictures in the place of the one. Each zone keeps its place on the device.</summary>
	/// <param name="line">From <see cref="InOrder"/>.</param>
	public static ProfileDocument Cut(ProfileDocument document, string alias, string pictureId, CutLine line, bool isBeside, CutPart first, CutPart second) => PictureEdits.Change(document, alias, pictures =>
	{
		if (pictures.FirstOrDefault(picture => picture.Id == pictureId) is not { } picture || !DevicePictures.IsFileName(first.File) || !DevicePictures.IsFileName(second.File))
		{
			return pictures;
		}

		var (at, others) = (pictures.IndexOf(picture), pictures.Remove(picture));
		var one = Part(first, true, PictureEdits.FreeName(others, $"{picture.Name ?? "Picture"}, {(isBeside ? "left" : "top")}")) with { Id = picture.Id };
		var other = Part(second, false, PictureEdits.FreeName(others.Add(one), $"{picture.Name ?? "Picture"}, {(isBeside ? "right" : "bottom")}")) with { Id = PictureEdits.NewId("p", pictures.Select(static picture => picture.Id)) };
		return others.Insert(at, other).Insert(at, one);

		DevicePicture Part(CutPart part, bool isFirst, string name)
		{
			var ratio = LinkedZones.RatioOf(picture);
			var view = picture.View is { } stands && line.SideOf(stands.X, stands.Y * ratio, ratio) >= 0.0 == isFirst ? stands : null;
			var cut = new DevicePicture
			{
				Id = picture.Id, File = part.File, Name = name, Width = part.Width, Height = part.Height,
				View = view is null ? null : view with { X = AcrossOf(view.X), Y = DownOf(view.Y), Radius = view.Radius / part.Across },
			};
			return cut with { Zones = [..picture.Zones.Where(zone => IsFirst(line, zone, ratio) == isFirst).Select(Placed)] };

			// Lengths of an arrow and of the view are in widths of the picture, also those down.
			double AcrossOf(double x) => (x - part.Left) / part.Across;
			double DownOf(double y) => (y - part.Top / ratio) / part.Across;

			PictureZone Placed(PictureZone zone)
			{
				// A label that was put on the other side goes back to its zone.
				var stays = zone is { LabelX: { } x, LabelY: { } y } && line.SideOf(x, y, ratio) >= 0.0 == isFirst;
				var placed = zone with
				{
					X = AcrossOf(zone.X), Y = (zone.Y - part.Top) / part.Down, Width = zone.Width / part.Across, Height = zone.Height / part.Down,
					LabelX = stays ? AcrossOf(zone.LabelX!.Value) : null, LabelY = stays ? (zone.LabelY!.Value - part.Top) / part.Down : null,
				};
				return zone.Arc is not { } arc ? PictureEdits.Fit(placed) : AxisArcs.Boxed(cut, placed with
				{
					Arc = arc with { X = AcrossOf(arc.X), Y = DownOf(arc.Y), Radius = arc.Radius / part.Across, By = view is null ? null : arc.By, Scale = arc.Scale / part.Across },
				});
			}
		}
	});
}
