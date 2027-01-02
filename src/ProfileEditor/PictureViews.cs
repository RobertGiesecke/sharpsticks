using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What a handle of the ring changes.</summary>
public enum ViewPart
{
	Place,
	Size,

	/// <summary>How far open the ring is.</summary>
	Open,

	/// <summary>Which way is up.</summary>
	Upright,

	/// <summary>Which way is away from the player.</summary>
	Away,
}

/// <summary>The lowest part of the device in a picture: its middle, how far down it goes, and half its width. In shares of the picture's width.</summary>
public readonly record struct DeviceBase(double X, double Y, double Radius);

/// <summary>
/// How the device stands in a picture (<see cref="PictureView"/>), and the arrows that lie by it. All of them follow when it changes, so nobody has to tilt each one.
/// </summary>
public static class PictureViews
{
	/// <summary>A tilt that is no farther from that of the view is meant to be the same.</summary>
	private const double SameWithin = 5.0;

	/// <summary>The arrow around a stick is that much wider than the ring on its base, so that its ends are seen beside it.</summary>
	private const double TwistReach = 1.35;

	/// <summary>A direction in space: to the right, down, and to the viewer.</summary>
	private readonly record struct Way(double X, double Y, double Z)
	{
		public static Way operator -(Way way) => new(-way.X, -way.Y, -way.Z);
		public double Dot(Way other) => X * other.X + Y * other.Y + Z * other.Z;
		public Way Cross(Way other) => new(Y * other.Z - Z * other.Y, Z * other.X - X * other.Z, X * other.Y - Y * other.X);
	}

	/// <summary>A tilt as three directions: to the right and down on the surface, and its pin.</summary>
	private static (Way Right, Way Down, Way Pin) Frame(double lean, double towards, double turn = 0.0)
	{
		var ((sinLean, cosLean), (sinTowards, cosTowards)) = (Math.SinCos(double.DegreesToRadians(lean)), Math.SinCos(double.DegreesToRadians(towards)));
		return (On(turn), On(turn + 90.0), new(sinLean * cosTowards, sinLean * sinTowards, cosLean));

		Way On(double angle)
		{
			var (across, along) = Math.SinCos(double.DegreesToRadians(angle - towards));
			return new(along * cosLean * cosTowards - across * sinTowards, along * cosLean * sinTowards + across * cosTowards, -along * sinLean);
		}
	}

	/// <summary>How an arrow lies in a view.</summary>
	/// <param name="Start">The angle of the arrow where its axis is in the middle.</param>
	/// <param name="Sign">1 if the angles grow towards the high end, otherwise -1.</param>
	private readonly record struct Lying(double Lean, double Towards, double Start, double Sign)
	{
		public double AngleOf(double offset) => Start + offset * Sign;
	}

	private static Lying Lies(PictureView view, AxisWay way)
	{
		var (away, _, up) = Frame(view.Lean, view.Towards, view.Turn);
		var right = Frame(view.Lean, view.Towards, view.Turn + 90.0).Right;
		var (middle, high) = way switch { AxisWay.Twist => (-away, right), AxisWay.Sides => (up, right), _ => (up, away) };
		var normal = middle.Cross(high);
		if (normal.Z < 0.0)
		{
			normal = -normal;
		}

		var (lean, towards) = (double.RadiansToDegrees(Math.Acos(Math.Min(normal.Z, 1.0))), double.RadiansToDegrees(Math.Atan2(normal.Y, normal.X)));
		var own = Frame(lean, towards);
		var (start, end) = (AngleOf(middle), AngleOf(high));
		return new(lean, towards, start, Around(end - start) > 0.0 ? 1.0 : -1.0);

		double AngleOf(Way direction) => double.RadiansToDegrees(Math.Atan2(direction.Dot(own.Down), direction.Dot(own.Right)));
	}

	private static double Around(double angle) => angle - 360.0 * Math.Round(angle / 360.0);

	/// <summary>The ends of an arrow and of its gap, in degrees from where the axis is in the middle, towards its high end.</summary>
	private readonly record struct Reach(double From, double To, (double From, double To)? Gap)
	{
		public static Reach Of(AxisArc arc, double start, double sign)
		{
			var middle = AxisArcs.Middle(arc);
			var over = Around((middle - start) * sign);
			return new(Offset(arc.From), Offset(arc.To), arc.Gap is { } gap ? (Offset(gap.From), Offset(gap.To)) : null);

			double Offset(double angle) => over + (angle - middle) * sign;
		}

		public static Reach Default(AxisWay way) => way switch { AxisWay.Twist => new(-125.0, 125.0, null), AxisWay.Sides => new(-16.0, 16.0, null), _ => new(-24.0, 30.0, null) };
	}

	private static PictureZone Laid(DevicePicture picture, PictureZone zone, PictureView view, AxisWay way, (double X, double Y, double Radius) circle, Reach reach, bool isBehind)
	{
		var lying = Lies(view, way);

		// None of the angles far from 0.
		var over = -360.0 * Math.Round(lying.AngleOf((reach.From + reach.To) / 2.0) / 360.0);
		return AxisArcs.Boxed(picture, zone with
		{
			Tilt = ZoneTilts.Tidy(new() { Lean = lying.Lean, Towards = lying.Towards }),
			Arc = new()
			{
				X = circle.X, Y = circle.Y, Radius = circle.Radius, From = lying.AngleOf(reach.From) + over, To = lying.AngleOf(reach.To) + over, Behind = isBehind, By = way, Scale = zone.Arc?.Scale ?? 1.0, OneHead = zone.Arc?.OneHead == true,
				Gap = reach.Gap is var (low, high) ? new() { From = lying.AngleOf(low) + over, To = lying.AngleOf(high) + over } : null,
			},
		});
	}

	public static AxisZoneShape ShapeOf(AxisWay way) => way switch { AxisWay.Twist => AxisZoneShape.Twist, AxisWay.Sides => AxisZoneShape.Sides, _ => AxisZoneShape.Forward };

	private static AxisWay WayOf(AxisZoneShape shape) => shape switch { AxisZoneShape.Twist => AxisWay.Twist, AxisZoneShape.Sides => AxisWay.Sides, _ => AxisWay.Forward };

	/// <summary>The shape of a zone. That of an arrow with its own tilt is known if it lies as one by the view would, and otherwise it is what it looks like.</summary>
	public static AxisZoneShape ShapeIn(DevicePicture picture, PictureZone zone) => MatchIn(picture.View, zone) is { } way ? ShapeOf(way) : AxisArcs.ShapeOf(zone);

	private static AxisWay? MatchIn(PictureView? view, PictureZone zone)
	{
		if (view is null || zone.Arc is not { } arc || arc.By is not null)
		{
			return zone.Arc?.By;
		}

		var pin = Frame(zone.Tilt?.Lean ?? 0.0, zone.Tilt?.Towards ?? 0.0).Pin;
		var (best, nearest) = Enum.GetValues<AxisWay>().Select(way => (Way: way, Near: Lies(view, way) is var lying ? Frame(lying.Lean, lying.Towards).Pin.Dot(pin) : 0.0)).MaxBy(static tried => tried.Near);
		return nearest > Math.Cos(double.DegreesToRadians(SameWithin)) ? best : null;
	}

	// ---- The arrows ----------------------------------------------------------------------------

	/// <summary>How much of a length along the upright is seen, and where that leads.</summary>
	private static (double X, double Y, double Length) Up(PictureView view)
	{
		var pin = Frame(view.Lean, view.Towards).Pin;
		return (pin.X, pin.Y, double.Hypot(pin.X, pin.Y));
	}

	/// <summary>The radius of an arrow above the ring that is as high as a place of the picture. Null if that is below it, or if the device is seen from above or below.</summary>
	private static double? RadiusTo(PictureView view, double x, double y)
	{
		var up = Up(view);
		return up.Length > 0.3 && ((x - view.X) * up.X + (y - view.Y) * up.Y) / (up.Length * up.Length) is >= 0.08 and var radius ? Math.Min(radius, AxisArcs.MostRadius) : null;
	}

	/// <summary>The zone as a new arrow by the view.</summary>
	/// <param name="shape">One of the three arrows.</param>
	/// <param name="top">See <see cref="TopOf"/>.</param>
	/// <param name="isPlaced">The user didn't choose the place of the zone, so it says nothing about how high the arrow should be.</param>
	internal static PictureZone Shaped(DevicePicture picture, PictureZone zone, AxisZoneShape shape, double? top = null, bool isPlaced = false)
	{
		var (view, way, ratio) = (picture.View!, WayOf(shape), LinkedZones.RatioOf(picture));
		var (x, y) = (zone.X + zone.Width / 2.0, (zone.Y + zone.Height / 2.0) / ratio);
		var isTwist = ShapeIn(picture, zone) == AxisZoneShape.Twist;
		var circle = way == AxisWay.Twist

			// What was drawn around the grip is as wide as the arrow should be, and where it should be.
			? zone is { Arc: null, Tilt: null, Width: >= 0.08 and <= 0.5 } ? (x, y, zone.Width / 2.0) : (view.X, view.Y, Math.Clamp(view.Radius * TwistReach, AxisArcs.LeastRadius, 0.5))
			: zone.Arc is { } before && !isTwist ? (before.X, before.Y, before.Radius)
			: (view.X, view.Y, (zone.Arc is null && !isPlaced ? RadiusTo(view, x, y) : null)
				?? (top is { } highest ? RadiusTo(view, view.X, highest) : null) ?? RadiusTo(view, view.X, view.Y * 0.15) ?? Math.Clamp(view.Y * 0.85, 0.15, 0.6));
		return Laid(picture, zone, view, way, circle, Reach.Default(way), way != AxisWay.Sides);
	}

	/// <summary>The topmost point of the device above the ring, from the top of the picture and as a share of its width. Null if nobody can tell.</summary>
	/// <param name="tops">The topmost point of the device in columns of the same width, from left to right. Below 0 for one without any.</param>
	public static double? TopOf(PictureView view, IReadOnlyList<double> tops)
	{
		// The device can be in the picture twice.
		var reach = Math.Max(view.Radius, 0.05);
		double? highest = null;
		for (var column = 0; column < tops.Count; column++)
		{
			if (Math.Abs((column + 0.5) / tops.Count - view.X) <= reach && tops[column] >= 0.0 && tops[column] < Math.Min(view.Y, highest ?? view.Y))
			{
				highest = tops[column];
			}
		}

		return highest;
	}

	/// <summary>One of the arrows of a stick for which there was a zone as a whole.</summary>
	/// <param name="foot">The middle of its lower side.</param>
	/// <param name="width">Of the arrow around it.</param>
	/// <param name="height">How far above the foot the others are.</param>
	internal static PictureZone OfStick(DevicePicture picture, PictureZone zone, AxisZoneShape shape, (double X, double Y) foot, double width, double height)
	{
		var (view, way) = (picture.View!, WayOf(shape));

		var (x, y) = FootBy(view, foot, zone.Arc?.Scale ?? 1.0);
		return Laid(picture, zone, view, way, (x, y, way == AxisWay.Twist ? width : RadiusTo(view, x, y - height) ?? height), Reach.Default(way), way != AxisWay.Sides);
	}

	/// <summary>The picture can show the device twice, and the ring is only at one of them. An arrow of the other one keeps its foot.</summary>
	/// <param name="scale">See <see cref="AxisArc.Scale"/>: on the half of a picture that was cut, the same way is a larger share of the width.</param>
	private static (double X, double Y) FootBy(PictureView view, (double X, double Y) foot, double scale) => double.Hypot(foot.X - view.X, foot.Y - view.Y) <= 0.25 * Math.Max(scale, 1.0) ? (view.X, view.Y) : foot;

	/// <summary>How an axis of the stick itself is moved, whatever its arrow looks like. Null for all others, as they have nothing to do with the base: a lever, or a small stick on the grip.</summary>
	public static AxisWay? WayOfAxis(DeviceDto? device, PictureZone zone)
	{
		if (zone.Axis is not { } axis)
		{
			return null;
		}

		foreach (var group in device?.Groups?.Values ?? [])
		{
			if (group is { Kind: DeviceGroupKind.Thumbstick, Parts: { } parts } && parts.FirstOrDefault(part => part.Value.Axis == axis) is { Key: { } key })
			{
				return !parts.Values.Any(static part => part.Axis is Axis.X or Axis.Y) ? null : key switch { "x" => AxisWay.Sides, "y" => AxisWay.Forward, "twist" => AxisWay.Twist, _ => null };
			}
		}

		// On some devices these two are a lever.
		return axis switch { Axis.X => AxisWay.Sides, Axis.Y => AxisWay.Forward, Axis.Z or Axis.Rz when AxisArcs.ShapeOf(zone) == AxisZoneShape.Twist => AxisWay.Twist, _ => null };
	}

	/// <summary>How much of the height of an arrow above the foot is seen.</summary>
	internal static double HeightOf(DevicePicture picture, AxisArc arc) => arc.By is not null && picture.View is { } view ? arc.Radius * Up(view).Length : arc.Radius;

	/// <summary>Lets the arrow that the user has chosen lie by the view, whatever it is for.</summary>
	public static PictureZone LaidBy(DeviceDto? device, DevicePicture picture, PictureZone zone) =>
		LaidBy(picture, zone, MatchIn(picture.View, zone) ?? WayOfAxis(device, zone) ?? WayOf(AxisArcs.ShapeOf(zone)));

	private static PictureZone LaidBy(DevicePicture picture, PictureZone zone, AxisWay way)
	{
		if (picture.View is not { } view || zone.Arc is not { By: null } arc)
		{
			return zone;
		}

		if (MatchIn(view, zone) == way)
		{
			var lying = Lies(view, way);
			return Laid(picture, zone, view, way, (arc.X, arc.Y, arc.Radius), Reach.Of(arc, lying.Start, lying.Sign), arc.Behind);
		}

		// The angles and the foot of an arrow that was tilted by hand say little. What is kept is what one sees: how high its middle is, how long it is, and on which side it has its plus.
		var isTwist = way == AxisWay.Twist;
		var (x, y) = isTwist ? (arc.X, arc.Y) : FootBy(view, (arc.X, arc.Y), arc.Scale);
		var (up, middle, plus) = (Up(view), AxisArcs.At(zone, AxisArcs.Middle(arc)), ToPlus(zone));
		var radius = isTwist || up.Length <= 0.3 ? arc.Radius
			: Math.Clamp(((middle.X - x) * up.X + (middle.Y - y) * up.Y) / (up.Length * up.Length), 0.08, AxisArcs.MostRadius);
		var before = Math.Abs(arc.To - arc.From);
		var half = Math.Min(isTwist ? 330.0 : 150.0, before * Math.Min(1.6, arc.Radius / radius)) / 2.0;
		var gap = arc.Gap is { } between ? Math.Abs(between.To - between.From) / before * half : 0.0;
		var laid = With(1.0);
		return ToPlus(laid) is var now && now.X * plus.X + now.Y * plus.Y >= 0.0 ? AxisArcs.Shortened(picture, laid) : AxisArcs.Shortened(picture, With(-1.0));

		PictureZone With(double sign) => Laid(picture, zone, view, way, (x, y, radius), new(-sign * half, sign * half, arc.Gap is null ? null : (-sign * gap, sign * gap)), arc.Behind);

		static (double X, double Y) ToPlus(PictureZone zone)
		{
			var (from, to) = (AxisArcs.At(zone, zone.Arc!.From), AxisArcs.At(zone, zone.Arc.To));
			return (to.X - from.X, to.Y - from.Y);
		}
	}

	/// <summary>The zone after the view of its picture has changed. Only an arrow that lies by it is another one then.</summary>
	/// <param name="before">The view that it lies by now.</param>
	public static PictureZone Relaid(DevicePicture picture, PictureZone zone, PictureView before, PictureView view)
	{
		if (zone.Arc is not { By: { } way } arc)
		{
			return zone;
		}

		var lying = Lies(before, way);
		return Laid(picture, zone, view, way, (arc.X + view.X - before.X, arc.Y + view.Y - before.Y, arc.Radius), Reach.Of(arc, lying.Start, lying.Sign), arc.Behind);
	}

	/// <summary>How many arrows of the stick itself don't lie by the view of a picture.</summary>
	public static int Others(DeviceDto? device, DevicePicture picture) => picture.Zones.Count(zone => zone.Arc is { By: null } && WayOfAxis(device, zone) is not null);

	// ---- Changes -------------------------------------------------------------------------------

	public static ProfileDocument Set(ProfileDocument document, string alias, string pictureId, PictureView view) => PictureEdits.ChangePicture(document, alias, pictureId, picture =>
		Tidy(view) is var tidy && tidy == picture.View ? picture : picture with
		{
			View = tidy, Zones = picture.View is { } before ? [..picture.Zones.Select(zone => Relaid(picture, zone, before, tidy))] : picture.Zones,
		});

	/// <summary>Lets all arrows of the stick itself lie by the view of a picture.</summary>
	/// <param name="view">As the ring shows it. It may be only a proposal so far.</param>
	public static ProfileDocument LayAll(ProfileDocument document, string alias, string pictureId, PictureView view)
	{
		var device = document.Devices?.GetValueOrDefault(alias);
		return PictureEdits.ChangePicture(Set(document, alias, pictureId, view), alias, pictureId, picture => Others(device, picture) == 0 ? picture
			: picture with { Zones = [..picture.Zones.Select(zone => WayOfAxis(device, zone) is { } way ? LaidBy(picture, zone, way) : zone)] });
	}

	/// <summary>Takes the view away. The arrows stay as they are, each with its own tilt.</summary>
	public static ProfileDocument Remove(ProfileDocument document, string alias, string pictureId) => PictureEdits.ChangePicture(document, alias, pictureId, picture =>
		picture.View is null ? picture : picture with { View = null, Zones = [..picture.Zones.Select(static zone => zone.Arc is { By: not null } arc ? zone with { Arc = arc with { By = null } } : zone)] });

	private static PictureView Tidy(PictureView view) => view with
	{
		Radius = Math.Clamp(view.Radius, 0.01, 2.0), Lean = Math.Round(Math.Clamp(view.Lean, 0.0, 180.0), 1), Towards = Math.Round(Around(view.Towards), 1), Turn = Math.Round(Around(view.Turn), 1),
	};

	// ---- The ring ------------------------------------------------------------------------------

	/// <summary>
	/// Where the ring is before anybody has moved it, seen from slightly above: around the foot that the stick is twisted around, or on the base of the device.
	/// The feet of the other arrows say nothing about that.
	/// </summary>
	/// <param name="foot">Null if nobody can tell where it is.</param>
	public static PictureView Start(DeviceDto? device, DevicePicture picture, DeviceBase? foot = null)
	{
		var height = 1.0 / LinkedZones.RatioOf(picture);
		if (picture.Zones.FirstOrDefault(zone => zone is { Arc: { X: >= 0.0 and <= 1.0, Y: >= 0.0 } arc, Tilt: not null } && arc.Y <= height && WayOfAxis(device, zone) == AxisWay.Twist) is { Arc: { } twist, Tilt: { } tilt })
		{
			// Seen from below, the pin of the arrow points to the ground.
			var isBelow = Math.Sin(double.DegreesToRadians(tilt.Towards)) > 0.0;
			var (lean, towards) = isBelow ? (180.0 - tilt.Lean, tilt.Towards + 180.0) : (tilt.Lean, tilt.Towards);
			return Tidy(new() { X = twist.X, Y = twist.Y, Radius = twist.Radius / TwistReach, Lean = lean, Towards = towards, Turn = towards });
		}

		const double open = 70.0;
		var radius = foot is { } found ? Math.Clamp(found.Radius, 0.03, 0.4) : 0.1;

		// The near edge of the ring is what is seen of the base at the bottom.
		var (x, y) = foot is { } at ? (at.X, at.Y - radius * Math.Cos(double.DegreesToRadians(open))) : (0.5, height * 0.88);
		return new() { X = x, Y = y, Radius = radius, Lean = open, Towards = -90.0, Turn = -90.0 };
	}

	/// <summary>A point of the ring, in shares of the picture's width.</summary>
	public static (double X, double Y) At(PictureView view, double angle)
	{
		var (sin, cos) = Math.SinCos(double.DegreesToRadians(angle));
		var (x, y) = SurfaceOf(view).ToPicture(cos, sin);
		return (view.X + x * view.Radius, view.Y + y * view.Radius);
	}

	private static ZoneSurface SurfaceOf(PictureView view) => ZoneSurface.Of(new() { Lean = view.Lean, Towards = view.Towards });

	/// <summary>Where a handle is, in shares of the picture's width.</summary>
	/// <param name="apart">How far the one at the near edge is outside, so that it covers neither the red mark nor, with the ring seen from its edge, the cross.</param>
	public static (double X, double Y) HandleOf(PictureView view, ViewPart part, double apart)
	{
		var (sin, cos) = Math.SinCos(double.DegreesToRadians(view.Towards));
		switch (part)
		{
			case ViewPart.Size:
				return At(view, view.Towards + SideOf(view));
			case ViewPart.Open:
				var along = view.Radius * Math.Cos(double.DegreesToRadians(view.Lean)) + apart;
				return (view.X - cos * along, view.Y - sin * along);
			case ViewPart.Upright:
				// It can still be taken where the upright points at the viewer.
				var length = view.Radius * Math.Max(2.4 * Math.Sin(double.DegreesToRadians(view.Lean)), 0.9);
				return (view.X + cos * length, view.Y + sin * length);
			case ViewPart.Away:
				return At(view, view.Turn);
			default:
				return (view.X, view.Y);
		}
	}

	// The side that the red mark isn't on.
	private static double SideOf(PictureView view) => Math.Sin(double.DegreesToRadians(view.Turn - view.Towards)) > 0.0 ? -90.0 : 90.0;

	/// <summary>The view after a handle was dragged. Each does one thing, so everything else stays.</summary>
	/// <param name="x">How far to the right, in shares of the picture's width.</param>
	/// <param name="y">The same down.</param>
	public static PictureView Dragged(PictureView start, ViewPart part, double x, double y, DevicePicture picture)
	{
		var (sin, cos) = Math.SinCos(double.DegreesToRadians(start.Towards));
		var from = HandleOf(start, part, 0.0);
		var (atX, atY) = (from.X + x - start.X, from.Y + y - start.Y);
		switch (part)
		{
			case ViewPart.Place:
				return start with { X = Math.Clamp(start.X + x, 0.0, 1.0), Y = Math.Clamp(start.Y + y, 0.0, 1.0 / LinkedZones.RatioOf(picture)) };
			case ViewPart.Size:
				// Across the upright the ring isn't seen shorter.
				return start with { Radius = Math.Max(Math.Abs(atX * -sin + atY * cos), 0.02) };
			case ViewPart.Open:
				return start with { Lean = double.RadiansToDegrees(Math.Acos(Math.Clamp(-(atX * cos + atY * sin) / start.Radius, -1.0, 1.0))) };
			case ViewPart.Upright:
				return double.Hypot(atX, atY) < 0.01 ? start : start with { Towards = double.RadiansToDegrees(Math.Atan2(atY, atX)) };
			default:
				if (Math.Abs(Math.Cos(double.DegreesToRadians(start.Lean))) < 0.05)
				{
					// Seen from its edge the ring is a line. The mark stays on the half that it is on.
					var across = Math.Clamp((atX * -sin + atY * cos) / start.Radius, -1.0, 1.0);
					var along = Math.Sqrt(1.0 - across * across) * (Math.Cos(double.DegreesToRadians(start.Turn - start.Towards)) < 0.0 ? -1.0 : 1.0);
					return start with { Turn = start.Towards + double.RadiansToDegrees(Math.Atan2(across, along)) };
				}

				var (onX, onY) = SurfaceOf(start).FromPicture(atX, atY);
				return double.Hypot(onX, onY) < 1e-6 ? start : start with { Turn = double.RadiansToDegrees(Math.Atan2(onY, onX)) };
		}
	}

	/// <summary>The view after an arrow key on a handle.</summary>
	/// <param name="x">-1 or 1 for the keys to the sides.</param>
	/// <param name="y">-1 for up, 1 for down.</param>
	/// <param name="isLarge">With Shift.</param>
	public static PictureView Nudged(PictureView view, ViewPart part, int x, int y, bool isLarge, DevicePicture picture)
	{
		var (steps, way) = (isLarge ? 5.0 : 1.0, x - y);
		return part switch
		{
			ViewPart.Place => Dragged(view, part, 0.0025 * steps * x, 0.0025 * steps * y, picture),
			ViewPart.Size => view with { Radius = Math.Max(view.Radius * (1.0 + 0.02 * steps * way), 0.02) },
			// Down, as the handle goes: further open.
			ViewPart.Open => view with { Lean = Math.Clamp(view.Lean + steps * way, 0.0, 180.0) },
			ViewPart.Upright => view with { Towards = view.Towards + steps * way },
			_ => view with { Turn = view.Turn + 2.0 * steps * way },
		};
	}
}
