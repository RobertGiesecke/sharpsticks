using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>From the surface of a tilted zone into the picture, without perspective: the point (x, y) of the surface is at (Ax + Cy, Bx + Dy). As in a matrix of CSS.</summary>
public readonly record struct ZoneSurface(double A, double B, double C, double D)
{
	/// <param name="tilt">Null for one that is flat in the picture.</param>
	public static ZoneSurface Of(ZoneTilt? tilt)
	{
		if (tilt is null)
		{
			return new(1.0, 0.0, 0.0, 1.0);
		}

		// The surface gets shorter only along the way that the pin points.
		var shorter = Math.Cos(double.DegreesToRadians(tilt.Lean)) - 1.0;
		var ((sin, cos), (turnSin, turnCos)) = (Math.SinCos(double.DegreesToRadians(tilt.Towards)), Math.SinCos(double.DegreesToRadians(tilt.Turn)));
		var (xx, xy, yy) = (1.0 + shorter * cos * cos, shorter * cos * sin, 1.0 + shorter * sin * sin);
		return new(xx * turnCos + xy * turnSin, xy * turnCos + yy * turnSin, xy * turnCos - xx * turnSin, yy * turnCos - xy * turnSin);
	}

	public (double X, double Y) ToPicture(double x, double y) => (A * x + C * y, B * x + D * y);

	/// <summary>It is there for every tilt: none is so far that the surface is only a line.</summary>
	public (double X, double Y) FromPicture(double x, double y)
	{
		var all = A * D - B * C;
		return ((D * x - C * y) / all, (A * y - B * x) / all);
	}
}

/// <summary>Zones that lie at an angle, so that the directions of a hat or a wheel follow the part in the photo. The ratio is the width of the picture by its height.</summary>
public static class ZoneTilts
{
	/// <summary>The step of a turn with Shift.</summary>
	public const double TurnStep = 15.0;

	/// <summary>Nearer to the middle of the ball than this, the zone is flat: nobody could hit that otherwise.</summary>
	private const double FlatWithin = 5.0;

	/// <summary>Nothing at all for a zone that is flat and not turned.</summary>
	public static ZoneTilt? Tidy(ZoneTilt? tilt)
	{
		if (tilt is null)
		{
			return null;
		}

		var (lean, turn) = (tilt.Lean < FlatWithin ? 0.0 : Math.Round(Math.Min(tilt.Lean, ZoneTilt.MostLean), 1), Around(tilt.Turn));
		return lean == 0.0 && turn == 0.0 ? null : new() { Lean = lean, Towards = lean == 0.0 ? 0.0 : Around(tilt.Towards), Turn = turn };
	}

	private static double Around(double angle) => Math.Round(angle - 360.0 * Math.Round(angle / 360.0), 1);

	/// <summary>The zone with another tilt. An arrow has no turn: it has ends.</summary>
	public static PictureZone With(DevicePicture picture, PictureZone zone, ZoneTilt? tilt) => zone.Arc is null
		? zone with { Tilt = Tidy(tilt) }
		// Its own tilt from now on, and no longer that of the view.
		: AxisArcs.Boxed(picture, zone with { Tilt = Tidy(tilt is null ? null : tilt with { Turn = 0.0 }), Arc = zone.Arc with { By = null } });

	/// <summary>The tilt after its pin was moved to a place on the ball, seen from above.</summary>
	/// <param name="x">From the middle of the ball, whose radius is 1.</param>
	/// <param name="y">Down.</param>
	public static ZoneTilt Leaning(ZoneTilt? tilt, double x, double y) => (tilt ?? new()) with
	{
		Lean = Math.Min(double.RadiansToDegrees(Math.Asin(Math.Min(double.Hypot(x, y), 1.0))), ZoneTilt.MostLean), Towards = x == 0.0 && y == 0.0 ? 0.0 : double.RadiansToDegrees(Math.Atan2(y, x)),
	};

	/// <summary>Where the pin is on the ball.</summary>
	public static (double X, double Y) PinOf(ZoneTilt? tilt)
	{
		if (tilt is null)
		{
			return (0.0, 0.0);
		}

		var ((sin, cos), length) = (Math.SinCos(double.DegreesToRadians(tilt.Towards)), Math.Sin(double.DegreesToRadians(tilt.Lean)));
		return (cos * length, sin * length);
	}

	public static bool IsTilted(PictureZone zone) => zone is { Tilt: not null, Arc: null };

	/// <summary>The border of a zone as it is seen, around its middle. The points follow each other, and are close enough for the end of a line.</summary>
	/// <param name="width">Of the zone, before it leans. In any unit that is the same in both directions.</param>
	/// <param name="height"><inheritdoc cref="Outline" path="/param[@name='width']/node()"/></param>
	public static ImmutableArray<(double X, double Y)> Outline(PictureZone zone, double width, double height)
	{
		const int points = 48;
		var surface = ZoneSurface.Of(zone.Tilt);
		var outline = ImmutableArray.CreateBuilder<(double X, double Y)>(points);
		for (var point = 0; point < points; point++)
		{
			if (zone.Shape == PictureZoneShape.Ellipse)
			{
				var (sin, cos) = Math.SinCos(point * 2.0 * Math.PI / points);
				outline.Add(surface.ToPicture(cos * width / 2.0, sin * height / 2.0));
				continue;
			}

			const int perSide = points / 4;
			var (side, along) = (point / perSide, (double)(point % perSide) / perSide - 0.5);
			var (x, y) = side switch { 0 => (along, -0.5), 1 => (0.5, along), 2 => (-along, 0.5), _ => (-0.5, -along) };
			outline.Add(surface.ToPicture(x * width, y * height));
		}

		return outline.MoveToImmutable();
	}

	/// <summary>Whether two zones cover each other as they are seen. Of zones without a hollow side it is enough to look along each of their sides.</summary>
	public static bool Overlap(PictureZone one, PictureZone other, double ratio)
	{
		var (first, second) = (Placed(one), Placed(other));
		return !IsApart(first, second) && !IsApart(second, first);

		(double X, double Y)[] Placed(PictureZone zone)
		{
			var (middleX, middleY) = (zone.X + zone.Width / 2.0, (zone.Y + zone.Height / 2.0) / ratio);
			return [..Outline(zone, zone.Width, zone.Height / ratio).Select(point => (point.X + middleX, point.Y + middleY))];
		}

		static bool IsApart((double X, double Y)[] of, (double X, double Y)[] from)
		{
			for (var index = 0; index < of.Length; index++)
			{
				var (start, end) = (of[index], of[(index + 1) % of.Length]);
				var (acrossX, acrossY) = (end.Y - start.Y, start.X - end.X);
				if (from.Min(point => (point.X - start.X) * acrossX + (point.Y - start.Y) * acrossY) >= -1e-12)
				{
					return true;
				}
			}

			return false;
		}
	}

	/// <summary>From where to where a line is inside of an outline, as shares of its length.</summary>
	/// <param name="points">In the order of <see cref="Outline"/>.</param>
	/// <returns>Null if it passes beside it.</returns>
	public static (double Enter, double Leave)? Inside((double X, double Y) from, (double X, double Y) to, IReadOnlyList<(double X, double Y)> points)
	{
		var (enter, leave) = (0.0, 1.0);
		for (var index = 0; index < points.Count; index++)
		{
			var (start, end) = (points[index], points[(index + 1) % points.Count]);
			var (acrossX, acrossY) = (end.Y - start.Y, start.X - end.X);
			var (outside, change) = ((from.X - start.X) * acrossX + (from.Y - start.Y) * acrossY, (to.X - from.X) * acrossX + (to.Y - from.Y) * acrossY);
			if (Math.Abs(change) < 1e-9)
			{
				if (outside > 0.0)
				{
					return null;
				}
			}
			else if (change < 0.0)
			{
				enter = Math.Max(enter, -outside / change);
			}
			else
			{
				leave = Math.Min(leave, -outside / change);
			}
		}

		return enter < leave ? (enter, leave) : null;
	}

	/// <summary>A zone that was placed as if another one were flat, at its place on the surface of that one.</summary>
	/// <param name="isBack">The other way round: from the surface to where it would be on a flat one.</param>
	public static PictureZone OnSurface(PictureZone zone, ZoneTilt? tilt, (double X, double Y) middle, double ratio, bool isBack = false)
	{
		if (tilt is null)
		{
			return zone;
		}

		var (surface, x, y) = (ZoneSurface.Of(tilt), zone.X + zone.Width / 2.0 - middle.X, (zone.Y + zone.Height / 2.0 - middle.Y) / ratio);
		var (atX, atY) = isBack ? surface.FromPicture(x, y) : surface.ToPicture(x, y);
		return zone with { X = middle.X + atX - zone.Width / 2.0, Y = middle.Y + atY * ratio - zone.Height / 2.0 };
	}

	public static (double X, double Y) MiddleOf(PictureZone zone) => (zone.X + zone.Width / 2.0, zone.Y + zone.Height / 2.0);

	/// <summary>The zone after its lower right corner, as it is on the surface, was dragged. The opposite one stays where it is seen.</summary>
	/// <param name="x">How far to the right in the picture, as a share of its width.</param>
	/// <param name="y">How far down in the picture, as a share of its height.</param>
	public static PictureZone Dragged(PictureZone zone, double x, double y, double ratio)
	{
		var (wider, higher) = ZoneSurface.Of(zone.Tilt).FromPicture(x, y / ratio);
		return Sized(zone, zone.Width + wider, zone.Height + higher * ratio, ratio);
	}

	/// <summary>The zone with another size. The corner that is the upper left one on the surface stays.</summary>
	public static PictureZone Sized(PictureZone zone, double width, double height, double ratio)
	{
		if (zone.Tilt is null)
		{
			return PictureEdits.Sized(zone, width, height);
		}

		(width, height) = (Math.Clamp(width, PictureEdits.LeastSide, 1.0), Math.Clamp(height, PictureEdits.LeastSide, 1.0));
		var ((middleX, middleY), (overX, overY)) = (MiddleOf(zone), ZoneSurface.Of(zone.Tilt).ToPicture((width - zone.Width) / 2.0, (height - zone.Height) / ratio / 2.0));
		return PictureEdits.Fit(zone with { Width = width, Height = height, X = middleX + overX - width / 2.0, Y = middleY + overY * ratio - height / 2.0 });
	}

	/// <summary>Where the corner is that resizes a zone, or with -1 for y and 0 for x the middle of its upper side.</summary>
	/// <param name="gap">How far outside, as a share of the picture's width.</param>
	/// <returns>As shares of the picture.</returns>
	public static (double X, double Y) EdgeOf(PictureZone zone, int x, int y, double gap, double ratio)
	{
		var ((middleX, middleY), (atX, atY)) = (MiddleOf(zone), ZoneSurface.Of(zone.Tilt).ToPicture(x * zone.Width / 2.0, y * zone.Height / ratio / 2.0));
		var length = Math.Max(double.Hypot(atX, atY), 1e-6);
		return (middleX + atX * (1.0 + gap / length), middleY + atY * (1.0 + gap / length) * ratio);
	}

	/// <summary>The zone turned on its surface so that its upper side is towards a point of the picture.</summary>
	/// <param name="isStepped">With Shift.</param>
	public static PictureZone TurnedTo(PictureZone zone, (double X, double Y) to, double ratio, bool isStepped)
	{
		var ((middleX, middleY), tilt) = (MiddleOf(zone), zone.Tilt ?? new());
		var (x, y) = ZoneSurface.Of(tilt with { Turn = 0.0 }).FromPicture(to.X - middleX, (to.Y - middleY) / ratio);
		if (double.Hypot(x, y) < 1e-6)
		{
			return zone;
		}

		var turn = double.RadiansToDegrees(Math.Atan2(y, x)) + 90.0;
		return zone with { Tilt = Tidy(tilt with { Turn = isStepped ? Math.Round(turn / TurnStep) * TurnStep : turn }) };
	}

	/// <summary>Whether a turn of a zone can be seen. It can't of a circle without anything in it.</summary>
	public static bool CanTurn(PictureZone zone, double ratio, bool hasSigns) => zone.Arc is null && (hasSigns || zone.Shape != PictureZoneShape.Ellipse || Math.Abs(zone.Width - zone.Height / ratio) > 0.03 * zone.Width);
}
