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
		var held = PictureLabels.Place(view, 1.6, labels, LabelsShown.All, new LabelRect(80.0, 100.0, 300.0, 187.5));
		Assert.Equal(300.0, held.Picture.Width);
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

		// Pointed at, it is still where it was put.
		Assert.Equal(PictureLabels.Place(View, 1.0, labels, LabelsShown.All).Labels[1].Rect, placed.Labels[1].Rect);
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

	[Fact]
	public void WhatIsShown_IsTheUsersChoice()
	{
		PictureLabel[] labels = [Label("a", 0.1, 0.2), Label("b", 0.8, 0.7, isRouted: false)];
		Assert.Equal([true, false], PictureLabels.Place(View, 1.0, labels, LabelsShown.Routed).Labels.Select(static label => label.IsShown));
		var pointed = PictureLabels.Place(View, 1.0, labels, LabelsShown.Pointed);
		Assert.Equal([false, false], pointed.Labels.Select(static label => label.IsShown));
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
}
