using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Whether zones of a picture lie on each other, in the shapes that they are drawn in.</summary>
public static class ZoneCover
{
	/// <summary>Zones that only touch don't. Of an arrow it is the whole rectangle around it.</summary>
	/// <param name="ratio">The width of the picture by its height. It counts for tilted zones.</param>
	public static bool Overlap(PictureZone one, PictureZone other, double ratio = 1.0)
	{
		if (ZoneTilts.IsTilted(one) || ZoneTilts.IsTilted(other))
		{
			return ZoneTilts.Overlap(Plain(one), Plain(other), ratio);
		}

		if (one.X >= other.X + other.Width || other.X >= one.X + one.Width || one.Y >= other.Y + other.Height || other.Y >= one.Y + one.Height)
		{
			return false;
		}

		return (one.Shape, other.Shape) switch
		{
			(PictureZoneShape.Ellipse, PictureZoneShape.Ellipse) => RoundOnRound(one, other),
			(PictureZoneShape.Ellipse, _) => RoundOnSquare(one, other),
			(_, PictureZoneShape.Ellipse) => RoundOnSquare(other, one),
			_ => true,
		};
	}

	private static PictureZone Plain(PictureZone zone) => zone.Arc is null ? zone : zone with { Arc = null, Tilt = null, Shape = PictureZoneShape.Rectangle };

	/// <summary>The first of some places that no zone covers.</summary>
	/// <param name="places">The best one first.</param>
	/// <param name="at">What stands at a place.</param>
	/// <returns>Null if all of them are covered.</returns>
	public static (double X, double Y)? FirstFree(ImmutableArray<(double X, double Y)> places, Func<(double X, double Y), PictureZone> at, IReadOnlyCollection<PictureZone> zones, double ratio = 1.0)
	{
		foreach (var place in places)
		{
			var standing = at(place);
			if (!zones.Any(zone => zone.Arc is null && Overlap(zone, standing, ratio)))
			{
				return place;
			}
		}

		return null;
	}

	/// <summary>The other zone, seen from the middle of a round one whose radius is 1 in both directions.</summary>
	private static (double X, double Y, double HalfWidth, double HalfHeight) From(PictureZone round, PictureZone other)
	{
		var (radiusX, radiusY) = (round.Width / 2.0, round.Height / 2.0);
		return ((other.X + other.Width / 2.0 - round.X - radiusX) / radiusX, (other.Y + other.Height / 2.0 - round.Y - radiusY) / radiusY,
			other.Width / 2.0 / radiusX, other.Height / 2.0 / radiusY);
	}

	private static bool RoundOnSquare(PictureZone round, PictureZone square)
	{
		var (x, y, halfWidth, halfHeight) = From(round, square);
		var (nearX, nearY) = (Math.Max(Math.Abs(x) - halfWidth, 0.0), Math.Max(Math.Abs(y) - halfHeight, 0.0));
		return nearX * nearX + nearY * nearY < 1.0;
	}

	private static bool RoundOnRound(PictureZone one, PictureZone other)
	{
		var (x, y, a, b) = From(one, other);
		if (Reach(0.0) <= 1.0)
		{
			// The middle of the first one is in the other.
			return true;
		}

		// The point of the other one that is nearest to the middle, by its Lagrange multiplier: the reach only falls.
		var (low, high) = (0.0, Math.Sqrt(x * x + y * y) * Math.Max(a, b));
		for (var step = 0; step < 50; step++)
		{
			var middle = (low + high) / 2.0;
			(low, high) = Reach(middle) > 1.0 ? (middle, high) : (low, middle);
		}

		var (nearX, nearY) = (high * x / (a * a + high), high * y / (b * b + high));
		return nearX * nearX + nearY * nearY < 1.0;

		double Reach(double multiplier)
		{
			var (alongX, alongY) = (x * a / (a * a + multiplier), y * b / (b * b + multiplier));
			return alongX * alongX + alongY * alongY;
		}
	}
}
