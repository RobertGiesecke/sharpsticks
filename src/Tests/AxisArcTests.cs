using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Zones that lie at an angle, and the arrows of axes on pictures: their geometry, how they are dragged, and what is stored.</summary>
public sealed class AxisArcTests
{
	private const double Ratio = 800.0 / 600.0;
	private static readonly DevicePicture Picture = new() { Id = "p1", File = $"{1:x64}.webp", Width = 800, Height = 600 };
	private static readonly PictureZone Drawn = new() { Id = "z1", Axis = Axis.Z, X = 0.35, Y = 0.7, Width = 0.3, Height = 0.12 };

	private static PictureZone Shaped(AxisZoneShape shape, PictureZone? zone = null) => AxisArcs.Shaped(Picture, zone ?? Drawn, shape);

	private static PictureZone Stored(PictureZone zone) => Assert.Single(DevicePictures.Of(DevicePictures.With(new() { Name = "Stick" }, [Picture with { Zones = [zone] }]))[0].Zones);

	[Theory]
	[InlineData(AxisZoneShape.Rectangle)]
	[InlineData(AxisZoneShape.Ellipse)]
	[InlineData(AxisZoneShape.Twist)]
	[InlineData(AxisZoneShape.Sides)]
	[InlineData(AxisZoneShape.Forward)]
	public void EachShape_IsKnownAgain_AlsoAfterItWasStored(AxisZoneShape shape)
	{
		var zone = Shaped(shape);
		Assert.Equal(shape, AxisArcs.ShapeOf(zone));

		var stored = Stored(zone);
		Assert.Equal(shape, AxisArcs.ShapeOf(stored));
		Assert.Equal(shape > AxisZoneShape.Ellipse, stored.Arc is not null);
		Assert.Equal(stored, Stored(stored));

		// An older editor shows a zone at the place of the arrow.
		Assert.True(stored is { X: >= 0.0, Y: >= 0.0, Width: > 0.02, Height: > 0.02 } && stored.X + stored.Width <= 1.0001 && stored.Y + stored.Height <= 1.0001);

		// Back to a plain shape, nothing of the arrow is left.
		Assert.Equal((null, null), Shaped(AxisZoneShape.Rectangle, zone) is var plain ? (plain.Arc, plain.Tilt) : default);
	}

	[Fact]
	public void ATwist_GoesFromTheLeftToTheRight_InFrontOfTheGrip_AndEndsBehindIt()
	{
		var twist = Shaped(AxisZoneShape.Twist);
		var (low, middle, high) = (AxisArcs.At(twist, twist.Arc!.From), AxisArcs.At(twist, AxisArcs.AngleOf(twist.Arc, 0.0)), AxisArcs.At(twist, twist.Arc.To));

		Assert.True(low.X < middle.X && middle.X < high.X);
		Assert.True(low.IsBack && high.IsBack && !middle.IsBack);
		Assert.True(middle.Y > low.Y);
		Assert.Contains(AxisArcs.Band(twist, twist.Arc.From, twist.Arc.To), static piece => piece.IsBack);

		// All of it in front, if that is wanted.
		Assert.All(AxisArcs.Whole(twist with { Arc = twist.Arc with { Behind = false } }), static piece => Assert.False(piece.IsBack));
	}

	[Theory]
	[InlineData(-1.0, true)]
	[InlineData(1.0, false)]
	public void AnAxisThatRestsAtAnEnd_CanHaveOneHead_AtTheOther(double rest, bool isHigh)
	{
		// A new one has it, and one that was there stays as it is.
		var arrow = AxisArcs.Shaped(Picture, Drawn, AxisZoneShape.Sides, rest: rest);
		Assert.True(arrow.Arc!.OneHead && Stored(arrow).Arc!.OneHead);
		Assert.True(AxisArcs.Shaped(Picture, arrow, AxisZoneShape.Twist, rest: 0.0).Arc!.OneHead);
		Assert.False(AxisArcs.Shaped(Picture, Shaped(AxisZoneShape.Sides), AxisZoneShape.Twist, rest: rest).Arc!.OneHead);
		Assert.False(AxisArcs.Shaped(Picture, Drawn, AxisZoneShape.Sides, rest: 0.0).Arc!.OneHead);

		var only = AxisArcs.OnlyHead(arrow.Arc, rest);
		Assert.Equal(isHigh, only);
		Assert.Null(AxisArcs.OnlyHead(arrow.Arc, 0.0));
		Assert.Null(AxisArcs.OnlyHead(Shaped(AxisZoneShape.Sides).Arc, rest));

		// The head and the sign of the other end are nowhere.
		var missing = AxisArcs.Tip(arrow, !isHigh);
		Assert.DoesNotContain(AxisArcs.Whole(arrow, only), part => part.Outline.Contains(missing));
		Assert.Equal(AxisArcs.Whole(arrow).Count - 1, AxisArcs.Whole(arrow, only).Count);
		Assert.Equal(isHigh ? 2 : 1, AxisArcs.Signs(arrow, only).Count(static letter => letter == 'M'));
		Assert.Equal(AxisArcs.Shapes(arrow).Count - 2, AxisArcs.Shapes(arrow, only).Count);
		Assert.Equal(AxisArcs.HeadSides(arrow).Count() / 2, AxisArcs.HeadSides(arrow, only).Count());
		Assert.True(AxisArcs.SignsAcross(arrow, only) is var (left, right) && right - left < 0.05);

		// Lit at its end, and not where it has none.
		Assert.Contains(AxisArcs.Lit(arrow, rest, -rest, only), part => part.Outline.Contains(AxisArcs.Tip(arrow, isHigh)));
		Assert.DoesNotContain(AxisArcs.Lit(arrow, 0.0, rest, only), part => part.Outline.Contains(missing));

		// A split one has both.
		Assert.False(AxisArcs.Split(Picture, arrow).Arc!.OneHead);
	}

	[Fact]
	public void AStick_IsTiltedAroundTheFoot_ThatItIsTwistedAround()
	{
		var twist = Shaped(AxisZoneShape.Twist);
		var picture = Picture with { Zones = [twist] };
		var sides = AxisArcs.Shaped(picture, new() { Id = "z2", Axis = Axis.X, X = 0.45, Y = 0.1, Width = 0.1, Height = 0.05 }, AxisZoneShape.Sides);

		Assert.Equal((twist.Arc!.X, twist.Arc.Y), (sides.Arc!.X, sides.Arc.Y));
		var top = AxisArcs.At(sides, AxisArcs.Middle(sides.Arc));
		Assert.Equal((0.5, 0.125 / Ratio), (Math.Round(top.X, 6), Math.Round(top.Y, 6)), (left, right) => Math.Abs(left.Item1 - right.Item1) < 1e-5 && Math.Abs(left.Item2 - right.Item2) < 1e-5);
	}

	[Fact]
	public void Swap_TurnsTheWayAround()
	{
		var sides = Shaped(AxisZoneShape.Sides);
		var swapped = AxisArcs.Swapped(sides);

		Assert.Equal(AxisArcs.At(sides, sides.Arc!.To), AxisArcs.At(swapped, AxisArcs.AngleOf(swapped.Arc!, -1.0)));
		Assert.Equal(sides, AxisArcs.Swapped(swapped));
	}

	[Theory]
	[InlineData(AxisZoneShape.Twist)]
	[InlineData(AxisZoneShape.Sides)]
	[InlineData(AxisZoneShape.Forward)]
	public void AHandle_FollowsThePointer(AxisZoneShape shape)
	{
		var zone = Shaped(shape);
		foreach (var part in (ZonePart[])[ZonePart.ArcFrom, ZonePart.ArcTo, ZonePart.ArcSize])
		{
			// Not moved, nothing changes. An end is found in steps.
			Assert.InRange(Apart(AxisArcs.HandleOf(AxisArcs.Dragged(Picture, zone, zone, part, 0.0, 0.0), part), AxisArcs.HandleOf(zone, part)), 0.0, 0.004);
		}

		var from = AxisArcs.HandleOf(zone, ZonePart.ArcSize);
		var sized = AxisArcs.Dragged(Picture, zone, zone, ZonePart.ArcSize, 0.03, 0.02 * Ratio);
		Assert.InRange(Apart(AxisArcs.HandleOf(sized, ZonePart.ArcSize), (from.X + 0.03, from.Y + 0.02)), 0.0, 1e-6);
		Assert.Equal((zone.Arc!.X, zone.Arc.Y, zone.Tilt), (sized.Arc!.X, sized.Arc.Y, sized.Tilt));

		static double Apart((double X, double Y) one, (double X, double Y) other) => double.Hypot(one.X - other.X, one.Y - other.Y);
	}

	[Fact]
	public void TheEnds_StayApart_AndInTheirOrder()
	{
		var zone = Shaped(AxisZoneShape.Sides);
		for (var press = 0; press < 40; press++)
		{
			zone = AxisArcs.Nudged(Picture, zone, ZonePart.ArcTo, -1, 0, isLarge: true);
		}

		Assert.Equal(10.0, zone.Arc!.To - zone.Arc.From, 6);
	}

	[Fact]
	public void OnlyAnAxis_HasAnArrow()
	{
		var twist = Shaped(AxisZoneShape.Twist);
		Assert.NotNull(PictureEdits.Assigned(twist, "stick", new DeviceAxisSourceDto { Device = "stick", Axis = Axis.X }).Arc);
		Assert.Null(PictureEdits.Fit(PictureEdits.Assigned(twist, "stick", new DeviceButtonSourceDto { Device = "stick", Button = 3 })).Arc);
	}

	// ---- An arrow in two pieces ----------------------------------------------------------------

	[Theory]
	[InlineData(AxisZoneShape.Twist)]
	[InlineData(AxisZoneShape.Sides)]
	[InlineData(AxisZoneShape.Forward)]
	public void Split_TakesTheMiddleOut_AndJoinLeadsBack(AxisZoneShape shape)
	{
		var zone = Shaped(shape);
		var split = AxisArcs.Split(Picture, zone);
		var (arc, gap) = (split.Arc!, split.Arc!.Gap!);

		Assert.InRange(Math.Abs(gap.To - gap.From) / Math.Abs(arc.To - arc.From), 0.35, 0.4001);
		Assert.Equal(AxisArcs.Middle(arc), (gap.From + gap.To) / 2.0, 6);
		Assert.Equal(split, AxisArcs.Split(Picture, split));
		Assert.Equal(zone, AxisArcs.Joined(Picture, split));
		Assert.Equal(shape, AxisArcs.ShapeOf(split));

		// Nothing of it is in the gap: not the band, not the end of a line, and not the handle that is on the band.
		var middle = AxisArcs.At(split, AxisArcs.Middle(arc));
		Assert.DoesNotContain(AxisArcs.Whole(split), part => IsInside(part.Outline, middle.X, middle.Y));
		var handle = AxisArcs.HandleOf(split, ZonePart.ArcSize);
		Assert.Contains(AxisArcs.Whole(split), part => IsInside(part.Outline, handle.X, handle.Y));
		Assert.All(AxisArcs.Edge(split), point => Assert.True(double.Hypot(point.X - middle.X, point.Y - middle.Y) > 0.02));

		// It is stored, and swapped as a whole.
		Assert.Equal(Stored(split), Stored(Stored(split)));
		Assert.NotNull(Stored(split).Arc!.Gap);
		Assert.Equal(split, AxisArcs.Swapped(AxisArcs.Swapped(split)));
		Assert.Equal((gap.To, gap.From), AxisArcs.Swapped(split).Arc!.Gap is { } swapped ? (swapped.From, swapped.To) : default);
	}

	private static bool IsInside(List<(double X, double Y)> outline, double x, double y)
	{
		var isInside = false;
		for (var index = 0; index < outline.Count; index++)
		{
			var (one, other) = (outline[index], outline[(index + 1) % outline.Count]);
			if (one.Y > y != other.Y > y && x < (other.X - one.X) * (y - one.Y) / (other.Y - one.Y) + one.X)
			{
				isInside = !isInside;
			}
		}

		return isInside;
	}

	[Fact]
	public void EachPiece_FillsFromItsInnerEnd()
	{
		var split = AxisArcs.Split(Picture, Shaped(AxisZoneShape.Sides));
		var gap = split.Arc!.Gap!;
		var (left, right) = (AxisArcs.At(split, gap.From).X, AxisArcs.At(split, gap.To).X);

		Assert.All(AxisArcs.Lit(split, 0.0, -0.5), piece => Assert.All(piece.Outline, point => Assert.True(point.X < left + 0.01)));
		Assert.All(AxisArcs.Lit(split, 0.0, 0.5), piece => Assert.All(piece.Outline, point => Assert.True(point.X > right - 0.01)));
		Assert.Equal((gap.From, split.Arc.From), (AxisArcs.AngleOf(split.Arc, -1e-12), AxisArcs.AngleOf(split.Arc, -1.0)), (one, other) => Math.Abs(one.Item1 - other.Item1) < 1e-6 && one.Item2.Equals(other.Item2));

		// An axis that rests at its low end fills both of them, and nothing between.
		var all = AxisArcs.Lit(split, -1.0, 0.5);
		Assert.Equal(2, all.Count);
		Assert.DoesNotContain(all, piece => IsInside(piece.Outline, (left + right) / 2.0, AxisArcs.At(split, AxisArcs.Middle(split.Arc)).Y));
	}

	[Fact]
	public void AnInnerEnd_MovesAlone_AndWithShiftTheWholeGapDoes()
	{
		var split = AxisArcs.Split(Picture, Shaped(AxisZoneShape.Sides));
		var gap = split.Arc!.Gap!;
		var (atX, atY) = AxisArcs.HandleOf(split, ZonePart.GapTo);
		var wanted = AxisArcs.At(split, gap.To + 3.0);
		var alone = AxisArcs.Dragged(Picture, split, split, ZonePart.GapTo, wanted.X - atX, (wanted.Y - atY) * Ratio).Arc!.Gap!;
		var both = AxisArcs.Dragged(Picture, split, split, ZonePart.GapTo, wanted.X - atX, (wanted.Y - atY) * Ratio, isBoth: true).Arc!.Gap!;
		Assert.Equal((gap.From, gap.To + 3.0), (alone.From, Math.Round(alone.To, 6)));
		Assert.Equal((gap.From + 3.0, gap.To + 3.0), (Math.Round(both.From, 6), Math.Round(both.To, 6)));

		// Something of the band is left at each head, and the gap stays open, whatever is moved.
		foreach (var part in (ZonePart[])[ZonePart.GapFrom, ZonePart.GapTo, ZonePart.ArcFrom, ZonePart.ArcTo])
		{
			foreach (var way in (int[])[-1, 1])
			{
				foreach (var isLarge in (bool[])[false, true])
				{
					var zone = split;
					for (var press = 0; press < 60; press++)
					{
						zone = AxisArcs.Nudged(Picture, zone, part, way, 0, isLarge);
					}

					var arc = zone.Arc!;
					Assert.True(arc.Gap!.From - arc.From > 1.0 && arc.Gap.To - arc.Gap.From >= 0.999 && arc.To - arc.Gap.To > 1.0, $"{part} {way} {isLarge}: {arc}");
				}
			}
		}
	}

	[Fact]
	public void AGap_ThatIsNotInTheArrow_IsLeftOut_WhenItIsRead()
	{
		var zone = Shaped(AxisZoneShape.Sides);
		Assert.Null(Stored(zone with { Arc = zone.Arc! with { Gap = new() { From = -80.0, To = -90.0 } } }).Arc!.Gap);
		Assert.Null(Stored(zone with { Arc = zone.Arc! with { Gap = new() { From = -120.0, To = -80.0 } } }).Arc!.Gap);
	}
	// ---- A control as one piece ----------------------------------------------------------------

	private static ImmutableArray<PictureZone> Cross() =>
	[
		.. ((string Id, double X, double Y)[])[("up", 0.0, -0.08), ("right", 0.06, 0.0), ("down", 0.0, 0.08), ("left", -0.06, 0.0), ("press", 0.0, 0.0)] is var parts
			? parts.Select(static part => new PictureZone { Id = part.Id, X = 0.5 + part.X - 0.025, Y = 0.5 + part.Y - 0.03, Width = 0.05, Height = 0.06 }) : [],
	];

	private static (double X, double Y) On(TiltFrame frame, PictureZone zone) => ZoneTilts.MiddleOf(zone) is var middle ? ZoneSurface.Of(frame.Tilt).FromPicture(middle.X - frame.X, middle.Y / Ratio - frame.Y) : default;

	[Fact]
	public void ThePartsOfAControl_KeepTheirPlacesOnItsSurface_WhereverItLeans()
	{
		var flat = Cross();
		var before = ZoneTilts.FrameOf(flat, flat[0], Ratio);
		var parts = flat;
		foreach (var tilt in (ZoneTilt[])[new() { Lean = 40.0, Towards = 160.0 }, new() { Lean = 75.0, Towards = -20.0, Turn = 30.0 }, new() { Lean = 85.0, Towards = 90.0, Turn = -100.0 }])
		{
			parts = ZoneTilts.Tilted(Picture, parts, parts[1], tilt);
			var frame = ZoneTilts.FrameOf(parts, parts[1], Ratio);
			Assert.All(parts, part => Assert.Equal(tilt, part.Tilt));
			Assert.Equal((before.X, before.Y), (frame.X, frame.Y), (one, other) => Math.Abs(one.X - other.X) < 1e-9 && Math.Abs(one.Y - other.Y) < 1e-9);
			Assert.All(flat.Zip(parts), pair => Assert.Equal(On(before, pair.First), On(frame, pair.Second), (one, other) => double.Hypot(one.X - other.X, one.Y - other.Y) < 1e-6));
			Assert.Equal(before.HalfHeight, frame.HalfHeight, 6);
		}

		Assert.All(flat.Zip(ZoneTilts.Tilted(Picture, parts, parts[3], null)), static pair => Assert.True(pair.Second.Tilt is null && double.Hypot(pair.First.X - pair.Second.X, pair.First.Y - pair.Second.Y) < 1e-6));
	}

	[Fact]
	public void PartsThatLeanedOtherwise_TakeTheTiltOfTheOneThatIsDragged()
	{
		var parts = Cross();
		parts = parts.SetItem(0, parts[0] with { Tilt = new() { Lean = 30.0, Towards = 10.0 } });
		Assert.Single(ZoneTilts.Tilted(Picture, parts, parts[2], new() { Lean = 50.0, Towards = 45.0 }).Select(static part => part.Tilt).Distinct());
	}

	[Theory]
	[InlineData(0.0, 0.0, 0.0)]
	[InlineData(40.0, 160.0, 0.0)]
	[InlineData(85.0, -90.0, 0.0)]
	[InlineData(60.0, -90.0, 180.0)]
	public void TheHandlesOfATilt_AreApart_AndADragBeginsWhereItIs(double lean, double towards, double turn)
	{
		const double width = 500.0;
		var zone = Cross()[0] with { Tilt = ZoneTilts.Tidy(new() { Lean = lean, Towards = towards, Turn = turn }) };
		var frame = ZoneTilts.FrameOf([zone], zone, Ratio);
		var ((pinX, pinY), (upX, upY)) = (frame.PinAt(width), frame.UpAt(width));
		Assert.True(double.Hypot(pinX - upX, pinY - upY) * width > 17.9);
		Assert.InRange(frame.PinLength(width) * width, 40.0, 120.0);

		var same = frame.Leaned(0.0, 0.0, width);
		Assert.Equal((lean, turn), (Math.Round(same.Lean, 3), same.Turn));
		var turned = ZoneTilts.Tidy(frame.TurnedTo(upX, upY, false));
		Assert.Equal(zone.Tilt?.Turn ?? 0.0, turned?.Turn ?? 0.0, (one, other) => Math.Abs(Math.IEEERemainder(one - other, 360.0)) < 0.2);
	}
	// ---- Zones at an angle ---------------------------------------------------------------------

	[Theory]
	[InlineData(0.0, 0.0, 0.0)]
	[InlineData(60.0, -90.0, 0.0)]
	[InlineData(40.0, 30.0, 75.0)]
	[InlineData(85.0, 200.0, -20.0)]
	public void ASurface_LeadsIntoThePicture_AndBack(double lean, double towards, double turn)
	{
		var surface = ZoneSurface.Of(new() { Lean = lean, Towards = towards, Turn = turn });
		var (x, y) = surface.ToPicture(0.3, -0.7);
		var (backX, backY) = surface.FromPicture(x, y);
		Assert.Equal((0.3, -0.7), (Math.Round(backX, 9), Math.Round(backY, 9)));

		// It gets shorter along the pin, and stays as it is across.
		var plain = ZoneSurface.Of(new() { Lean = lean, Towards = towards });
		var (sin, cos) = Math.SinCos(double.DegreesToRadians(towards));
		Assert.Equal(Math.Cos(double.DegreesToRadians(lean)), plain.ToPicture(cos, sin) is var along ? double.Hypot(along.X, along.Y) : 0.0, 9);
		Assert.Equal(1.0, plain.ToPicture(-sin, cos) is var across ? double.Hypot(across.X, across.Y) : 0.0, 9);
	}

	[Fact]
	public void ThePin_IsWhereItWasPut()
	{
		var tilt = ZoneTilts.Leaning(new() { Turn = 30.0 }, 0.3, -0.4);
		var (x, y) = ZoneTilts.PinOf(tilt);
		Assert.Equal((0.3, -0.4, 30.0), (Math.Round(x, 9), Math.Round(y, 9), tilt.Turn));

		// Outside of the ball it leans as far as it can, and near the middle it is flat.
		Assert.Equal(ZoneTilt.MostLean, ZoneTilts.Leaning(null, 3.0, 0.0).Lean);
		Assert.Null(ZoneTilts.Tidy(ZoneTilts.Leaning(null, 0.05, 0.03)));
		Assert.Equal(new() { Turn = -90.0 }, ZoneTilts.Tidy(new() { Lean = 2.0, Towards = 40.0, Turn = 270.0 }));
	}

	[Fact]
	public void ATilt_IsStored_AndAZoneWithoutOne_SaysNothingAboutIt()
	{
		var tilt = new ZoneTilt { Lean = 42.5, Towards = -30.0, Turn = 15.0 };
		var zone = new PictureZone { Id = "z1", Button = 3, X = 0.1, Y = 0.2, Width = 0.05, Height = 0.05, Tilt = tilt };

		Assert.Equal(zone, Stored(zone));
		var text = DevicePictures.With(new() { Name = "Stick" }, [Picture with { Zones = [zone with { Tilt = null }] }]).Ui!.ToJsonString();
		Assert.DoesNotContain("tilt", text, StringComparison.Ordinal);
		Assert.DoesNotContain("arc", text, StringComparison.Ordinal);
	}

	[Fact]
	public void TheCornerOfATiltedZone_FollowsThePointer_AndTheOppositeOneStays()
	{
		var zone = new PictureZone { Id = "z1", Button = 3, X = 0.4, Y = 0.4, Width = 0.1, Height = 0.1, Tilt = new() { Lean = 50.0, Towards = -60.0, Turn = 20.0 } };
		var sized = ZoneTilts.Dragged(zone, 0.03, 0.02, Ratio);

		var (corner, dragged) = (ZoneTilts.EdgeOf(zone, 1, 1, 0.0, Ratio), ZoneTilts.EdgeOf(sized, 1, 1, 0.0, Ratio));
		Assert.Equal((corner.X + 0.03, corner.Y + 0.02), dragged, (left, right) => Math.Abs(left.Item1 - right.Item1) < 1e-9 && Math.Abs(left.Item2 - right.Item2) < 1e-9);
		var (opposite, stays) = (ZoneTilts.EdgeOf(zone, -1, -1, 0.0, Ratio), ZoneTilts.EdgeOf(sized, -1, -1, 0.0, Ratio));
		Assert.Equal(opposite, stays, (left, right) => Math.Abs(left.X - right.X) < 1e-9 && Math.Abs(left.Y - right.Y) < 1e-9);
	}

	[Fact]
	public void AZone_IsTurnedToThePointer_WithShiftInSteps()
	{
		var zone = new PictureZone { Id = "z1", Button = 3, X = 0.4, Y = 0.4, Width = 0.1, Height = 0.1 };
		var middle = ZoneTilts.MiddleOf(zone);

		Assert.Equal(new() { Turn = 90.0 }, ZoneTilts.Tidy(ZoneTilts.FrameOf([zone], zone, Ratio).TurnedTo(middle.X + 0.2, (middle.Y) / Ratio, isStepped: false)));
		Assert.Equal(new() { Turn = 90.0 }, ZoneTilts.Tidy(ZoneTilts.FrameOf([zone], zone, Ratio).TurnedTo(middle.X + 0.2, (middle.Y + 0.02) / Ratio, isStepped: true)));
		Assert.Null(ZoneTilts.Tidy(ZoneTilts.FrameOf([zone], zone, Ratio).TurnedTo(middle.X, (middle.Y - 0.2) / Ratio, isStepped: false)));
	}

	[Fact]
	public void TiltedZones_CoverWhatIsSeenOfThem()
	{
		// Two long zones side by side. Seen nearly from the edge that is between them, they are apart from what lies there.
		var zone = new PictureZone { Id = "z1", Button = 1, X = 0.2, Y = 0.4, Width = 0.2, Height = 0.05 };
		var above = new PictureZone { Id = "z2", Button = 2, X = 0.28, Y = 0.3, Width = 0.03, Height = 0.05 };

		Assert.False(ZoneCover.Overlap(zone, above, Ratio));
		Assert.True(ZoneCover.Overlap(zone with { Tilt = new() { Turn = 90.0 } }, above, Ratio));
		Assert.True(ZoneCover.Overlap(above, zone with { Tilt = new() { Turn = 90.0 } }, Ratio));
		var beside = above with { X = 0.36, Y = 0.4 };
		Assert.True(ZoneCover.Overlap(zone, beside, Ratio));
		Assert.False(ZoneCover.Overlap(zone with { Tilt = new() { Lean = 80.0 } }, beside, Ratio));
	}

	[Fact]
	public void ALineBehindATiltedZone_IsHiddenWhereTheZoneIsSeen()
	{
		var outline = ZoneTilts.Outline(new() { Id = "z", Tilt = new() { Turn = 45.0 } }, 2.0, 2.0);
		var (enter, leave) = Assert.NotNull(ZoneTilts.Inside((-2.0, 0.0), (2.0, 0.0), outline));
		Assert.Equal((0.5 - Math.Sqrt(2.0) / 4.0, 0.5 + Math.Sqrt(2.0) / 4.0), (enter, leave), (left, right) => Math.Abs(left.Item1 - right.Item1) < 1e-9 && Math.Abs(left.Item2 - right.Item2) < 1e-9);
		Assert.Null(ZoneTilts.Inside((-2.0, 1.2), (2.0, 1.2), outline.Select(static point => (point.X, point.Y * 0.8)).ToArray()));
	}

	[Fact]
	public void TheLabelOfAnArrow_LeadsToItsFrontPart()
	{
		var twist = Shaped(AxisZoneShape.Twist);
		var labels = PictureLabels.Place((900.0, 500.0), Ratio, [new() { Zone = twist, Width = 60.0, Height = 28.0, IsRouted = true }], LabelsShown.All);
		var (to, picture) = (labels.Labels[0].To, labels.Picture);

		var front = AxisArcs.Whole(twist).Where(static piece => !piece.IsBack).SelectMany(static piece => piece.Outline);
		Assert.Contains(front, point => double.Hypot(picture.X + point.X * picture.Width - to.X, picture.Y + point.Y * picture.Width - to.Y) < 4.0);
	}

	[Theory]
	[InlineData(-90.0)]
	[InlineData(90.0)]
	public void TheSignsOfATwist_AreBesideItsHeads_AwayFromTheGrip(double towards)
	{
		var twist = Shaped(AxisZoneShape.Twist) with { Tilt = new() { Lean = 70.0, Towards = towards } };
		var (low, high) = (AxisArcs.Sign(twist, false), AxisArcs.Sign(twist, true));

		Assert.True(low.X < AxisArcs.At(twist, twist.Arc!.From).X && high.X > AxisArcs.At(twist, twist.Arc.To).X);
		Assert.Equal(3, AxisArcs.Signs(twist).Count(static letter => letter == 'M'));
	}

	/// <summary>Not across the device to the far half, only because the plus is in the way to the near one.</summary>
	[Theory]
	[InlineData(0.0, 0.0)]
	[InlineData(0.02, -0.05)]
	[InlineData(0.05, 0.05)]
	public void TheLineToASplitArrow_LeadsToTheHalfBesideTheLabel(double right, double down)
	{
		var arrow = new PictureZone
		{
			Id = "y", Axis = Axis.Y, Shape = PictureZoneShape.Ellipse, X = 0.1, Y = 0.1, Width = 0.6, Height = 0.8, Tilt = new() { Lean = 70.0, Towards = 20.0 },
			Arc = new() { X = 0.45, Y = 0.9, Radius = 0.9, From = -175.0, To = -90.0, Gap = new() { From = -165.0, To = -110.0 }, Scale = 1.8 },
		};
		var (plus, minus) = (AxisArcs.Sign(arrow, true), AxisArcs.Sign(arrow, false));
		// The label was put there by hand, with its edge right beside the plus.
		var moved = arrow with { LabelX = plus.X + 0.05 + right, LabelY = (plus.Y + down) * Ratio - 0.03 };
		var all = PictureLabels.Place((900.0, 500.0), Ratio, [new() { Zone = moved, Width = 60.0, Height = 28.0, IsRouted = true }], LabelsShown.All);
		var (at, placed) = (all.Picture, all.Labels[0]);

		double To((double X, double Y) sign) => double.Hypot(at.X + sign.X * at.Width - placed.To.X, at.Y + sign.Y * at.Width - placed.To.Y);
		Assert.True(To(plus) < To(minus) / 2.0, $"It ends {To(plus):0} px from the plus and {To(minus):0} px from the minus.");
	}

	[Fact]
	public void TheLinesToArrows_DontGoAcrossTheSigns_OrOtherArrows()
	{
		var twist = Shaped(AxisZoneShape.Twist);
		var picture = Picture with { Zones = [twist] };
		var sides = AxisArcs.Shaped(picture, new() { Id = "z2", Axis = Axis.X, X = 0.45, Y = 0.1, Width = 0.1, Height = 0.05 }, AxisZoneShape.Sides);
		var forward = AxisArcs.Shaped(picture, new() { Id = "z3", Axis = Axis.Y, X = 0.45, Y = 0.1, Width = 0.1, Height = 0.05 }, AxisZoneShape.Forward);
		PictureZone[] zones = [sides, forward, twist];
		var placed = PictureLabels.Place((900.0, 500.0), Ratio, [..zones.Select(static zone => new PictureLabel { Zone = zone, Width = 60.0, Height = 28.0, IsRouted = true })], LabelsShown.All);

		foreach (var (label, own) in placed.Labels.Zip(zones))
		{
			// In shares of the picture's width. A little before the end, which is on the band.
			var (from, to) = (Share(label.From), Share(label.To));
			for (var step = 0; step < 98; step++)
			{
				var point = (X: from.X + (to.X - from.X) * step / 100.0, Y: from.Y + (to.Y - from.Y) * step / 100.0);
				foreach (var zone in zones)
				{
					Assert.True(double.Hypot(AxisArcs.Sign(zone, true).X - point.X, AxisArcs.Sign(zone, true).Y - point.Y) > 0.008, $"The line to {own.Id} goes across the plus of {zone.Id}.");
					Assert.True(zone == own || zone == twist || !AxisArcs.Head(zone, false).Outline.Append(AxisArcs.Tip(zone, true)).Any(corner => double.Hypot(corner.X - point.X, corner.Y - point.Y) < 0.004), $"The line to {own.Id} goes across a head of {zone.Id}.");
				}
			}
		}

		(double X, double Y) Share((double X, double Y) point) => ((point.X - placed.Picture.X) / placed.Picture.Width, (point.Y - placed.Picture.Y) / placed.Picture.Width);
	}
}