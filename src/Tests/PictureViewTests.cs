using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>The view of a picture, its ring, and the arrows that lie by it.</summary>
public sealed class PictureViewTests
{
	/// <summary>From slightly above, with the player in front of the device.</summary>
	private static readonly PictureView _View = new() { X = 0.5, Y = 0.6, Radius = 0.1, Lean = 70.0, Towards = -90.0, Turn = -90.0 };

	private static readonly DevicePicture _Picture = new() { Id = "p1", File = $"{1:x64}.webp", Width = 800, Height = 600, View = _View };

	private static PictureZone Arrow(AxisZoneShape shape, DevicePicture? picture = null) =>
		AxisArcs.Shaped(picture ?? _Picture, new() { Id = $"{shape}", Axis = shape switch { AxisZoneShape.Sides => Axis.X, AxisZoneShape.Forward => Axis.Y, _ => Axis.Z }, X = 0.4, Y = 0.25, Width = 0.2, Height = 0.05 }, shape);

	private static ProfileDocument Document(DevicePicture picture) => EditorProfiles.Flight with { Devices = EditorProfiles.Flight.Devices!.SetItem("left", DevicePictures.With(EditorProfiles.Flight.Devices!["left"], [picture])) };
	private static DevicePicture PictureOf(ProfileDocument document) => DevicePictures.Of(document.Devices!["left"])[0];

	private static void AssertSame(PictureZone one, PictureZone other)
	{
		foreach (var angle in (double[])[0.0, 0.25, 0.5, 0.75, 1.0])
		{
			var (from, to) = (AxisArcs.At(one, one.Arc!.From + (one.Arc.To - one.Arc.From) * angle), AxisArcs.At(other, other.Arc!.From + (other.Arc.To - other.Arc.From) * angle));
			Assert.InRange(double.Hypot(from.X - to.X, from.Y - to.Y), 0.0, 0.002);
		}
	}

	[Fact]
	public void ATwist_LiesFlatOnTheRing_WithItsMiddleTowardsThePlayer()
	{
		var twist = Arrow(AxisZoneShape.Twist);
		Assert.Equal((AxisWay.Twist, true), (twist.Arc!.By, twist.Arc.Behind));
		Assert.Equal((70.0, -90.0), (twist.Tilt!.Lean, twist.Tilt.Towards), static (one, other) => Math.Abs(one.Item1 - other.Item1) < 0.2 && Math.Abs(one.Item2 - other.Item2) < 0.2);
		Assert.True(AxisArcs.At(twist, AxisArcs.Middle(twist.Arc)).Y > twist.Arc.Y);
		Assert.True(AxisArcs.At(twist, twist.Arc.To).X > AxisArcs.At(twist, twist.Arc.From).X);

		// Seen from the other side of the desk the same end is at the left.
		var facing = PictureViews.Relaid(_Picture, twist, _View, _View with { Turn = 90.0 });
		Assert.True(AxisArcs.At(facing, facing.Arc!.To).X < AxisArcs.At(facing, facing.Arc.From).X);
	}

	[Fact]
	public void TheOtherTwo_StandUpright_AroundTheMiddleOfTheRing()
	{
		var (sides, forward) = (Arrow(AxisZoneShape.Sides), Arrow(AxisZoneShape.Forward));
		foreach (var zone in new[] { sides, forward })
		{
			Assert.Equal((0.5, 0.6), (zone.Arc!.X, zone.Arc.Y));
			Assert.True(AxisArcs.At(zone, AxisArcs.Middle(zone.Arc)).Y < 0.45);
		}

		Assert.True(AxisArcs.At(sides, sides.Arc!.To).X > AxisArcs.At(sides, sides.Arc.From).X + 0.05);

		// From above, what goes away from the player goes up in the picture and is hardly seen to the side: an arrow is never seen quite from its edge.
		var (near, far) = (AxisArcs.At(forward, forward.Arc!.From), AxisArcs.At(forward, forward.Arc.To));
		Assert.InRange(near.X - far.X, -0.05, 0.05);
	}

	[Fact]
	public void TheArrows_FollowTheRing_AndOneWithItsOwnTiltDoesNot()
	{
		var own = Arrow(AxisZoneShape.Twist) with { Id = "own" };
		own = own with { Arc = own.Arc! with { By = null } };
		var picture = _Picture with { Zones = [Arrow(AxisZoneShape.Twist), Arrow(AxisZoneShape.Sides), own] };
		var changed = PictureOf(PictureViews.Set(Document(picture), "left", "p1", _View with { X = 0.55, Lean = 50.0 }));
		Assert.Equal((0.55, 50.0), (changed.View!.X, changed.View.Lean));
		Assert.Equal((0.55, 50.0), (changed.Zones[0].Arc!.X, Math.Round(changed.Zones[0].Tilt!.Lean)));
		Assert.Equal(0.55, changed.Zones[1].Arc!.X);
		AssertSame(own, changed.Zones[2]);

		// All of them by the view, and without one again: nothing jumps.
		var laid = PictureOf(PictureViews.LayAll(Document(picture), "left", "p1", _View));
		Assert.Equal(0, PictureViews.Others(null, laid));
		AssertSame(own, laid.Zones[2]);
		var without = PictureOf(PictureViews.Remove(Document(laid), "left", "p1"));
		Assert.Equal((null, 3), (without.View, PictureViews.Others(null, without)));
		Assert.All(without.Zones.Zip(laid.Zones), static pair => AssertSame(pair.First, pair.Second));
	}

	[Fact]
	public void TheTopOfTheDevice_IsTheHighestPointAboveTheRing()
	{
		// Another device beside it is higher.
		double[] tops = [..Enumerable.Range(0, 100).Select(static column => column switch { < 20 => 0.05, >= 45 and < 50 => 0.2, >= 50 and < 55 => 0.12, _ => -1.0 })];
		Assert.Equal(0.12, PictureViews.TopOf(_View, tops));
		Assert.Null(PictureViews.TopOf(_View with { X = 0.8 }, tops));
		Assert.Null(PictureViews.TopOf(_View, []));

		// Nothing of what is below the ring counts.
		Assert.Null(PictureViews.TopOf(_View with { Y = 0.1 }, tops));
	}

	[Theory]
	[InlineData(false, 0.12, 0.275)]
	[InlineData(true, 0.12, 0.12)]
	[InlineData(true, null, 0.09)]
	public void ANewArrow_IsAsHighAsItsZoneWasDrawn_OrAtTheTopOfTheDevice(bool isPlaced, double? top, double height)
	{
		var picture = _Picture with { Width = 1000, Height = 1000, View = _View };
		var zone = AxisArcs.Shaped(picture, new() { Id = "z", Axis = Axis.X, X = 0.4, Y = 0.25, Width = 0.2, Height = 0.05 }, AxisZoneShape.Sides, top, isPlaced);
		Assert.Equal(height, AxisArcs.At(zone, AxisArcs.Middle(zone.Arc!)).Y, 0.01);
	}

	[Fact]
	public void AnArrowOnASecondViewOfTheDevice_StaysThere()
	{
		var plain = _Picture with { View = null };
		var arrow = Arrow(AxisZoneShape.Sides, plain);
		arrow = arrow with { Tilt = null, Arc = arrow.Arc! with { X = 0.9, Y = 0.6, Radius = 0.35 } };
		var laid = PictureOf(PictureViews.LayAll(Document(plain with { Zones = [arrow, arrow with { Id = "near", Arc = arrow.Arc with { X = 0.55 } }] }), "left", "p1", _View));
		Assert.Equal([(0.9, AxisWay.Sides), (0.5, AxisWay.Sides)], laid.Zones.Select(static zone => (zone.Arc!.X, zone.Arc.By!.Value)));

		// As high as it was.
		Assert.All(laid.Zones, static zone => Assert.InRange(AxisArcs.At(zone, AxisArcs.Middle(zone.Arc!)).Y, 0.23, 0.27));
	}

	/// <summary>Tilted by hand until it looked right: the foot is beside the base, and the tilt looks like that of another axis.</summary>
	private static PictureZone ByHand(Axis axis, double from, double to) => new()
	{
		Id = $"{axis}", Axis = axis, X = 0.1, Y = 0.1, Width = 0.2, Height = 0.2, Tilt = new() { Lean = 68.0, Towards = 162.0 },
		Arc = new() { X = 0.4, Y = 0.7, Radius = 0.4, From = from, To = to, Behind = true, Gap = new() { From = from + (to - from) * 0.25, To = to - (to - from) * 0.25 } },
	};

	[Theory]
	[InlineData(Axis.X, AxisWay.Sides, false)]
	[InlineData(Axis.X, AxisWay.Sides, true)]
	[InlineData(Axis.Y, AxisWay.Forward, false)]
	[InlineData(Axis.Y, AxisWay.Forward, true)]
	public void AnArrowTiltedByHand_IsLaidAsItsAxisMoves_AndKeepsWhatOneSees(Axis axis, AxisWay way, bool isTurned)
	{
		var hand = isTurned ? ByHand(axis, -40.0, -100.0) : ByHand(axis, -100.0, -40.0);
		var laid = PictureOf(PictureViews.LayAll(Document(_Picture with { Zones = [hand] }), "left", "p1", _View)).Zones[0];
		Assert.Equal((way, _View.X, _View.Y), (laid.Arc!.By!.Value, laid.Arc.X, laid.Arc.Y));

		// Its middle is straight above the ring, as high as before.
		var (before, middle) = (AxisArcs.At(hand, AxisArcs.Middle(hand.Arc!)), AxisArcs.At(laid, AxisArcs.Middle(laid.Arc)));
		Assert.Equal(_View.X, middle.X, 0.01);
		Assert.Equal(before.Y, middle.Y, 0.005);

		// As long, with half of it open, and the plus on the side where it was.
		Assert.Equal(60.0 * Math.Min(1.6, 0.4 / laid.Arc.Radius), Math.Abs(laid.Arc.To - laid.Arc.From), 0.1);
		Assert.Equal(0.5, (laid.Arc.Gap!.To - laid.Arc.Gap.From) / (laid.Arc.To - laid.Arc.From), 0.001);
		var (was, now) = (ToPlus(hand), ToPlus(laid));
		Assert.True(was.X * now.X + was.Y * now.Y > 0.0);

		static (double X, double Y) ToPlus(PictureZone zone) => (AxisArcs.At(zone, zone.Arc!.From), AxisArcs.At(zone, zone.Arc.To)) is var (from, to) ? (to.X - from.X, to.Y - from.Y) : default;
	}

	[Theory]
	[InlineData(true, 0.2)]
	[InlineData(false, 0.2)]
	// Here the gap reaches beyond the edge already.
	[InlineData(true, 0.14)]
	public void AnEndThatWouldBeOutsideOfThePicture_IsShortened_AndTheMiddleStays(bool hasGap, double x0)
	{
		var view = _View with { X = x0 };
		var hand = ByHand(Axis.X, -130.0, -50.0);
		hand = hand with { Arc = hand.Arc! with { X = x0, Gap = hasGap ? new() { From = -100.0, To = -80.0 } : null } };
		var laid = PictureOf(PictureViews.LayAll(Document(_Picture with { Zones = [hand] }), "left", "p1", view)).Zones[0];
		foreach (var isHigh in new[] { false, true })
		{
			var (x, y) = AxisArcs.Sign(laid, isHigh);
			Assert.InRange(x, 0.0, 1.0);
			Assert.InRange(y, 0.0, 0.75);
			Assert.InRange(AxisArcs.Tip(laid, isHigh).X, 0.0, 1.0);
		}

		// The arrow as it is without an edge: only the end at the edge is shorter, or both alike where nothing but the middle says where the axis rests.
		var (low, high) = laid.Arc!.Gap is { } gap ? (gap.From - laid.Arc.From, laid.Arc.To - gap.To) : (AxisArcs.Middle(laid.Arc) - laid.Arc.From, laid.Arc.To - AxisArcs.Middle(laid.Arc));
		Assert.Equal(hasGap, Math.Abs(Math.Abs(low) - Math.Abs(high)) > 1.0);
		if (x0 == 0.2)
		{
			Assert.Equal(0.2, AxisArcs.At(laid, laid.Arc.Gap is { } open ? (open.From + open.To) / 2.0 : AxisArcs.Middle(laid.Arc)).X, 0.01);
		}
	}

	[Theory]
	[InlineData(1.0, 0.2)]
	[InlineData(2.0, 0.5)]
	public void OnTheHalfOfAPictureThatWasCut_TheSameWay_IsNotThatToASecondStick(double scale, double foot)
	{
		var hand = ByHand(Axis.X, -100.0, -70.0);
		hand = hand with { Arc = hand.Arc! with { X = 0.2, Y = 0.6, Radius = 0.3, Scale = scale } };
		Assert.Equal(foot, PictureOf(PictureViews.LayAll(Document(_Picture with { Zones = [hand] }), "left", "p1", _View)).Zones[0].Arc!.X);
	}

	[Fact]
	public void OnlyTheAxesOfTheStickItself_AreLaid_AndTheUserCanDoItWithAnyOther()
	{
		static DeviceGroupDto Stick(params (string Key, Axis Axis)[] parts) => new() { Kind = DeviceGroupKind.Thumbstick, Parts = parts.ToImmutableSortedDictionary(static part => part.Key, static part => new GroupPartDto { Axis = part.Axis }) };
		var device = EditorProfiles.Flight.Devices!["left"] with
		{
			Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("main", Stick(("x", Axis.X), ("y", Axis.Y), ("twist", Axis.Rz))).Add("small", Stick(("x", Axis.Rx), ("y", Axis.Ry))),
		};
		Assert.Equal([AxisWay.Sides, AxisWay.Forward, AxisWay.Twist, null, null, null, null],
			((Axis[])[Axis.X, Axis.Y, Axis.Rz, Axis.Rx, Axis.Ry, Axis.Slider1, Axis.Z]).Select(axis => PictureViews.WayOfAxis(device, ByHand(axis, -100.0, -40.0))));

		var lever = ByHand(Axis.Slider1, -100.0, -40.0);
		var picture = _Picture with { Zones = [lever, Arrow(AxisZoneShape.Sides)] };
		Assert.Equal(0, PictureViews.Others(device, picture));
		Assert.Equal(lever, PictureOf(PictureViews.LayAll(Document(picture), "left", "p1", _View)).Zones[0]);
		Assert.Equal(AxisWay.Forward, PictureViews.LaidBy(device, picture, lever).Arc!.By);
	}

	[Fact]
	public void TiltingTheArrowItself_TakesItOffTheView()
	{
		var changed = PictureOf(LinkedZones.Tilt(Document(_Picture with { Zones = [Arrow(AxisZoneShape.Sides)] }), "left", "p1", $"{AxisZoneShape.Sides}", new() { Lean = 30.0, Towards = 10.0 }, false));
		Assert.Equal((null, 30.0), (changed.Zones[0].Arc!.By, changed.Zones[0].Tilt!.Lean));
	}

	[Fact]
	public void EachHandle_ChangesOneThing_AndStaysUnderThePointer()
	{
		foreach (var start in new[] { _View, _View with { Lean = 40.0, Towards = -70.0, Turn = 20.0 }, _View with { Lean = 115.0 } })
		{
			foreach (var part in Enum.GetValues<ViewPart>())
			{
				Assert.Equal(start, Rounded(PictureViews.Dragged(start, part, 0.0, 0.0, _Picture)));
			}

			// Along the ring, or out of it, the handle follows.
			var turned = PictureViews.HandleOf(start with { Turn = start.Turn + 40.0 }, ViewPart.Away, 0.0);
			var from = PictureViews.HandleOf(start, ViewPart.Away, 0.0);
			Assert.Equal(start with { Turn = start.Turn + 40.0 }, Rounded(PictureViews.Dragged(start, ViewPart.Away, turned.X - from.X, turned.Y - from.Y, _Picture)));
		}

		Assert.Equal(_View with { X = 0.6, Y = 0.55 }, Rounded(PictureViews.Dragged(_View, ViewPart.Place, 0.1, -0.05, _Picture)));

		// The near edge past the middle: from below.
		Assert.InRange(PictureViews.Dragged(_View, ViewPart.Open, 0.0, -0.06, _Picture).Lean, 91.0, 130.0);

		static PictureView Rounded(PictureView view) => view with { X = Math.Round(view.X, 6), Y = Math.Round(view.Y, 6), Radius = Math.Round(view.Radius, 6), Lean = Math.Round(view.Lean, 4), Towards = Math.Round(view.Towards, 4), Turn = Math.Round(view.Turn, 4) };
	}

	[Fact]
	public void TheRing_BeginsOnTheBase_WhateverTheFeetOfTheOtherArrowsAre()
	{
		var picture = _Picture with { View = null, Zones = [ByHand(Axis.X, -100.0, -40.0), ByHand(Axis.Slider1, -100.0, -40.0)] };
		var start = PictureViews.Start(null, picture, new(0.45, 0.7, 0.08));
		Assert.Equal((0.45, 0.08), (start.X, start.Radius));
		Assert.Equal(0.7, PictureViews.HandleOf(start, ViewPart.Open, 0.0).Y, 0.001);

		// Nobody can tell where the base is.
		start = PictureViews.Start(null, picture);
		Assert.Equal((0.5, 0.66, 0.1), (start.X, Math.Round(start.Y, 3), start.Radius));
	}

	[Fact]
	public void TheRing_BeginsAtTheFootOfAnArrow_ThatThenLiesByItAsBefore()
	{
		var plain = _Picture with { View = null };
		var twist = Arrow(AxisZoneShape.Twist, plain);
		var picture = plain with { Zones = [twist] };
		var start = PictureViews.Start(null, picture, new(0.2, 0.7, 0.08));
		Assert.Equal((twist.Arc!.X, twist.Arc.Y, Math.Round(twist.Tilt!.Lean, 1)), (start.X, start.Y, start.Lean));
		var laid = PictureOf(PictureViews.LayAll(Document(picture), "left", "p1", start)).Zones[0];
		Assert.Equal(AxisWay.Twist, laid.Arc!.By);
		AssertSame(twist, laid);
	}
}
