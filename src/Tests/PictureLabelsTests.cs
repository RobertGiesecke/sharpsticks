using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

public sealed class PictureLabelsTests
{
	private static readonly (double Width, double Height) View = (740.0, 420.0);

	private static PictureLabel Label(string id, double x, double y, double width = 80.0, bool isRouted = true, double size = 0.05) => new()
	{
		Zone = new() { Id = id, X = x, Y = y, Width = size, Height = size }, Width = width, Height = 28.0, IsRouted = isRouted,
	};

	/// <summary>A zone beyond the edge of its picture can be seen whole. If there is room for it, the picture keeps its size.</summary>
	[Theory]
	[InlineData(740.0, 420.0, -0.1, 0.4)]
	[InlineData(740.0, 200.0, 0.4, -0.1)]
	[InlineData(740.0, 200.0, 0.4, 0.9)]
	[InlineData(300.0, 420.0, 0.9, 0.4)]
	[InlineData(150.0, 300.0, -0.1, -0.1)]
	[InlineData(150.0, 300.0, 0.9, 0.9)]
	public void AZoneBeyondTheEdge_IsNotCutOff_AndNoLabelCoversIt(double width, double height, double x, double y)
	{
		PictureLabel[] labels = [Label("a", x, y, size: 0.2), Label("b", 0.5, 0.5)];
		var placed = PictureLabels.Place((width, height), 1.0, labels, LabelsShown.All);
		var zone = placed.Labels[0].Zone;
		Assert.InRange(zone.X, 5.0, width);
		Assert.InRange(zone.Right, 0.0, width - 5.0);
		Assert.InRange(zone.Y, PictureLabels.Top - 0.001, height);
		Assert.InRange(zone.Bottom, 0.0, height - 5.0);
		Assert.DoesNotContain(placed.Labels, label => label.IsShown && Math.Min(label.Rect.Right, zone.Right) - Math.Max(label.Rect.X, zone.X) > 0.1 && Math.Min(label.Rect.Bottom, zone.Bottom) - Math.Max(label.Rect.Y, zone.Y) > 0.1);
		if (width == 740.0 && height == 420.0)
		{
			Assert.Equal(378.0, placed.Picture.Width, 6);
		}
	}

	private static PictureLabel Pin(PictureLabel label, double x, double y) => label with { Zone = label.Zone with { LabelX = x, LabelY = y } };

	private static void AssertNothingIsCovered(PictureLabels placed, (double Width, double Height) view)
	{
		var shown = placed.Labels.Where(static label => label.IsShown).ToArray();
		for (var index = 0; index < shown.Length; index++)
		{
			var rect = shown[index].Rect;
			Assert.True(rect is { X: >= 0.0, Y: >= PictureLabels.Top - 0.01 } && rect.Right <= view.Width && rect.Bottom <= view.Height, $"{rect} is outside of {view}");
			Assert.DoesNotContain(placed.Labels, other => other.Zone.Overlaps(rect));
			Assert.DoesNotContain(shown.Skip(index + 1), other => other.Rect.Overlaps(rect));

			// The line is beside the name, and never where it could be that of the next label.
			Assert.Equal(rect.Y + 7.5, shown[index].From.Y, 3);
			Assert.Equal(shown[index].IsLeft ? rect.Right : rect.X, shown[index].From.X, 3);
		}
	}

	/// <summary>One after the other, as when each input is pressed.</summary>
	/// <returns>How many there are.</returns>
	private static int AssertThoseThatComeUpCoverNothing(PictureLabels placed, (double Width, double Height) view)
	{
		var count = 0;
		for (var index = 0; index < placed.Labels.Length; index++)
		{
			var label = placed.Labels[index];
			if (label is { IsShown: true } or { HasPlace: false })
			{
				continue;
			}

			count++;
			Assert.True(label.Rect is { X: >= 0.0, Y: >= PictureLabels.Top - 0.01 } && label.Rect.Right <= view.Width && label.Rect.Bottom <= view.Height, $"{label.Rect} is outside of {view}");
			Assert.DoesNotContain(placed.Labels, other => other.Zone.Overlaps(label.Rect));
			Assert.DoesNotContain(placed.Labels.Where((_, other) => other != index), other => other.HasOwn && other.Rect.Overlaps(label.Rect));
		}

		return count;
	}

	[Theory]
	[InlineData(740.0, 250.0)]
	[InlineData(460.0, 250.0)]
	[InlineData(369.0, 420.0)]
	[InlineData(740.0, 700.0)]
	[InlineData(1220.0, 900.0)]
	[InlineData(180.0, 120.0)]
	public void FortyZones_NeverCoverAnything(double width, double height)
	{
		var random = new Random(5);
		foreach (var ratio in (double[])[0.6, 1.0, 1.78])
		{
			for (var round = 0; round < 20; round++)
			{
				var labels = Enumerable.Range(0, 40).Select(index => Label($"z{index}", random.NextDouble() * 0.95, random.NextDouble() * 0.95, 30.0 + random.NextDouble() * 200.0, index % 3 == 0)).ToArray();
				var placed = PictureLabels.Place((width, height), ratio, labels, LabelsShown.All);
				AssertNothingIsCovered(placed, (width, height));
				AssertThoseThatComeUpCoverNothing(placed, (width, height));
				Assert.DoesNotContain(placed.Labels, label => label.IsShown && label.Rect.Overlaps(placed.Picture));
				Assert.Equal(40, placed.Labels.Count(static label => label.IsShown) + placed.Hidden);

				// Those without a route are left out first.
				if (placed.Labels.Zip(labels).Any(static label => label is { First.IsShown: false, Second.IsRouted: true }))
				{
					Assert.DoesNotContain(placed.Labels.Zip(labels), static label => label is { First.IsShown: true, Second.IsRouted: false });
				}
			}
		}
	}

	[Fact]
	public void WithRoom_EveryLabelIsShown_BesideItsOwnSide_AndThePictureKeepsItsSize()
	{
		var placed = PictureLabels.Place(View, 1.0, [Label("a", 0.1, 0.2), Label("b", 0.8, 0.7)], LabelsShown.All);
		Assert.Equal(0, placed.Hidden);
		Assert.Equal(View.Height - PictureLabels.Top - 10.0, placed.Picture.Height, 3);
		Assert.True(placed.Labels[0].Rect.Right <= placed.Picture.X);
		Assert.True(placed.Labels[1].Rect.X >= placed.Picture.Right);

		// At the height of its zone, so the line is level.
		Assert.All(placed.Labels, static label => Assert.Equal(label.Zone.CenterY, label.Rect.CenterY, 3));
		Assert.All(placed.Labels, static label => Assert.Equal(label.From.Y, label.To.Y, 3));
	}

	[Fact]
	public void WithoutRoomBesideThePicture_ThePictureGetsSmaller_NotTheText()
	{
		var view = (460.0, 420.0);
		PictureLabel[] labels = [Label("a", 0.02, 0.2, 100.0), Label("b", 0.93, 0.7, 100.0)];
		var placed = PictureLabels.Place(view, 1.6, labels, LabelsShown.All);
		Assert.All(placed.Labels, static label => Assert.Equal(100.0, label.Rect.Width));
		Assert.InRange(placed.Picture.Width, 220.0, 439.0);
		AssertNothingIsCovered(placed, view);

		// While something is dragged it holds still, and the text is cut instead.
		var held = PictureLabels.Place(view, 1.6, labels, LabelsShown.All, new LabelRect(85.0, 100.0, 290.0, 181.25));
		Assert.Equal(290.0, held.Picture.Width);
		Assert.All(held.Labels, static label => Assert.True(label.Rect.Width < 100.0));
	}

	[Fact]
	public void ALongLabel_StandsBesideThePicture_NotOverItsEdge()
	{
		// The zones begin well inside, so the column would have room over the edge of the photo.
		PictureLabel[] labels = [Label("long", 0.3, 0.2, 180.0), Label("short", 0.3, 0.6, 50.0), Label("r", 0.7, 0.4)];
		var placed = PictureLabels.Place(View, 1.6, labels, LabelsShown.All);
		Assert.Equal(180.0, placed.Labels[0].Rect.Width);
		Assert.All(placed.Labels.Take(2), label => Assert.True(label.Rect.Right <= placed.Picture.X));
		Assert.True(placed.Labels[2].Rect.X >= placed.Picture.Right);
		AssertNothingIsCovered(placed, View);
	}

	[Fact]
	public void AMovedLabelWithoutARoute_IsNotShown_IfOnlyThoseWithOneAre()
	{
		PictureLabel[] labels = [Label("a", 0.1, 0.2), Pin(Label("b", 0.8, 0.7, isRouted: false), 1.1, 0.1)];
		var placed = PictureLabels.Place(View, 1.0, labels, LabelsShown.Routed);
		Assert.Equal([true, false], placed.Labels.Select(static label => label.IsShown));
		Assert.Equal(0, placed.Hidden);

		// Not even while it is pointed at.
		Assert.Equal([true, false], placed.Labels.Select(static label => label.HasPlace));
	}

	[Fact]
	public void IfOneColumnNeedsMore_ThePictureMovesOver_BeforeItGetsSmaller()
	{
		var view = (500.0, 420.0);
		PictureLabel[] labels = [Label("long", 0.1, 0.2, 180.0), Label("short", 0.8, 0.6, 50.0)];
		var placed = PictureLabels.Place(view, 0.6, labels, LabelsShown.All);
		Assert.Equal(378.0, placed.Picture.Height, 3);
		Assert.Equal([180.0, 50.0], placed.Labels.Select(static label => label.Rect.Width));
		Assert.True(placed.Picture.X > view.Item1 - placed.Picture.Right);
		Assert.DoesNotContain(placed.Labels, label => label.Rect.Overlaps(placed.Picture));
	}

	[Theory]
	[InlineData(140.0, 0)]
	[InlineData(246.0, 1)]
	[InlineData(295.0, 1)]
	[InlineData(300.0, 2)]
	public void AColumnHasRoomForTheLongestNumberOfAButton_OrThereAreFewer(double width, int columns)
	{
		var least = PictureLabels.WidthFor("Button 128");
		PictureLabel[] labels = [Label("a", 0.1, 0.3, 120.0), Label("b", 0.85, 0.3, 120.0)];
		var placed = PictureLabels.Place((width, 247.0), 4.0 / 3.0, labels, LabelsShown.All);
		Assert.Equal(columns, placed.Labels.Where(static label => label.IsShown).Select(static label => label.IsLeft).Distinct().Count());
		Assert.Equal(columns == 0 ? 2 : 0, placed.Hidden);
		Assert.All(placed.Labels.Where(static label => label.IsShown), label => Assert.InRange(label.Rect.Width, least, 120.0));
	}

	[Fact]
	public void WithLabelsOnOneSide_ThePictureIsAtTheEdgeOfTheOther()
	{
		// The size of a part with two pictures at 960, and the width of "Button 50 +1" with its symbol.
		var placed = PictureLabels.Place((210.0, 221.0), 4.0 / 3.0, [Label("a", 0.8, 0.3, 200.0)], LabelsShown.All);
		Assert.Equal(PictureLabels.Margin, placed.Picture.X, 3);
		Assert.InRange(Assert.Single(placed.Labels).Rect.Width, PictureLabels.WidthFor("Button 50 +1") + PictureLabels.SignWidth, 200.0);
	}

	[Fact]
	public void ALabelAlone_GetsTheSideThatHasTheRoom()
	{
		for (var x = 0.0; x < 0.95; x += 0.01)
		{
			var placed = PictureLabels.Place((246.0, 420.0), 4.0 / 3.0, [Label("a", x, 0.3, 125.0)], LabelsShown.All);
			Assert.InRange(Assert.Single(placed.Labels).Rect.Width, 100.0, 125.0);
		}
	}

	[Theory]
	[InlineData(0.75, 0.45, false)]
	[InlineData(0.1, 0.8, false)]
	[InlineData(0.1, 0.2, true)]
	public void WithoutRoomForTwoColumns_OneHoldsAllLabels_WhereMostZonesAre(double second, double third, bool isLeft)
	{
		PictureLabel[] labels = [Label("a", 0.8, 0.2, 100.0), Label("b", second, 0.4, 100.0), Label("c", third, 0.7, 100.0)];
		var view = (Width: 240.0, Height: 220.0);
		var placed = PictureLabels.Place(view, 4.0 / 3.0, labels, LabelsShown.All);
		Assert.Equal(0, placed.Hidden);
		Assert.All(placed.Labels, label => Assert.Equal((true, isLeft), (label.IsShown, label.IsLeft)));
		AssertNothingIsCovered(placed, view);

		// While a zone is dragged to the other side, the picture and the column stay where they are.
		labels[1] = labels[1] with { Zone = labels[1].Zone with { X = 0.9 - second } };
		var held = PictureLabels.Place(view, 4.0 / 3.0, labels, LabelsShown.All, placed.Picture);
		Assert.Equal(placed.Picture, held.Picture);
		Assert.All(held.Labels, label => Assert.Equal((true, isLeft), (label.IsShown, label.IsLeft)));
	}

	[Theory]
	[InlineData(5, 0)]
	[InlineData(6, 6)]
	public void OneColumn_HoldsAllLabels_OrNoneIsShown(int count, int hidden)
	{
		var labels = Enumerable.Range(0, count).Select(index => Label($"z{index}", index % 2 == 0 ? 0.1 : 0.8, 0.1 + index * 0.12, 100.0, isRouted: index < 2)).ToArray();
		var view = (240.0, 200.0);
		var placed = PictureLabels.Place(view, 4.0 / 3.0, labels, LabelsShown.All);
		Assert.Equal((hidden, hidden == 0), (placed.Hidden, placed.Labels.Any(static label => label.IsShown)));

		// Those with a route are all that is wanted then.
		Assert.Equal((0, 2), (PictureLabels.Place(view, 4.0 / 3.0, labels, LabelsShown.Routed) is var routed ? routed.Hidden : -1, routed.Labels.Count(static label => label.IsShown)));
	}

	[Fact]
	public void InAVeryNarrowPart_NoLabelIsShown_AndThePictureKeepsItsSize()
	{
		PictureLabel[] labels = [Label("a", 0.1, 0.2), Label("b", 0.8, 0.6)];
		var placed = PictureLabels.Place((140.0, 220.0), 1.33, labels, LabelsShown.All);
		Assert.Equal((2, 120.0), (placed.Hidden, placed.Picture.Width));

		// Pointed at, each one has all of its text above or below the picture.
		Assert.All(placed.Labels, label =>
		{
			Assert.Equal(labels[0].Width, label.Rect.Width);
			Assert.InRange(label.Rect.X, PictureLabels.Margin, 140.0 - PictureLabels.Margin - label.Rect.Width);
			Assert.InRange(label.Rect.Y, PictureLabels.Top, 220.0 - PictureLabels.Margin - label.Rect.Height);
			Assert.False(label.Rect.Overlaps(placed.Picture));
		});
	}

	[Theory]
	[InlineData(165.0, 90.0)]
	[InlineData(150.0, 76.0)]
	public void InAVeryNarrowPart_ThePictureMakesRoomForOneLabel_AndNoLineRunsThroughAnotherZone(double height, double picture)
	{
		// The third is right below the second, and the label of each has room above the picture only.
		PictureLabel[] labels = [Label("a", 0.1, 0.1), Label("b", 0.3, 0.1), Label("c", 0.3, 0.45), Label("d", 0.8, 0.1)];
		var placed = PictureLabels.Place((140.0, height), 4.0 / 3.0, labels, LabelsShown.All);
		Assert.Equal((4, picture), (placed.Hidden, placed.Picture.Height));
		Assert.All(placed.Labels, label =>
		{
			Assert.False(label.Rect.Overlaps(placed.Picture));
			Assert.InRange(label.Rect.Y, PictureLabels.Top, height - PictureLabels.Margin - label.Rect.Height);
			Assert.DoesNotContain(placed.Labels, other => other != label && Runs(label, other.Zone));
		});
	}

	[Theory]
	[InlineData(0.1)]
	[InlineData(0.45)]
	public void InARowOfZones_NoLineRunsThroughAnotherOne(double y)
	{
		var labels = Enumerable.Range(0, 8).Select(index => Label($"z{index}", 0.1 + index * 0.1, y)).ToArray();
		var placed = PictureLabels.Place(View, 1.3, labels, LabelsShown.All);
		Assert.Equal(0, placed.Hidden);
		AssertNothingIsCovered(placed, View);
		Assert.All(placed.Labels, label => Assert.DoesNotContain(placed.Labels, other => other != label && Runs(label, other.Zone)));

		// The outermost one has the straight line, or the one that is nearest to it.
		Assert.Equal(placed.Labels.Where(static label => label.IsLeft).Min(static label => label.Rect.Y), placed.Labels[0].Rect.Y);
	}

	[Fact]
	public void ANewLabel_StandsBesideTheLineOfAMovedOne()
	{
		// The moved one is further out than the column, so its line runs through where the other one would be.
		PictureLabel[] labels = [Pin(Label("moved", 0.8, 0.5), 1.45, 0.5), Label("new", 0.8, 0.52)];
		var placed = PictureLabels.Place(View, 1.0, labels, LabelsShown.All);
		Assert.True(placed.Labels[0].Rect.X > placed.Labels[1].Rect.Right);
		Assert.False(Runs(placed.Labels[0], placed.Labels[1].Rect));
	}

	/// <summary>Whether the line of a label runs through a zone, looked at in small steps.</summary>
	private static bool Runs(PlacedLabel label, LabelRect zone) => Enumerable.Range(0, 1001).Select(static step => step / 1000.0).Any(part =>
		label.From.X + (label.To.X - label.From.X) * part is var x && label.From.Y + (label.To.Y - label.From.Y) * part is var y
		&& x > zone.X + 0.01 && x < zone.Right - 0.01 && y > zone.Y + 0.01 && y < zone.Bottom - 0.01);

	[Fact]
	public void InAVeryNarrowAndLowPart_ALabelPointedAtCoversNoZone()
	{
		PictureLabel[] labels = [Label("a", 0.1, 0.1), Label("b", 0.8, 0.1), Label("c", 0.3, 0.45)];
		var placed = PictureLabels.Place((140.0, 165.0), 1.33, labels, LabelsShown.All);
		Assert.Equal(3, placed.Hidden);
		Assert.All(placed.Labels, label => Assert.DoesNotContain(placed.Labels, other => other.Zone.Overlaps(label.Rect)));
	}

	[Fact]
	public void InAVeryNarrowPart_ALabelMovedByHandIsStillShown()
	{
		PictureLabel[] labels = [Pin(Label("a", 0.1, 0.2, 180.0), 0.1, 0.5), Label("b", 0.8, 0.6), Label("c", 0.1, 0.6)];
		var placed = PictureLabels.Place((140.0, 220.0), 1.33, labels, LabelsShown.All);
		Assert.Equal((2, 120.0), (placed.Hidden, placed.Picture.Width));
		Assert.Equal((true, 128.0), (placed.Labels[0].IsShown, placed.Labels[0].Rect.Width));
		Assert.DoesNotContain(placed.Labels.Skip(1), static label => label.IsShown);
	}

	[Fact]
	public void ALine_IsOnThePictureFromItsEdgeOn()
	{
		PictureLabel[] labels = [Label("beside", 0.1, 0.2), Pin(Label("on", 0.8, 0.7), 0.3, 0.3)];
		var placed = PictureLabels.Place(View, 1.0, labels, LabelsShown.All);
		Assert.Equal(placed.Picture.X, placed.Labels[0].Edge.X, 3);
		Assert.InRange(placed.Labels[0].Edge.Y, placed.Picture.Y, placed.Picture.Bottom);
		Assert.Equal(placed.Labels[1].From, placed.Labels[1].Edge);
	}

	/// <summary>The line of a zone at the left, whose label is on the right, over another zone in the middle.</summary>
	private static PlacedLabel Passing(PictureZone other, double x = 0.2)
	{
		PictureLabel[] labels = [Pin(Label("line", x, 0.5, size: 0.1), 1.2, 0.5 + 0.05 - 7.5 / 378.0), Label("other", 0.0, 0.0) with { Zone = other }];
		return PictureLabels.Place(View, 1.0, labels, LabelsShown.All).Labels[0];
	}

	private static double[] Shares(PlacedLabel line) => [..line.Pieces.SelectMany(static piece => (double[])[piece.From.X, piece.To.X]).Select(x => Math.Round((x - line.Zone.X) / (line.Zone.Width / 0.1), 2))];

	[Fact]
	public void ALine_IsNotDrawnWhereItPassesAnotherZone()
	{
		var middle = new PictureZone { Id = "other", X = 0.5, Y = 0.45, Width = 0.2, Height = 0.2 };

		// From the edge of the picture to the zone, and from its other side to the end. The border has a dark line around it.
		Assert.Equal([0.8, 0.5, 0.3, 0.1], Shares(Passing(middle)));
		Assert.Equal([0.8, 0.5, 0.3, 0.1], Shares(Passing(middle with { Shape = PictureZoneShape.Ellipse })));

		// Beside it, and near the top of a round one, which is narrower there.
		Assert.Equal([0.8, 0.1], Shares(Passing(middle with { Y = 0.7 })));
		Assert.Equal([0.8, 0.45, 0.35, 0.1], Shares(Passing(middle with { Y = 0.54, Shape = PictureZoneShape.Ellipse })));
	}

	[Fact]
	public void ALine_IsNotDrawnWhereItPassesAnotherLabel()
	{
		// Both were put to the right of the picture by hand, one behind the other.
		PictureLabel[] labels = [Pin(Label("far", 0.8, 0.5, size: 0.05), 1.6, 0.5), Pin(Label("near", 0.8, 0.1, size: 0.05), 1.1, 0.5)];
		var placed = PictureLabels.Place(View, 1.0, labels, LabelsShown.All).Labels;
		var text = placed[1].Rect;
		foreach (var (from, to) in (((double X, double Y) From, (double X, double Y) To)[])[..placed[0].Outside, ..placed[0].Pieces])
		{
			for (var part = 0.0; part <= 1.0; part += 0.02)
			{
				var (x, y) = (from.X + (to.X - from.X) * part, from.Y + (to.Y - from.Y) * part);
				Assert.False(x > text.X && x < text.Right && y > text.Y && y < text.Bottom, $"{x}, {y} is on {text}");
			}
		}
	}

	[Theory]
	[InlineData(PictureZoneShape.Rectangle)]
	[InlineData(PictureZoneShape.Ellipse)]
	public void ALine_EndsWhereNoSmallerZoneIsOnTheEdge(PictureZoneShape shape)
	{
		var stick = Pin(Label("stick", 0.2, 0.2), 1.2, 0.45) with { Zone = new() { Id = "stick", X = 0.2, Y = 0.2, Width = 0.5, Height = 0.5, LabelX = 1.2, LabelY = 0.43, Shape = shape } };
		var alone = PictureLabels.Place(View, 1.0, [stick], LabelsShown.All).Labels[0];
		var labels = PictureLabels.Place(View, 1.0, [stick, Label("trigger", 0.65, 0.4, size: 0.1)], LabelsShown.All).Labels;
		var (line, trigger) = (labels[0], labels[1].Zone);
		Assert.Equal(line.Zone.Right, alone.To.X + line.Zone.X - alone.Zone.X, 0);
		Assert.True(line.To.Y > trigger.Bottom || line.To.Y < trigger.Y);
		Assert.InRange(line.To.X, line.Zone.CenterX, line.Zone.Right + 0.01);
		Assert.Equal(line.To, line.Pieces[^1].To);
	}

	[Fact]
	public void ALineIntoAZoneOnAnotherOne_IsWhole()
	{
		var line = Passing(new() { Id = "other", X = 0.1, Y = 0.3, Width = 0.5, Height = 0.5 });
		Assert.Equal([(line.Edge, line.To)], line.Pieces);
	}

	[Fact]
	public void WithoutRoomForAnyLabel_ThePictureKeepsItsSize()
	{
		var labels = Enumerable.Range(0, 5).Select(static index => Label($"z{index}", 0.1 + index * 0.2, 0.3, 150.0)).ToArray();
		var placed = PictureLabels.Place((210.0, 62.0), 1.33, labels, LabelsShown.All);
		Assert.Equal(5, placed.Hidden);
		Assert.Equal(20.0, placed.Picture.Height, 3);

		// Just as large if they are only shown when pointed at.
		Assert.Equal(placed.Picture, PictureLabels.Place((210.0, 62.0), 1.33, labels, LabelsShown.Pointed).Picture);
	}

	[Fact]
	public void AFullColumn_GivesToTheOther()
	{
		// Twelve labels at the left of one zone at the right: at most ten fit into a column of this height.
		var labels = Enumerable.Range(0, 12).Select(static index => Label($"z{index}", 0.1, index * 0.07, size: 0.04)).Append(Label("r", 0.9, 0.5)).ToArray();
		var placed = PictureLabels.Place((740.0, 370.0), 1.0, labels, LabelsShown.All);
		Assert.Equal(0, placed.Hidden);
		Assert.InRange(placed.Labels.Count(static label => label.Rect.X < 370.0), 8, 10);
		AssertNothingIsCovered(placed, (740.0, 370.0));
	}

	[Fact]
	public void LabelsWithoutARoute_AreLeftOutFirst()
	{
		var labels = Enumerable.Range(0, 20).Select(static index => Label($"z{index}", index % 2 == 0 ? 0.1 : 0.9, index * 0.045, isRouted: index % 4 < 2, size: 0.03)).ToArray();
		var placed = PictureLabels.Place((740.0, 250.0), 1.0, labels, LabelsShown.All);
		Assert.True(placed.Hidden > 0);
		Assert.All(placed.Labels.Zip(labels).Where(static label => !label.First.IsShown), static label => Assert.False(label.Second.IsRouted));
		AssertNothingIsCovered(placed, (740.0, 250.0));

		// Each one still has a place, for when its zone is pointed at.
		Assert.All(placed.Labels, static label => Assert.True(label.Rect is { Width: > 0.0, Y: >= PictureLabels.Top - 0.01 } && label.Rect.Bottom <= 250.0));
	}

	/// <summary>A label without room comes up when its zone is pointed at, selected or pressed. It must not cover one that can be read all the time.</summary>
	[Theory]
	[InlineData(740.0, 248.0)]
	[InlineData(640.0, 248.0)]
	[InlineData(490.0, 420.0)]
	[InlineData(740.0, 120.0)]
	public void ALabelThatComesUp_CoversNoOther(double width, double height)
	{
		var random = new Random(7);
		var hidden = 0;
		foreach (var shown in (LabelsShown[])[LabelsShown.All, LabelsShown.Routed])
		{
			for (var round = 0; round < 60; round++)
			{
				// Hats with a line for each direction, which fill the columns, and buttons between them.
				var labels = Enumerable.Range(0, 26).Select(index => Label($"z{index}", random.NextDouble() * 0.9, random.NextDouble() * 0.9, 60.0 + random.NextDouble() * 60.0, index % 3 == 0) with
				{
					Height = index % 4 == 0 ? 80.0 : 28.0, HasSigns = index % 4 == 0,
				}).ToArray();
				var placed = PictureLabels.Place((width, height), 1.1, labels, shown);
				AssertNothingIsCovered(placed, (width, height));
				hidden += AssertThoseThatComeUpCoverNothing(placed, (width, height));
			}
		}

		Assert.True(hidden > 100);
	}

	[Fact]
	public void WhatIsShown_IsTheUsersChoice()
	{
		PictureLabel[] labels = [Label("a", 0.1, 0.2), Label("b", 0.8, 0.7, isRouted: false)];
		Assert.Equal([(true, true), (false, false)], PictureLabels.Place(View, 1.0, labels, LabelsShown.Routed).Labels.Select(static label => (label.IsShown, label.HasPlace)));
		var pointed = PictureLabels.Place(View, 1.0, labels, LabelsShown.Pointed);
		Assert.Equal([(false, true), (false, true)], pointed.Labels.Select(static label => (label.IsShown, label.HasPlace)));
		Assert.Equal(0, pointed.Hidden);
	}

	[Fact]
	public void AMovedLabel_Stays_AndTheOthersGoAroundIt_OnTheirSides()
	{
		var labels = Enumerable.Range(0, 8).Select(static index => Label($"z{index}", index % 2 == 0 ? 0.1 : 0.85, 0.05 + index * 0.1)).ToArray();
		var before = PictureLabels.Place(View, 1.0, labels, LabelsShown.All);

		// Between two others of the left column.
		var (above, below) = (before.Labels[2].Rect, before.Labels[4].Rect);
		var (x, y) = ((above.X - before.Picture.X) / before.Picture.Width, ((above.CenterY + below.CenterY) / 2.0 - 14.0 - before.Picture.Y) / before.Picture.Height);
		labels[0] = Pin(labels[0], x, y);
		var moved = PictureLabels.Place(View, 1.0, labels, LabelsShown.All);
		Assert.Equal(above.X, moved.Labels[0].Rect.X, 3);
		Assert.Equal((above.CenterY + below.CenterY) / 2.0, moved.Labels[0].Rect.CenterY, 3);
		AssertNothingIsCovered(moved, View);
		Assert.Equal(before.Labels.Skip(1).Select(static label => label.IsLeft), moved.Labels.Skip(1).Select(static label => label.IsLeft));

		// A new zone beside it: the moved label stays, the others make room.
		var more = PictureLabels.Place(View, 1.0, [..labels, Label("new", 0.1, 0.35)], LabelsShown.All);
		Assert.Equal(moved.Labels[0].Rect, more.Labels[0].Rect);
		AssertNothingIsCovered(more, View);
	}

	/// <summary>Fifteen controls of a stick, most with a label that was put beside the picture in a large pane.</summary>
	private static PictureLabel[] PlacedByHand(int routed)
	{
		var random = new Random(3);
		return
		[
			..Enumerable.Range(0, 15).Select(index =>
			{
				var isLeft = index % 2 == 0;
				var label = Label($"z{index}", 0.2 + random.NextDouble() * 0.55, 0.05 + index * 0.06, 60.0 + random.NextDouble() * 60.0, index < routed) with { Height = index < routed ? 80.0 : 28.0, NameWidth = 55.0 };
				return index == 14 ? label : Pin(label, isLeft ? -0.1 - index % 4 * 0.05 : 0.95 + index % 4 * 0.05, 0.02 + index * 0.06);
			}),
		];
	}

	[Theory]
	[InlineData(0)]
	[InlineData(4)]
	[InlineData(9)]
	public void InALowPane_LabelsPutByHandGiveWay_ThenShrinkToTheirName_ThenGo(int routed)
	{
		var labels = PlacedByHand(routed);
		var (wasShort, wasHidden, changed) = (new bool[15], new bool[15], Enumerable.Repeat(2000.0, 15).ToArray());
		for (var height = 900.0; height >= 160.0; height -= 5.0)
		{
			var view = (800.0, height);
			var placed = PictureLabels.Place(view, 1.25, labels, LabelsShown.All);
			var shown = Enumerable.Range(0, 15).Where(index => placed.ShownOf(index) is not null).ToArray();
			foreach (var index in shown)
			{
				var rect = placed.ShownOf(index)!.Value.Rect;
				Assert.True(rect.X >= 0.0 && rect.Right <= view.Item1 && rect.Y >= PictureLabels.Top - 0.01 && rect.Bottom <= height, $"{height}: {rect}");
				Assert.DoesNotContain(shown, other => other != index && placed.ShownOf(other)!.Value.Rect.Overlaps(rect));
				Assert.DoesNotContain(Enumerable.Range(0, 15), other => other != index && placed.Labels[other].Zone.Overlaps(rect));

				// All of its text covers nothing but its name.
				if (placed.Names[index] is not null && placed.Labels[index] is { HasPlace: true } whole)
				{
					Assert.False(whole.IsShown || whole.HasOwn);
					Assert.DoesNotContain(shown, other => other != index && placed.ShownOf(other)!.Value.Rect.Overlaps(whole.Rect));
					Assert.DoesNotContain(placed.Labels, other => other.Zone.Overlaps(whole.Rect));
				}
			}

			// Those without a route give way first. One of them has all of its text only where that takes nothing from the others.
			Assert.False(labels.Index().Any(label => label.Item.IsRouted && placed.ShownOf(label.Index) is null) && labels.Index().Any(label => !label.Item.IsRouted && placed.ShownOf(label.Index) is not null));
			Assert.Equal(15 - shown.Length, placed.Hidden);
			for (var index = 0; index < 15; index++)
			{
				var (isShort, isHidden) = (placed.Names[index] is not null, placed.ShownOf(index) is null);
				if ((isShort, isHidden) != (wasShort[index], wasHidden[index]))
				{
					// Nothing comes and goes in turns while the edge is dragged.
					Assert.True((isShort || isHidden) && !wasHidden[index] || changed[index] - height > 40.0, $"{index} changed at {changed[index]} and at {height}: short {wasShort[index]}>{isShort}, hidden {wasHidden[index]}>{isHidden}");
					changed[index] = height;
				}

				(wasShort[index], wasHidden[index]) = (isShort, isHidden);
			}
		}
	}

	/// <summary>The device is the middle of the picture, from top to bottom.</summary>
	private static readonly DeviceShape _Middle = DeviceShape.Of([..Enumerable.Range(0, 32).Select(static _ => (double[])[0.2, 0.8])])!;

	private static double OnDevice(PictureLabels placed, LabelRect label) => Math.Max(Math.Min(label.Right, placed.Picture.X + placed.Picture.Width * 0.8) - Math.Max(label.X, placed.Picture.X + placed.Picture.Width * 0.2), 0.0);

	[Theory]
	[InlineData(0)]
	[InlineData(9)]
	public void Labels_KeepOffTheDevice_AtEverySize(int routed)
	{
		var labels = PlacedByHand(routed);
		for (var height = 900.0; height >= 260.0; height -= 20.0)
		{
			var placed = PictureLabels.Place((800.0, height), 1.25, labels, LabelsShown.All, device: _Middle);
			Assert.All(Enumerable.Range(0, 15), index => Assert.True(placed.ShownOf(index) is not { } shown || OnDevice(placed, shown.Rect) < 0.1, $"{height}: {index}"));
		}
	}

	[Fact]
	public void ALabelPutOntoTheDevice_StaysThere_AndNoOtherOneFollows()
	{
		PictureLabel[] labels = [Pin(Label("on", 0.3, 0.1), 0.4, 0.5), Pin(Label("beside", 0.7, 0.1), 0.85, 0.5), Pin(Label("same", 0.7, 0.3), 0.85, 0.5)];
		var placed = PictureLabels.Place((900.0, 500.0), 1.25, labels, LabelsShown.All, device: _Middle);
		Assert.Equal(placed.Picture.X + placed.Picture.Width * 0.4, placed.Labels[0].Rect.X, 0.1);
		Assert.Equal(0.0, OnDevice(placed, placed.Labels[1].Rect), 0.1);
		Assert.Equal(0.0, OnDevice(placed, placed.Labels[2].Rect), 0.1);
		AssertNothingIsCovered(placed, (900.0, 500.0));
	}

	[Fact]
	public void ALine_BeginsAtTheEdgeThatFacesItsZone()
	{
		// Right above it, right below it, and beside it.
		PictureLabel[] labels = [Pin(Label("below", 0.45, 0.6, size: 0.1), 0.45, 0.1), Pin(Label("above", 0.45, 0.3, size: 0.02), 0.44, 0.85), Pin(Label("beside", 0.1, 0.3), 0.9, 0.3)];
		var placed = PictureLabels.Place(View, 1.0, labels, LabelsShown.All).Labels;
		Assert.Equal((placed[0].Rect.CenterX, placed[0].Rect.Bottom), placed[0].From);
		Assert.Equal((placed[1].Rect.CenterX, placed[1].Rect.Y), placed[1].From);
		Assert.Equal(placed[2].Rect.X, placed[2].From.X);
	}

	[Fact]
	public void ALabelInTheWayOfALine_ChangesPlacesWithIt()
	{
		// The near one hides the line of the far one, whose zone is higher.
		PictureLabel[] labels = [Pin(Label("far", 0.7, 0.4), 1.5, 0.42), Pin(Label("near", 0.7, 0.55), 1.05, 0.42)];
		var placed = PictureLabels.Place(View, 1.0, labels, LabelsShown.All).Labels;
		Assert.All(placed, static label => Assert.Single(label.Outside));
	}

	[Fact]
	public void WithRoom_ALabelPutByHandIsWhereItWasPut_WhateverTheSizeWasBefore()
	{
		var labels = PlacedByHand(4);
		var before = PictureLabels.Place((1100.0, 900.0), 1.25, labels, LabelsShown.All);
		PictureLabels.Place((800.0, 200.0), 1.25, labels, LabelsShown.All);
		var after = PictureLabels.Place((1100.0, 900.0), 1.25, labels, LabelsShown.All);
		Assert.Equal(before.Labels.Select(static label => label.Rect), after.Labels.Select(static label => label.Rect));
		Assert.All(after.Names, static name => Assert.Null(name));
	}

	[Fact]
	public void ADraggedLabel_IsWhereThePointerHasIt_WhateverIsThere()
	{
		PictureLabel[] labels = [Pin(Label("a", 0.1, 0.2), 0.5, 0.5), Label("b", 0.5, 0.5)];
		var held = PictureLabels.Place(View, 1.0, labels, LabelsShown.All);
		Assert.False(held.Labels[0].Rect.Overlaps(held.Labels[1].Zone));
		var dragged = PictureLabels.Dragged(View, labels, 0, held.Picture);
		Assert.Equal((held.Picture.X + held.Picture.Width * 0.5, held.Picture.Y + held.Picture.Height * 0.5), (dragged.Rect.X, dragged.Rect.Y));
	}

	[Fact]
	public void LinesOfNeighbors_DoNotCross()
	{
		// The upper zone is far from the column and the lower one near to it, with a third that pushes both down.
		PictureLabel[] labels = [Label("top", 0.02, 0.0), Label("far", 0.4, 0.03), Label("near", 0.02, 0.06), Label("r", 0.9, 0.9)];
		var placed = PictureLabels.Place(View, 1.0, labels, LabelsShown.All).Labels;
		for (var first = 0; first < 3; first++)
		{
			for (var second = first + 1; second < 3; second++)
			{
				Assert.False(Cross(placed[first], placed[second]), $"{labels[first].Zone.Id} and {labels[second].Zone.Id}");
			}
		}

		static bool Cross(PlacedLabel first, PlacedLabel second) =>
			Side(first, second.From) * Side(first, second.To) < 0.0 && Side(second, first.From) * Side(second, first.To) < 0.0;

		static double Side(PlacedLabel line, (double X, double Y) point) =>
			(line.To.X - line.From.X) * (point.Y - line.From.Y) - (line.To.Y - line.From.Y) * (point.X - line.From.X);
	}

	[Fact]
	public void APictureWithoutZones_FillsItsPart()
	{
		var placed = PictureLabels.Place((740.0, 250.0), 4.0, [], LabelsShown.All);
		Assert.Equal((720.0, 180.0), (placed.Picture.Width, placed.Picture.Height));
		Assert.Empty(placed.Labels);
	}

	[Fact]
	public void ArrangeLabels_ForgetsEveryPlace_AndNothingElse()
	{
		var file = new string('a', 64) + ".webp";
		var document = new ProfileDocument { FormatVersion = 1, Id = "p", Name = "P", Devices = ImmutableSortedDictionary<string, DeviceDto>.Empty.Add("stick", new() { Name = "Stick" }) };
		document = PictureEdits.Add(document, "stick", file, "Front", 10, 10);
		var picture = PictureEdits.Of(document, "stick")[0].Id;
		document = PictureEdits.AddZone(document, "stick", picture, "z1", new() { Id = "?", Width = 0.1, Height = 0.1, Button = 1 });
		Assert.Same(document, PictureEdits.ArrangeLabels(document, "stick"));
		var moved = PictureEdits.ChangeZone(document, "stick", picture, "z1", static zone => zone with { LabelX = -0.5, LabelY = 0.5 });
		Assert.True(PictureEdits.HasMovedLabel(PictureEdits.Of(moved, "stick")));
		Assert.Equal(PictureEdits.Of(document, "stick")[0].Zones, PictureEdits.Of(PictureEdits.ArrangeLabels(moved, "stick"), "stick")[0].Zones);
	}

	[Theory]
	[InlineData(740.0, 420.0)]
	[InlineData(460.0, 250.0)]
	public void ZonesThatShareALabel_EachHaveALineFromTheirOwnText(double width, double height)
	{
		var labels = new List<PictureLabel> { Label("a", 0.1, 0.3), Label("b", 0.75, 0.8) };
		PictureZone Part(string id, double x, double y) => new() { Id = id, X = x, Y = y, Width = 0.05, Height = 0.05, Shape = PictureZoneShape.Ellipse };
		labels.Add(new() { Zone = Part("up", 0.6, 0.2), Others = [Part("right", 0.7, 0.3), Part("down", 0.6, 0.4), Part("left", 0.5, 0.3)], Width = 90.0, Height = 15.0 + 4 * PictureLabels.LineHeight, IsRouted = true });

		var placed = PictureLabels.Place((width, height), 1.3, labels, LabelsShown.All);

		Assert.Equal(3, placed.Labels.Length);
		var shared = placed.Labels[2];
		Assert.True(shared.IsShown);
		var lines = shared.Others.Prepend(shared).ToArray();
		Assert.Equal(4, lines.Length);
		Assert.DoesNotContain(lines.Concat(placed.Labels), other => other.Zone.Overlaps(shared.Rect));
		Assert.DoesNotContain(placed.Labels.Take(2), other => other.Rect.Overlaps(shared.Rect));
		for (var index = 0; index < lines.Length; index++)
		{
			Assert.Equal(shared.Rect.Y + 7.5 + PictureLabels.LineHeight * (index + 1), lines[index].From.Y, 3);
			Assert.InRange(lines[index].To.X, lines[index].Zone.X - 0.01, lines[index].Zone.Right + 0.01);
			Assert.InRange(lines[index].To.Y, lines[index].Zone.Y - 0.01, lines[index].Zone.Bottom + 0.01);
		}

		// Whichever zone has the place of the label, it is that of all.
		labels[2] = labels[2] with { Others = labels[2].Others.SetItem(1, labels[2].Others[1] with { LabelX = 1.02, LabelY = 0.1 }) };
		placed = PictureLabels.Place((740.0, 420.0), 1.3, labels, LabelsShown.All);
		Assert.Equal(placed.Picture.X + 1.02 * placed.Picture.Width, placed.Labels[2].Rect.X, 3);
	}

	[Theory]
	[InlineData("VJoy1 · Button 50 + 1 more", "VJoy1 · Button 50", " + 1 more")]
	[InlineData("VJoy1 · Button 50 + 1 mor", "Button 50", " + 1 more")]
	[InlineData("Button 50 + 1 mor", "Button 50", " +1")]
	[InlineData("Button 50 +", "Button 50", "")]
	public void WithoutRoomForAUse_TheNumberOfTheButtonStaysLongest(string room, string use, string more) =>
		Assert.Equal((use, more), PictureLabels.Fitting("VJoy1 · Button 50", 8, " + 1 more", PictureLabels.WidthFor(room)));

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void AShownLabel_HasRoomForAButtonWithANumber_BesideItsSymbol(bool hasSigns)
	{
		var least = PictureLabels.WidthFor("Button 128") + (hasSigns ? PictureLabels.SignWidth : 0.0);
		for (var width = 120.0; width < 420.0; width += 5.0)
		{
			PictureLabel[] labels = [Label("a", 0.8, 0.5) with { Width = 190.0, HasSigns = hasSigns }, Label("b", 0.1, 0.5) with { Width = 190.0, HasSigns = hasSigns }];
			Assert.DoesNotContain(PictureLabels.Place((width, 250.0), 1.3, labels, LabelsShown.All).Labels, label => label.IsShown && label.Rect.Width < least);
		}
	}

	[Theory]
	[InlineData(740.0, 420.0)]
	[InlineData(420.0, 240.0)]
	public void ZonesThatLieTogether_HaveOneLineFromTheNameToTheNearest(double width, double height)
	{
		PictureZone Part(string id, double x, double y) => new() { Id = id, X = x, Y = y, Width = 0.05, Height = 0.05 };

		// A hat on the left with its press in the middle, and one part of it far away.
		PictureLabel[] labels =
		[
			new() { Zone = Part("up", 0.2, 0.2), Others = [Part("right", 0.26, 0.26), Part("down", 0.2, 0.32), Part("left", 0.14, 0.26), Part("press", 0.2, 0.26), Part("far", 0.3, 0.8)], Width = 90.0, Height = 15.0 + 6 * PictureLabels.LineHeight, IsRouted = true },
			Label("b", 0.8, 0.5),
		];

		var shared = PictureLabels.Place((width, height), 1.3, labels, LabelsShown.All).Labels[0];

		Assert.True(shared.IsLeft);
		var lines = shared.Others.Prepend(shared).ToArray();
		var one = Assert.Single(lines, static line => line.IsLineOfSeveral && line.HasLine);
		Assert.Equal((shared.Rect.Right, shared.Rect.Y + 7.5), one.From);
		Assert.Contains(one.Zone, lines.Take(5).Select(static line => line.Zone));
		Assert.All(lines.Take(5), other => Assert.True(Length(one.From, one.To) <= Length(one.From, (Math.Clamp(one.From.X, other.Zone.X, other.Zone.Right), Math.Clamp(one.From.Y, other.Zone.Y, other.Zone.Bottom))) + 0.001));
		Assert.True(lines[5] is { HasLine: true, IsLineOfSeveral: false });
		Assert.Equal(shared.Rect.Y + 7.5 + PictureLabels.LineHeight * 6, lines[5].From.Y, 3);

		static double Length((double X, double Y) from, (double X, double Y) to) => Math.Sqrt(Math.Pow(to.X - from.X, 2.0) + Math.Pow(to.Y - from.Y, 2.0));
	}

	[Fact]
	public void TheLineOfZonesThatLieTogether_BeginsAtTheName_AlsoIfOnlyOneOfThemHasAText()
	{
		PictureZone Part(string id, double x, double y) => new() { Id = id, X = x, Y = y, Width = 0.05, Height = 0.05 };

		// On the left, right is behind left: a line from its text would seem to mean that one.
		PictureLabel[] labels = [new() { Zone = Part("up", 0.2, 0.2), Others = [Part("right", 0.26, 0.26), Part("left", 0.14, 0.26), Part("far", 0.3, 0.8)], Lines = [-1, 0, -1, -1], Width = 90.0, Height = 28.0, IsRouted = true }];

		var shared = PictureLabels.Place((740.0, 420.0), 1.3, labels, LabelsShown.All).Labels[0];

		var one = Assert.Single(shared.Others.Prepend(shared), static line => line.HasLine);
		Assert.True(one.IsLineOfSeveral);
		Assert.Equal(shared.Rect.Y + 7.5, one.From.Y);
	}

	[Theory]
	[InlineData(0.04, true)]
	[InlineData(0.06, false)]
	public void ZonesAreTogether_IfLessThanTheSizeOfOneIsBetweenThem(double gap, bool areTogether)
	{
		PictureZone Part(string id, double y, double height) => new() { Id = id, X = 0.8, Y = y, Width = 0.05, Height = height };
		PictureLabel[] labels = [new() { Zone = Part("1", 0.2, 0.05), Others = [Part("2", 0.25 + gap, 0.2)], Width = 60.0, Height = 41.0, IsRouted = true }];

		var shared = PictureLabels.Place((740.0, 420.0), 1.0, labels, LabelsShown.All).Labels[0];

		Assert.Equal(areTogether ? 1 : 2, shared.Others.Prepend(shared).Count(static line => line.HasLine));
	}

	[Fact]
	public void OtherLabels_KeepOffEveryLineOfASharedLabelThatWasMoved()
	{
		PictureZone Part(string id, double y) => new() { Id = id, X = 0.6, Y = y, Width = 0.05, Height = 0.05 };
		var labels = new List<PictureLabel>
		{
			Label("a", 0.1, 0.12), Label("b", 0.1, 0.5),
			new() { Zone = Part("up", 0.1) with { LabelX = -0.5, LabelY = 0.0 }, Others = [Part("press", 0.4), Part("down", 0.7)], Width = 80.0, Height = 15.0 + 3 * PictureLabels.LineHeight, IsRouted = true },
		};

		var placed = PictureLabels.Place((740.0, 420.0), 1.3, labels, LabelsShown.All);

		var shared = placed.Labels[2];
		foreach (var line in shared.Others.Prepend(shared))
		{
			for (var part = 0.0; part <= 1.0; part += 0.01)
			{
				var point = new LabelRect(line.From.X + (line.To.X - line.From.X) * part, line.From.Y + (line.To.Y - line.From.Y) * part, 0.0, 0.0);
				Assert.DoesNotContain(placed.Labels.Take(2), other => other.Rect.Overlaps(point));
			}
		}
	}
}
