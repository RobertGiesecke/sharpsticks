using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>Cutting a picture in two: the line, and where everything on the picture is after it.</summary>
public sealed class PictureCutTests
{
	private const double Ratio = 800.0 / 600.0;

	private static PictureZone At(string id, double x, double y) => new() { Id = id, Button = 1, X = x - 0.05, Y = y - 0.05, Width = 0.1, Height = 0.1 };

	private static readonly PictureZone _Arrow = new()
	{
		Id = "arrow", Axis = Axis.Z, X = 0.7, Y = 0.7, Width = 0.16, Height = 0.08, Tilt = new() { Lean = 70.0, Towards = -90.0 },
		Arc = new() { X = 0.78, Y = 0.55, Radius = 0.08, From = 215.0, To = -35.0, By = AxisWay.Twist },
	};

	private static readonly DevicePicture _Picture = new()
	{
		Id = "p1", File = $"{1:x64}.webp", Name = "Both", Width = 800, Height = 600,
		View = new() { X = 0.78, Y = 0.55, Radius = 0.1, Lean = 70.0, Towards = -90.0, Turn = -90.0 },
		Zones =
		[
			At("left", 0.2, 0.3) with { LabelX = -0.3, LabelY = 0.1, Tilt = new() { Lean = 40.0, Towards = 20.0, Turn = 10.0 } },
			At("right", 0.8, 0.6) with { LabelX = 0.1, LabelY = 0.2 },
			_Arrow,
		],
	};

	private static readonly CutPart _One = new($"{2:x64}.webp", 300, 480, 0.05, 0.1, 0.375, 0.8);
	private static readonly CutPart _Other = new($"{3:x64}.webp", 400, 500, 0.5, 0.05, 0.5, 5.0 / 6.0);

	private static readonly ProfileDocument _Document = EditorProfiles.Flight with { Devices = EditorProfiles.Flight.Devices!.SetItem("left", DevicePictures.With(EditorProfiles.Flight.Devices!["left"], [_Picture])) };

	private static ImmutableArray<DevicePicture> Pictures(ProfileDocument document) => DevicePictures.Of(document.Devices!["left"]);

	[Fact]
	public void TheLine_LeavesSomethingOnBothSides_WhereverItIsPushed()
	{
		foreach (var (x, y, isAcross) in new[] { (1, 0, false), (-1, 0, false), (0, 1, true), (0, -1, true) })
		{
			var line = PictureCuts.Straight(0.5, isAcross);
			for (var press = 0; press < 80; press++)
			{
				line = PictureCuts.Nudged(line, null, x, y, true, Ratio);
			}

			var at = isAcross ? line.Y1 : line.X1;
			Assert.True(x + y > 0 ? at is > 0.8 and < 1.0 : at is > 0.0 and < 0.2, $"{line}");
		}
	}

	[Theory]
	[InlineData(0.5, 0.0, 0.5, 1.0, true)]
	[InlineData(0.5, 1.0, 0.5, 0.0, true)]
	[InlineData(0.2, 0.0, 0.8, 1.0, true)]
	[InlineData(0.0, 0.45, 1.0, 0.45, false)]
	[InlineData(1.0, 0.45, 0.0, 0.45, false)]
	public void TheFirstSide_IsTheLeftOrTheUpperOne_WhereverTheLineBegins(double x1, double y1, double x2, double y2, bool isBeside)
	{
		var (line, beside) = PictureCuts.InOrder(new(x1, y1, x2, y2), Ratio);
		Assert.Equal((isBeside, true, false), (beside, PictureCuts.IsFirst(line, _Picture.Zones[0], Ratio), PictureCuts.IsFirst(line, _Picture.Zones[1], Ratio)));

		// The script finds the sides by this, in pixels.
		Assert.True((line.X2 - line.X1) * 800.0 * (0.3 - line.Y1) * 600.0 - (line.Y2 - line.Y1) * 600.0 * (0.2 - line.X1) * 800.0 > 0.0);
	}

	[Fact]
	public void AfterACut_EverythingIsWhereItWasOnTheDevice()
	{
		var (line, isBeside) = PictureCuts.InOrder(PictureCuts.Straight(0.5), Ratio);
		var cut = Pictures(PictureCuts.Cut(_Document, "left", "p1", line, isBeside, _One, _Other));

		Assert.Equal([("Both, left", 300, 480), ("Both, right", 400, 500)], cut.Select(static part => (part.Name, part.Width, part.Height)));
		Assert.Equal(["left"], cut[0].Zones.Select(static zone => zone.Id));
		Assert.Equal(["right", "arrow"], cut[1].Zones.Select(static zone => zone.Id));

		foreach (var (part, on) in new[] { (_One, cut[0]), (_Other, cut[1]) })
		{
			foreach (var zone in on.Zones)
			{
				var before = _Picture.Zones.Single(was => was.Id == zone.Id);
				Assert.All(Pixels(_Picture, before, 0.0, 0.0).Zip(Pixels(on, zone, part.Left * 800.0, part.Top * 600.0)),
					static pair => Assert.InRange(double.Hypot(pair.First.X - pair.Second.X, pair.First.Y - pair.Second.Y), 0.0, 0.2));
				Assert.Equal((before.Tilt, before.Arc?.By), (zone.Tilt, zone.Arc?.By));
			}
		}

		// The label at the left is still beside its own picture. The other one would be on the first part, so it places itself again.
		Assert.Equal((-0.3 - 0.05) / 0.375, cut[0].Zones[0].LabelX!.Value, 0.001);
		Assert.Null(cut[1].Zones[0].LabelX);

		static IEnumerable<(double X, double Y)> Pixels(DevicePicture on, PictureZone zone, double left, double top) => zone.Arc is { } arc
			? [(left + arc.X * on.Width, top + arc.Y * on.Width), (left + (arc.X + arc.Radius) * on.Width, top + arc.Y * on.Width)]
			: [(left + zone.X * on.Width, top + zone.Y * on.Height), (left + (zone.X + zone.Width) * on.Width, top + (zone.Y + zone.Height) * on.Height)];
	}

	[Fact]
	public void AnArrow_IsAsWideAsBefore_AndSoIsANewOneBesideIt()
	{
		var (line, isBeside) = PictureCuts.InOrder(PictureCuts.Straight(0.5), Ratio);
		var picture = _Picture with { View = null, Zones = [_Arrow with { Arc = _Arrow.Arc! with { By = null, Radius = 0.2 } }] };
		var document = EditorProfiles.Flight with { Devices = EditorProfiles.Flight.Devices!.SetItem("left", DevicePictures.With(EditorProfiles.Flight.Devices!["left"], [picture])) };
		var cut = Pictures(PictureCuts.Cut(document, "left", "p1", line, isBeside, _One, _Other))[1];
		Assert.Equal(2.0, cut.Zones[0].Arc!.Scale);

		var (was, now) = (AxisArcs.Head(picture.Zones[0], true).Outline, AxisArcs.Head(cut.Zones[0], true).Outline);
		Assert.Equal(Length(was, 800.0), Length(now, 400.0), 0.2);
		Assert.Equal(2.0, AxisArcs.Shaped(cut, new() { Id = "new", Axis = Axis.X, X = 0.4, Y = 0.2, Width = 0.2, Height = 0.05 }, AxisZoneShape.Sides).Arc!.Scale);

		static double Length(List<(double X, double Y)> head, double width) => double.Hypot(head[0].X - head[2].X, head[0].Y - head[2].Y) * width;
	}

	[Fact]
	public void CuttingAgain_MakesThree_EachWithAnIdAndANameOfItsOwn()
	{
		var (line, isBeside) = PictureCuts.InOrder(PictureCuts.Straight(0.5), Ratio);
		var cut = Pictures(PictureCuts.Cut(PictureCuts.Cut(_Document, "left", "p1", line, isBeside, _One, _Other), "left", "p1", line, isBeside, _One, _Other));
		Assert.Equal((3, 3, 3), (cut.Length, cut.Select(static part => part.Id).Distinct().Count(), cut.Select(static part => part.Name).Distinct().Count()));
	}

	[Fact]
	public void NothingOfAZone_IsCutOff_WhenASideIsTrimmed()
	{
		var (line, _) = PictureCuts.InOrder(PictureCuts.Straight(0.5), Ratio);
		var box = PictureCuts.BoxOf(line, _Picture, false);
		Assert.True(box[0] <= _Arrow.X && box[1] <= 0.551 && box[2] >= _Arrow.X + _Arrow.Width && box[3] >= _Arrow.Y);
		Assert.Empty(PictureCuts.BoxOf(line, _Picture with { Zones = [_Picture.Zones[1]] }, true));
	}
}
