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

/// <summary>What the handles stand on that tilt a zone, or all zones of a control as one piece. Lengths and places are shares of the picture's width, also those down.</summary>
/// <param name="X">The middle, which stays where it is. For an arrow its foot.</param>
/// <param name="Y"><inheritdoc cref="TiltFrame" path="/param[@name='X']/node()"/></param>
/// <param name="HalfWidth">How far it goes to each side, on its surface.</param>
/// <param name="HalfHeight">The same up and down.</param>
public readonly record struct TiltFrame(double X, double Y, double HalfWidth, double HalfHeight, ZoneTilt? Tilt)
{
	/// <summary>How long the pin is when it lies in the picture: longer than the zone, but long enough for a steady hand, and an arrow is large.</summary>
	/// <param name="width">Of the picture, in pixels.</param>
	public double PinLength(double width) => Math.Clamp(1.3 * Math.Max(HalfWidth, HalfHeight) * width, 40.0, 120.0) / width;

	/// <summary>The end of the pin.</summary>
	/// <param name="width"><inheritdoc cref="PinLength" path="/param[@name='width']/node()"/></param>
	public (double X, double Y) PinAt(double width) => ZoneTilts.PinOf(Tilt) is var (x, y) && PinLength(width) is var length ? (X + x * length, Y + y * length) : default;

	/// <summary>The mark for the upper side. It is outside of the zone, and goes farther out where the end of the pin would cover it.</summary>
	/// <param name="width"><inheritdoc cref="PinLength" path="/param[@name='width']/node()"/></param>
	public (double X, double Y) UpAt(double width)
	{
		const double outside = 22.0;
		const double apart = 18.0;
		var (x, y) = ZoneSurface.Of(Tilt).ToPicture(0.0, -1.0);
		var length = double.Hypot(x, y);
		(x, y) = (x / length, y / length);
		var ((pinX, pinY), distance) = (PinAt(width), HalfHeight * length + outside / width);
		while (double.Hypot(X + x * distance - pinX, Y + y * distance - pinY) < apart / width)
		{
			distance += 2.0 / width;
		}

		return (X + x * distance, Y + y * distance);
	}

	/// <summary>Where the line to that mark begins: at the edge, so that it covers no sign.</summary>
	public (double X, double Y) UpEdge => ZoneSurface.Of(Tilt).ToPicture(0.0, -HalfHeight) is var (x, y) ? (X + x, Y + y) : default;

	/// <summary>The tilt after the pin was dragged, or the zone itself, from where it was.</summary>
	/// <param name="x">How far to the right, as a share of the picture's width.</param>
	/// <param name="y">The same down.</param>
	/// <param name="width"><inheritdoc cref="PinLength" path="/param[@name='width']/node()"/></param>
	public ZoneTilt Leaned(double x, double y, double width)
	{
		var ((pinX, pinY), length) = (ZoneTilts.PinOf(Tilt), PinLength(width));
		return ZoneTilts.Leaning(Tilt, pinX + x / length, pinY + y / length);
	}

	/// <summary>The tilt with the upper side towards a point of the picture.</summary>
	/// <param name="x">As <see cref="X"/>.</param>
	/// <param name="y">As <see cref="Y"/>.</param>
	/// <param name="isStepped">With Shift.</param>
	public ZoneTilt? TurnedTo(double x, double y, bool isStepped)
	{
		var tilt = Tilt ?? new();
		var (onX, onY) = ZoneSurface.Of(tilt with { Turn = 0.0 }).FromPicture(x - X, y - Y);
		if (double.Hypot(onX, onY) < 1e-6)
		{
			return Tilt;
		}

		var turn = double.RadiansToDegrees(Math.Atan2(onY, onX)) + 90.0;
		return tilt with { Turn = isStepped ? Math.Round(turn / ZoneTilts.TurnStep) * ZoneTilts.TurnStep : turn };
	}
}

/// <summary>Zones that lie at an angle, so that the directions of a hat or a wheel follow the part in the photo. The ratio is the width of the picture by its height.</summary>
public static class ZoneTilts
{
	/// <summary>The step of a turn with Shift.</summary>
	public const double TurnStep = 15.0;

	/// <summary>With less than this the zone is flat: nobody could hit that otherwise.</summary>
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

	/// <summary>Where the handles are that tilt some zones as one piece.</summary>
	/// <param name="parts">All of them, or just the one.</param>
	/// <param name="zone">The one of them whose tilt counts.</param>
	public static TiltFrame FrameOf(ImmutableArray<PictureZone> parts, PictureZone zone, double ratio)
	{
		if (zone.Arc is { } arc)
		{
			return new(arc.X, arc.Y, arc.Radius, arc.Radius, zone.Tilt);
		}

		var (surface, x, y) = (ZoneSurface.Of(zone.Tilt), parts.Average(static part => MiddleOf(part).X), parts.Average(static part => MiddleOf(part).Y) / ratio);
		var (halfWidth, halfHeight) = (0.0, 0.0);
		foreach (var part in parts)
		{
			var (atX, atY) = MiddleOf(part) is var middle ? surface.FromPicture(middle.X - x, middle.Y / ratio - y) : default;
			(halfWidth, halfHeight) = (Math.Max(halfWidth, Math.Abs(atX) + part.Width / 2.0), Math.Max(halfHeight, Math.Abs(atY) + part.Height / ratio / 2.0));
		}

		return new(x, y, halfWidth, halfHeight, zone.Tilt);
	}

	/// <summary>Zones with another tilt, as one piece: they lie on one surface, and each keeps its place on that.</summary>
	/// <param name="parts">All of them, or just the one.</param>
	/// <param name="zone">The one of them whose tilt they had. Those that had another one take the new one too.</param>
	public static ImmutableArray<PictureZone> Tilted(DevicePicture picture, ImmutableArray<PictureZone> parts, PictureZone zone, ZoneTilt? tilt)
	{
		if (parts.Length == 1)
		{
			return [With(picture, zone, tilt)];
		}

		var ratio = LinkedZones.RatioOf(picture);
		var (frame, tidy) = (FrameOf(parts, zone, ratio), Tidy(tilt));
		var (before, after) = (ZoneSurface.Of(zone.Tilt), ZoneSurface.Of(tidy));
		return
		[
			..parts.Select(part =>
			{
				var middle = MiddleOf(part);
				var (onX, onY) = before.FromPicture(middle.X - frame.X, middle.Y / ratio - frame.Y);
				var (x, y) = after.ToPicture(onX, onY);
				return part with { X = frame.X + x - part.Width / 2.0, Y = (frame.Y + y) * ratio - part.Height / 2.0, Tilt = tidy };
			}),
		];
	}

	/// <summary>The tilt after the end of its pin was moved, as seen from above.</summary>
	/// <param name="x">From the foot of the pin, whose length is 1.</param>
	/// <param name="y">Down.</param>
	public static ZoneTilt Leaning(ZoneTilt? tilt, double x, double y) => (tilt ?? new()) with
	{
		Lean = Math.Min(double.RadiansToDegrees(Math.Asin(Math.Min(double.Hypot(x, y), 1.0))), ZoneTilt.MostLean), Towards = x == 0.0 && y == 0.0 ? 0.0 : double.RadiansToDegrees(Math.Atan2(y, x)),
	};

	/// <summary>Where the end of a pin with the length 1 is, from its foot.</summary>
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

	/// <summary>Whether a turn of a zone can be seen. It can't of a circle without anything in it.</summary>
	public static bool CanTurn(PictureZone zone, double ratio, bool hasSigns) => zone.Arc is null && (hasSigns || zone.Shape != PictureZoneShape.Ellipse || Math.Abs(zone.Width - zone.Height / ratio) > 0.03 * zone.Width);
}
