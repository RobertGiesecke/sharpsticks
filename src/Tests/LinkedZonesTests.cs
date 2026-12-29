using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Zones of a device picture whose inputs are parts of one control.</summary>
public sealed class LinkedZonesTests
{
	private static readonly string File = new string('a', 64) + ".webp";

	private static readonly DeviceGroupDto Castle = new()
	{
		Kind = DeviceGroupKind.Hat, Name = "Castle", Parts = Parts(("up", 16), ("right", 18), ("down", 17), ("left", 19), ("press", 22)),
	};

	private static readonly DeviceGroupDto Trigger = new() { Kind = DeviceGroupKind.Stages, Name = "Trigger", Parts = Parts(("1", 1), ("2", 2)) };

	/// <summary>A hat that the device reports as one, and up as a button too.</summary>
	private static readonly DeviceGroupDto Reported = new()
	{
		Kind = DeviceGroupKind.Hat,
		Parts = Parts().Add("up", new() { Button = 16, Hat = 1, Direction = HatDirection.Up }).Add("right", new() { Hat = 1, Direction = HatDirection.Right })
			.Add("down", new() { Hat = 1, Direction = HatDirection.Down }).Add("left", new() { Hat = 1, Direction = HatDirection.Left }).Add("press", new() { Button = 22 }),
	};

	private static ImmutableSortedDictionary<string, GroupPartDto> Parts(params (string Key, int Button)[] parts) =>
		parts.ToImmutableSortedDictionary(static part => part.Key, static part => new GroupPartDto { Button = part.Button });

	private static PictureZone Zone(string id, int? button = null, double x = 0.4, double y = 0.4, double size = 0.1) => new() { Id = id, X = x, Y = y, Width = size, Height = size, Button = button };

	private static ProfileDocument Document(DeviceGroupDto group, params ImmutableArray<PictureZone> zones) => new()
	{
		FormatVersion = 1, Id = "p-1", Name = "Test",
		Devices = ImmutableSortedDictionary<string, DeviceDto>.Empty.Add("stick", DevicePictures.With(
			new() { Name = "Stick", Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("g", group) },
			[new() { Id = "p1", File = File, Width = 800, Height = 400, Zones = zones }])),
	};

	private static DeviceDto Of(ProfileDocument document) => document.Devices!["stick"];
	private static ImmutableArray<PictureZone> Zones(ProfileDocument document) => PictureEdits.Of(document, "stick")[0].Zones;
	private static string Buttons(ProfileDocument document) => string.Join(' ', Zones(document).Select(static zone => $"{zone.Id}:{zone.Button?.ToString() ?? zone.Group ?? $"{zone.Hat}{zone.Direction}"}"));

	[Fact]
	public void AZone_IsAddedBesideTheOther_WhereThePartIsInTheHand()
	{
		var document = LinkedZones.Add(Document(Castle, Zone("z1", 18)), "stick", "p1", "z1", "up", "left", "press");

		Assert.Equal("z1:18 z2:16 z3:19 z4:22", Buttons(document));
		var zones = Zones(document);
		Assert.All(zones, static zone => Assert.Equal((0.1, 0.1), (Math.Round(zone.Width, 9), Math.Round(zone.Height, 9))));

		// From right: up is to the left of it and above, press to its left, left two steps to its left. As far apart in both directions: this picture is twice as wide as high.
		Assert.Equal([(0.4, 0.4), (0.2925, 0.285), (0.185, 0.4), (0.2925, 0.4)], zones.Select(static zone => (Math.Round(zone.X, 4), Math.Round(zone.Y, 4))));
	}

	[Fact]
	public void AStage_IsBelowTheOneBefore_AndLooksLikeIt()
	{
		var document = LinkedZones.Add(Document(Trigger, Zone("z1", 1) with { Shape = PictureZoneShape.Ellipse, LabelX = 1.1, LabelY = 0.2 }), "stick", "p1", "z1", "2");

		var added = Zones(document)[1];
		Assert.Equal((0.4, 0.515, PictureZoneShape.Ellipse, null), (Math.Round(added.X, 4), Math.Round(added.Y, 4), added.Shape, added.LabelX));
	}

	[Fact]
	public void TheZonesOfAThumbstick_AreForItsAxes_AndForItsPress()
	{
		var thumbstick = new DeviceGroupDto
		{
			Kind = DeviceGroupKind.Thumbstick, Name = "Thumb",
			Parts = Parts(("press", 6)).Add("x", new() { Axis = Axis.Rx }).Add("y", new() { Axis = Axis.Ry }),
		};
		var before = Document(thumbstick, Zone("z1") with { Axis = Axis.Rx });
		Assert.Equal(["y", "press"], LinkedZones.Missing(Of(before), PictureEdits.Of(before, "stick")[0], "g").Select(static part => part.Key).OrderDescending());

		var document = LinkedZones.Add(before, "stick", "p1", "z1", "y", "press");
		Assert.Equal([(Axis.Rx, null), (Axis.Ry, null), (null, 6)], Zones(document).Select(static zone => (zone.Axis, zone.Button)));
		Assert.Equal("g", Assert.Single(LinkedZones.Blocks(Of(document), Zones(document))).Group);

		var joined = LinkedZones.Join(document, "stick", "p1", "z1");
		Assert.Equal((null, "g"), (Assert.Single(Zones(joined)).Axis, Zones(joined)[0].Group));
		Assert.Equal([DeviceInput.OfButton(6), DeviceInput.Of(Axis.Rx), DeviceInput.Of(Axis.Ry)], LinkedZones.InputsOf(Of(joined), Zones(joined)[0]).OrderBy(static input => input.Axis is null ? 0 : (int)input.Axis + 1));
		Assert.Equal([Axis.Rx, Axis.Ry], Zones(LinkedZones.Split(joined, "stick", "p1", "z1")).Select(static zone => zone.Axis).OfType<Axis>().Order());
	}

	[Fact]
	public void AZoneThatHasNoRoomThere_IsBesideIt_InThePicture()
	{
		// Up would be above the picture, and what is to the right of it is taken.
		var document = LinkedZones.Add(Document(Castle, Zone("z1", 17, y: 0.0), Zone("z2", 5, x: 0.5, y: 0.0)), "stick", "p1", "z1", "up", "press", "right", "left");

		var zones = Zones(document);
		Assert.Equal(6, zones.Length);
		Assert.All(zones, static zone => Assert.True(zone is { X: >= 0.0, Y: >= 0.0 } && zone.X + zone.Width <= 1.0 && zone.Y + zone.Height <= 1.0));
		for (var one = 0; one < zones.Length; one++)
		{
			for (var other = one + 1; other < zones.Length; other++)
			{
				var (a, b) = (zones[one], zones[other]);
				Assert.False(a.X < b.X + b.Width && b.X < a.X + a.Width && a.Y < b.Y + b.Height && b.Y < a.Y + a.Height, $"{a.Id} is on {b.Id}");
			}
		}
	}

	[Fact]
	public void WhatCannotBeAdded_ChangesNothing()
	{
		var document = Document(Trigger, Zone("z1", 1), Zone("z2", 2), Zone("z3", 9), Zone("z4"));

		Assert.Same(document, LinkedZones.Add(document, "stick", "p1", "z1", "2"));
		Assert.Same(document, LinkedZones.Add(document, "stick", "p1", "z1", "3"));
		Assert.Same(document, LinkedZones.Add(document, "stick", "p1", "z3", "1"));
		Assert.Same(document, LinkedZones.Add(document, "stick", "p1", "gone", "1"));
		Assert.Same(document, LinkedZones.Join(document, "stick", "p1", "z4"));
		Assert.Same(document, LinkedZones.Split(document, "stick", "p1", "z1"));
		Assert.Same(document, LinkedZones.FreeLabel(document, "stick", "p1", "z1"));
	}

	[Fact]
	public void WhatIsMissing_IsWhatHasNoZone_AlsoWithoutAnInput()
	{
		var document = Document(Castle with { Parts = Castle.Parts!.Remove("press") }, Zone("z1", 18), Zone("z2", 5));

		Assert.Equal(["up", "down", "left", "press"], LinkedZones.Missing(Of(document), PictureEdits.Of(document, "stick")[0], "g").Select(static part => part.Key));
	}

	[Fact]
	public void OneZoneForAll_IsAroundTheOthers_AndCanBeSplitAgain()
	{
		var document = Document(Castle, Zone("z1", 5), Zone("z2", 16, 0.3, 0.2) with { LabelX = 1.2, LabelY = 0.3 }, Zone("z3", 17, 0.35, 0.6));

		var joined = LinkedZones.Join(document, "stick", "p1", "z3");
		Assert.Equal("z1:5 z3:g", Buttons(joined));
		var whole = Zones(joined)[1];
		Assert.Equal((0.3, 0.2, 0.15, 0.5), (Math.Round(whole.X, 4), Math.Round(whole.Y, 4), Math.Round(whole.Width, 4), Math.Round(whole.Height, 4)));
		Assert.Equal((PictureZoneShape.Ellipse, 1.2), (whole.Shape, whole.LabelX));

		var split = LinkedZones.Split(joined, "stick", "p1", "z3");
		Assert.Equal("z1:5 z3:16 z2:18 z4:17 z5:19 z6:22", Buttons(split));
		var parts = Zones(split);
		Assert.True(parts[1].Y < parts[5].Y && parts[3].Y > parts[5].Y && parts[4].X < parts[5].X && parts[2].X > parts[5].X);
		Assert.Equal([1.2, null], parts.Skip(1).Select(static zone => zone.LabelX).Distinct());
	}

	[Fact]
	public void ASmallZone_BecomesLargeEnoughForAllSymbols_AndStagesAreAStack()
	{
		var joined = LinkedZones.Join(Document(Trigger, Zone("z1", 1, 0.0, 0.5, 0.02)), "stick", "p1", "z1");
		var whole = Zones(joined)[0];
		Assert.Equal((0.0, 0.065, 0.13), (whole.X, Math.Round(whole.Width, 4), Math.Round(whole.Height, 4)));

		var parts = Zones(LinkedZones.Split(joined, "stick", "p1", "z1"));
		Assert.Equal([1, 2], parts.Select(static zone => zone.Button));
		Assert.Equal(parts[0].X, parts[1].X);
		Assert.True(parts[0].Y + parts[0].Height <= parts[1].Y);
	}

	[Fact]
	public void ADirectionOfAReportedHat_HasAZoneOfItsOwn_AndStaysOneInTheFile()
	{
		var document = LinkedZones.Add(Document(Reported, Zone("z1", 16)), "stick", "p1", "z1", "right", "press");
		Assert.Equal("z1:16 z2:1Right z3:22", Buttons(document));

		var json = ProfileJson.Write(document);
		Assert.Contains("\"direction\":\"right\"", json.Replace(": ", ":"));
		Assert.Equal(Buttons(document), Buttons(ProfileJson.Parse(json)));

		// Only in a group. Without one a zone is for the whole hat, as it always was.
		var right = new HatSourceDto { Device = "stick", Hat = 1, Direction = HatDirection.Right };
		Assert.Equal(HatDirection.Right, PictureEdits.Assigned(Zone("z"), "stick", right, Of(document)).Direction);
		Assert.Equal((1, null), PictureEdits.Assigned(Zone("z"), "stick", right, new()) is var free ? (free.Hat, free.Direction) : default);
	}

	[Fact]
	public void AFileWithZones_IsReadAndWrittenAsBefore()
	{
		var zones = """[{"id":"z1","shape":"ellipse","x":0.1,"y":0.2,"width":0.1,"height":0.1,"hat":2,"labelX":-0.2,"labelY":0.5},{"id":"z2","x":0.5,"y":0.5,"width":0.1,"height":0.1,"button":3},{"id":"z3","x":0.7,"y":0.5,"width":0.1,"height":0.1}]""";
		var ui = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse($$"""{"pictures":[{"id":"p1","file":"{{File}}","zones":{{zones}}}]}""")!;

		Assert.Equal(ui.ToJsonString(), DevicePictures.Write(ui, DevicePictures.Read(ui))!.ToJsonString());
	}

	[Fact]
	public void AZone_StandsForBothInputsOfItsPart_AndAWholeHatForItsButtonsToo()
	{
		var device = Of(Document(Reported));
		var up = DeviceInput.OfHat(1, HatDirection.Up);

		Assert.Equal([DeviceInput.OfButton(16), up], LinkedZones.InputsOf(device, Zone("z", 16)));
		Assert.Equal([DeviceInput.OfButton(16), up], LinkedZones.InputsOf(device, Zone("z") with { Hat = 1, Direction = HatDirection.Up }));
		Assert.Equal([DeviceInput.OfButton(5)], LinkedZones.InputsOf(device, Zone("z", 5)));
		Assert.Empty(LinkedZones.InputsOf(device, Zone("z")));
		Assert.Empty(LinkedZones.InputsOf(device, Zone("z") with { Group = "gone" }));
		Assert.Equal(8, LinkedZones.InputsOf(null, Zone("z") with { Hat = 1 }).Count());

		// The zone of a hat from before its directions were grouped is that of the group.
		var hat = Zone("z") with { Hat = 1 };
		Assert.Equal("g", LinkedZones.WholeOf(device, hat));
		Assert.Contains(DeviceInput.OfButton(22), LinkedZones.InputsOf(device, hat));
		Assert.Null(LinkedZones.WholeOf(Of(Document(Reported with { Parts = Reported.Parts!.Remove("left") })), hat));
		Assert.Null(LinkedZones.WholeOf(null, hat));
	}

	[Fact]
	public void ZonesOfOneGroup_ShareALabel_InTheOrderOfTheParts()
	{
		static string Blocks(ProfileDocument document) =>
			string.Join(' ', LinkedZones.Blocks(Of(document), Zones(document)).Select(static block => $"{block.Group}[{string.Join(',', block.Zones)}]"));

		Assert.Equal("[0] g[3,1,2] [4]", Blocks(Document(Castle, Zone("a", 5), Zone("b", 18), Zone("c", 22), Zone("d", 16), Zone("e"))));

		// One part alone has a label as any other zone, and a zone for all of them that of the group.
		Assert.Equal("[0] [1]", Blocks(Document(Castle, Zone("a", 5), Zone("b", 18))));
		Assert.Equal("g[0] [1]", Blocks(Document(Castle, Zone("a") with { Group = "g" }, Zone("b", 18))));
	}

	[Fact]
	public void TheSharedLabel_KeepsItsPlace_WhenItsZoneIsDeleted()
	{
		var document = Document(Castle, Zone("z1", 16) with { LabelX = 1.2, LabelY = 0.3 }, Zone("z2", 5), Zone("z3", 18));

		var removed = LinkedZones.Remove(document, "stick", "p1", "z1");
		Assert.Equal([null, 1.2], Zones(removed).Select(static zone => zone.LabelX));
		Assert.All(Zones(LinkedZones.FreeLabel(removed, "stick", "p1", "z3")), static zone => Assert.Null(zone.LabelX));

		// That of a zone alone goes with it.
		var alone = LinkedZones.Remove(Document(Castle, Zone("z1", 5) with { LabelX = 1.2, LabelY = 0.3 }, Zone("z3", 18)), "stick", "p1", "z1");
		Assert.Null(Assert.Single(Zones(alone)).LabelX);
	}

	[Theory]
	[InlineData(0.0, -0.9, "up")]
	[InlineData(0.6, 0.1, "right")]
	[InlineData(0.05, 0.05, "press")]
	[InlineData(-1.0, 0.2, "left")]
	public void APress_IsThatOfTheNearestSymbol(double x, double y, string part)
	{
		ImmutableArray<GroupPart> parts = [..GroupParts.InOrder(Castle).Select(static part => part.Kind)];
		Assert.Equal(part, parts[LinkedZones.Nearest(DeviceGroupKind.Hat, parts, x, y)].Key);
		Assert.Equal(1, LinkedZones.Nearest(DeviceGroupKind.Stages, [GroupParts.Stage(1), GroupParts.Stage(2)], 0.3, y));
		Assert.Equal(-1, LinkedZones.Nearest(DeviceGroupKind.Hat, [], x, y));
	}
}
