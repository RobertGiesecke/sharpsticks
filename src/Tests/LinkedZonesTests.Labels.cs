using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Labels that the user has put together or apart.</summary>
public sealed partial class LinkedZonesTests
{
	private static ProfileDocument Merge(ProfileDocument document, string zone) => LinkedZones.MergeLabels(document, "stick", "p1", zone);
	private static ProfileDocument Apart(ProfileDocument document, string zone) => LinkedZones.SplitLabel(document, "stick", "p1", zone);
	private static string Labels(ProfileDocument document) => string.Join(' ', Zones(document).Select(static zone => zone.Label ?? "-"));
	private static (int, int) LabelsOf(ProfileDocument document, int zone) => LinkedZones.LabelsOf(Of(document), PictureEdits.Of(document, "stick")[0], Zones(document)[zone]);

	[Fact]
	public void BothSidesOfAControl_CanHaveOneLabel_AndEachZoneItsOwn()
	{
		var document = TwoSides(Castle);
		Assert.Equal((2, 5), LabelsOf(document, 0));

		// Each part is there twice, one after the other.
		var one = Merge(document, "b3");
		Assert.Equal("g[1,2,0,7,4,9,5,8,3,6]", Blocks(one));
		Assert.Equal((1, 10), LabelsOf(one, 0));
		Assert.Equal((-0.3, 0.2), Zones(one).Where(static zone => zone.LabelX is not null).Select(static zone => (zone.LabelX!.Value, zone.LabelY!.Value)).Single());
		Assert.Same(one, Merge(one, "a1"));

		var each = Apart(one, "a1");
		Assert.Equal(10, Zones(each).Select(static zone => zone.Label).Distinct().Count());
		Assert.All(Zones(each), static zone => Assert.True(zone is { Label: not null, LabelX: null, LabelY: null }));
		Assert.Equal((10, 1), LabelsOf(each, 0));
		Assert.Same(each, Apart(each, "a1"));
		Assert.Equal(Labels(one), Labels(Merge(each, "a1")));
	}

	[Fact]
	public void WhatWouldShareALabelAnyway_NeedsNoWordInTheFile()
	{
		var document = Document(Castle, Zone("z1", 16), Zone("z2", 5), Zone("z3", 18), Zone("z4", 5));

		var apart = Apart(document, "z1");
		Assert.Equal("l1 - l2 -", Labels(apart));
		Assert.Equal("- - - -", Labels(Merge(apart, "z3")));

		// Zones for the same button have their own by themselves.
		var button = Merge(document, "z2");
		Assert.Equal("- l1 - l1", Labels(button));
		Assert.Equal("g[0,2] [1,3]", Blocks(button));
		Assert.Equal("- - - -", Labels(Apart(button, "z4")));
	}

	[Fact]
	public void ALabelThatIsPutOntoAnother_LeavesTheRestAlone()
	{
		var document = Document(Castle, Zone("z1", 5) with { LabelX = 0.9, LabelY = 0.9 }, Zone("z2", 5), Zone("z3", 5), Zone("z4", 6));

		var merged = LinkedZones.MergeLabel(document, "stick", "p1", "z1", "z3", (1.2, 0.4));
		Assert.Equal("[0,2] [1] [3]", Blocks(merged));
		Assert.Equal([null, null, 1.2, null], Zones(merged).Select(static zone => zone.LabelX));

		// Another input, itself, or nothing at all.
		Assert.Same(document, LinkedZones.MergeLabel(document, "stick", "p1", "z1", "z4", (0.0, 0.0)));
		Assert.Same(merged, LinkedZones.MergeLabel(merged, "stick", "p1", "z1", "z3", (0.0, 0.0)));
		Assert.Same(document, LinkedZones.MergeLabel(document, "stick", "p1", "z1", "gone", (0.0, 0.0)));
	}

	[Fact]
	public void ALabel_StaysWithTheInput_AndGoesWithAnotherOne()
	{
		var document = Merge(Document(Castle, Zone("z1", 5), Zone("z2", 5)), "z1");
		var button = new DeviceButtonSourceDto { Device = "stick", Button = 5 };

		Assert.Equal("l1", PictureEdits.Assigned(Zones(document)[0], "stick", button).Label);
		Assert.Null(PictureEdits.Assigned(Zones(document)[0], "stick", button with { Button = 6 }).Label);
		Assert.Equal("- l1", Labels(LinkedZones.Assign(document, "stick", "p1", "z1", "g")));

		// It isn't lost on the way through a file.
		Assert.Equal("l1 l1", Labels(ProfileJson.Parse(ProfileJson.Write(document))));
	}

	[Fact]
	public void PartsOfAControl_AreStillThoseOfTheirSide_WhateverLabelsTheyHave()
	{
		// One zone for all of a side takes nothing from the other one, and no part is missing only because of its label.
		foreach (var document in (ProfileDocument[])[Merge(TwoSides(Castle), "a1"), Apart(TwoSides(Castle), "a1")])
		{
			Assert.Equal("a1:18 a2:16 b2:g a3:17 a4:22 a5:19", Buttons(LinkedZones.Join(document, "stick", "p1", "b2")));
			Assert.Empty(LinkedZones.Missing(Of(document), PictureEdits.Of(document, "stick")[0], Zones(document)[0]));
		}

		// A new zone is in the label of all, or has its own beside others that do.
		var all = LinkedZones.Remove(Merge(TwoSides(Castle), "a1"), "stick", "p1", "a1");
		Assert.Single(Zones(LinkedZones.Add(all, "stick", "p1", "a2", "right")).Select(static zone => zone.Label).Distinct());
		var each = LinkedZones.Remove(Apart(TwoSides(Castle), "a1"), "stick", "p1", "a1");
		var added = Zones(LinkedZones.Add(each, "stick", "p1", "a2", "right"));
		Assert.Single(added, zone => zone.Label == added[^1].Label);
	}
}
