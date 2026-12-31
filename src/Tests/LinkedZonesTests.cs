using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Zones of a device picture whose inputs are parts of one control.</summary>
public sealed partial class LinkedZonesTests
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
		Assert.Equal(["y", "twist", "press"], LinkedZones.Missing(Of(before), PictureEdits.Of(before, "stick")[0], Zones(before)[0]).Select(static part => part.Key).OrderDescending());

		var document = LinkedZones.Add(before, "stick", "p1", "z1", "y", "press");
		Assert.Equal([(Axis.Rx, null), (Axis.Ry, null), (null, 6)], Zones(document).Select(static zone => (zone.Axis, zone.Button)));
		Assert.Equal("g", Assert.Single(LinkedZones.Blocks(Of(document), PictureEdits.Of(document, "stick")[0])).Group);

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

		Assert.Equal(["up", "down", "left", "press"], LinkedZones.Missing(Of(document), PictureEdits.Of(document, "stick")[0], Zones(document)[0]).Select(static part => part.Key));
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

	private static readonly DeviceGroupDto Stick = new()
	{
		Kind = DeviceGroupKind.Thumbstick, Name = "Stick",
		Parts = Parts(("press", 6)).Add("x", new() { Axis = Axis.X }).Add("y", new() { Axis = Axis.Y }).Add("twist", new() { Axis = Axis.Z }),
	};

	/// <summary>A small one for a thumb, which can't be twisted.</summary>
	private static readonly DeviceGroupDto Thumb = Stick with { Name = "Thumbstick", Parts = Stick.Parts!.Remove("twist") };

	/// <summary>Round on the screen: the picture is twice as wide as high.</summary>
	private static PictureZone WholeStick(double width) => Zone("z1") with { X = 0.3, Y = 0.2, Width = width, Height = 2.0 * width, Group = "g", Shape = PictureZoneShape.Ellipse };

	/// <summary>Where the middles of the parts are in the zone for the whole stick, from -1 to 1.</summary>
	private static string Middles(PictureZone whole, ProfileDocument split) => string.Join(' ', Zones(split).Where(static zone => zone.Axis is not null || zone.Button == 6).Select(zone =>
		FormattableString.Invariant($"{zone.Axis?.ToString() ?? "press"}:{Along(zone.X + zone.Width / 2.0 - whole.X, whole.Width)},{Along(zone.Y + zone.Height / 2.0 - whole.Y, whole.Height)}")));

	private static double Along(double from, double side) => Math.Round((from / side - 0.5) * 2.0, 2) + 0.0;

	[Fact]
	public void AStick_IsSplitIntoRoundZones_WhereItsSymbolsAre_AndJoinedToTheSameZone()
	{
		var whole = WholeStick(0.14) with { LabelX = 1.2, LabelY = 0.3 };
		var split = LinkedZones.Split(Document(Thumb, whole), "stick", "p1", "z1");

		Assert.Equal("X:0,0.64 Y:-0.64,0 press:0,0", Middles(whole, split));
		var parts = Zones(split);
		Assert.Equal(("z1", 1.2), (parts[0].Id, parts[0].LabelX));
		Assert.All(parts, static zone => Assert.Equal((0.035, 0.07, PictureZoneShape.Ellipse), (Math.Round(zone.Width, 6), Math.Round(zone.Height, 6), zone.Shape)));
		Assert.DoesNotContain(true, parts.SelectMany((one, index) => parts.Skip(index + 1).Select(other => ZoneCover.Overlap(one, other))));

		var joined = Assert.Single(Zones(LinkedZones.Join(split, "stick", "p1", "z1")));
		Assert.Equal((0.3, 0.2, 0.14, 0.28), (Math.Round(joined.X, 6), Math.Round(joined.Y, 6), Math.Round(joined.Width, 6), Math.Round(joined.Height, 6)));
		Assert.Equal(("g", PictureZoneShape.Ellipse), (joined.Group, joined.Shape));
	}

	[Fact]
	public void AStickThatIsHeldAsAWhole_GetsAnArrowForEachAxis_AroundTheSameFoot()
	{
		// One that can be twisted, and is large on the picture.
		var whole = WholeStick(0.2) with { LabelX = 1.2, LabelY = 0.3 };
		var split = LinkedZones.Split(Document(Stick, whole), "stick", "p1", "z1");

		var parts = Zones(split);
		Assert.Equal([(Axis.X, AxisZoneShape.Sides), (Axis.Y, AxisZoneShape.Forward), (Axis.Z, AxisZoneShape.Twist)], parts.Where(static zone => zone.Arc is not null).Select(static zone => (zone.Axis!.Value, AxisArcs.ShapeOf(zone))).Order());
		Assert.Equal((0.4, 0.3), Assert.Single(parts.Where(static zone => zone.Arc is not null).Select(static zone => (Math.Round(zone.Arc!.X, 6), Math.Round(zone.Arc.Y, 6))).Distinct()));
		Assert.Equal((6, null, null), Assert.Single(parts, static zone => zone.Arc is null) is var press ? (press.Button, press.Tilt, press.Arc) : default);

		var joined = Assert.Single(Zones(LinkedZones.Join(split, "stick", "p1", parts[2].Id)));
		Assert.Equal((0.3, 0.2, 0.2, 0.4), (Math.Round(joined.X, 6), Math.Round(joined.Y, 6), Math.Round(joined.Width, 6), Math.Round(joined.Height, 6)));
		Assert.Equal((null, null, 1.2), (joined.Arc, joined.Tilt, joined.LabelX));
	}

	[Theory]
	[InlineData(false, 0.2, "X:Sides Y:Forward")]
	[InlineData(true, 0.05, "X:Sides Y:Forward Z:Twist")]
	[InlineData(false, 0.05, "X:Ellipse Y:Ellipse")]
	public void ALargeStick_OrOneThatCanBeTwisted_GetsArrows_ForTheAxesThatItHas(bool canTwist, double width, string expected)
	{
		var whole = WholeStick(width);
		var split = LinkedZones.Split(Document(canTwist ? Stick : Thumb, whole), "stick", "p1", "z1");
		Assert.Equal(expected, string.Join(' ', Zones(split).Where(static zone => zone.Axis is not null).Select(static zone => $"{zone.Axis}:{AxisArcs.ShapeOf(zone)}").Order(StringComparer.Ordinal)));

		// The foot stays, and the zone for all is as high as it was, or as high as the arrows need.
		var joined = Assert.Single(Zones(LinkedZones.Join(split, "stick", "p1", "z1")));
		Assert.Equal(whole.Y + whole.Height, joined.Y + joined.Height, 0.02);
		Assert.Equal(whole.X + whole.Width / 2.0, joined.X + joined.Width / 2.0, 0.02);
		Assert.Null(joined.Arc);
	}

	[Fact]
	public void ThePartsOfATiltedHat_LieOnItsSurface_AndJoinToTheSameZone()
	{
		// Turned by a quarter: what is up on the hat is at the right in the picture.
		var tilt = new ZoneTilt { Turn = 90.0 };
		var whole = Zone("z1") with { X = 0.3, Y = 0.2, Width = 0.12, Height = 0.24, Group = "g", Shape = PictureZoneShape.Ellipse, Tilt = tilt };
		var split = LinkedZones.Split(Document(Castle, whole), "stick", "p1", "z1");

		var (up, press) = (Zones(split).Single(static zone => zone.Button == 16), Zones(split).Single(static zone => zone.Button == 22));
		Assert.True(up.X > press.X + press.Width / 2.0 && Math.Abs(up.Y - press.Y) < 1e-9);
		Assert.All(Zones(split), zone => Assert.Equal(tilt, zone.Tilt));

		var joined = Assert.Single(Zones(LinkedZones.Join(split, "stick", "p1", press.Id)));
		Assert.Equal(tilt, joined.Tilt);
		Assert.InRange(Math.Abs(joined.X - whole.X) + Math.Abs(joined.Y - whole.Y), 0.0, 0.02);
	}

	[Fact]
	public void ThePartsOfAStick_CoverNoOtherZone_IfThereIsAPlace()
	{
		var whole = WholeStick(0.14);
		Assert.Equal("X:0,-0.64 Y:0.64,0 press:0,0", Middles(whole, Split(On("a", 0.0, 1.0), On("b", -1.0, 0.0), On("c", 0.8, -0.8))));

		// All places are covered: the first one. A larger zone below the stick covers none.
		Assert.Equal("X:0,0.64 Y:-0.64,0 press:0,0", Middles(whole, Split(On("a", 0.0, 1.0), On("b", 0.0, -1.0), On("c", 0.0, 0.0))));
		Assert.Equal("X:0,0.64 Y:-0.64,0 press:0,0", Middles(whole, Split(Zone("grip", 9, 0.0, 0.0, 1.0))));

		ProfileDocument Split(params PictureZone[] others) => LinkedZones.Split(Document(Thumb, [..others, whole]), "stick", "p1", "z1");

		PictureZone On(string id, double x, double y) => PartPlaces.At(whole, (x, y), 0.02, 0.04) with { Id = id, Button = 9 };
	}

	[Theory]
	[InlineData(0.14, 0.035)]
	[InlineData(0.08, 0.03)]
	[InlineData(0.04, 0.03)]
	[InlineData(0.02, 0.02)]
	public void ThePartsOfASmallStick_CanStillBeHit_AndAreInsideOfIt(double width, double expected)
	{
		var whole = WholeStick(width);
		var parts = Zones(LinkedZones.Split(Document(Thumb, whole), "stick", "p1", "z1", least: 0.03));

		Assert.All(parts, zone =>
		{
			Assert.Equal(expected, zone.Width, 6);
			var (x, y) = ((zone.X + zone.Width / 2.0 - whole.X) / whole.Width - 0.5, (zone.Y + zone.Height / 2.0 - whole.Y) / whole.Height - 0.5);
			Assert.InRange(Math.Sqrt(x * x + y * y) + zone.Width / whole.Width / 2.0, 0.0, 0.5 + 1e-6);
		});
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

	[Theory]
	[InlineData(DeviceGroupKind.Hat, 0.02)]
	[InlineData(DeviceGroupKind.Hat, 0.3)]
	[InlineData(DeviceGroupKind.Thumbstick, 0.02)]
	[InlineData(DeviceGroupKind.Thumbstick, 0.3)]
	[InlineData(DeviceGroupKind.Stages, 0.02)]
	[InlineData(DeviceGroupKind.Stages, 0.3)]
	public void AZoneThatIsAssigned_LooksAsAfterSplittingAndJoiningIt(DeviceGroupKind kind, double size)
	{
		var group = kind switch { DeviceGroupKind.Hat => Castle, DeviceGroupKind.Thumbstick => size < 0.1 ? Thumb : Stick, _ => Trigger };
		var drawn = Zone("z1", size: size) with { Height = 2.0 * size, LabelX = 1.1, LabelY = 0.2 };

		var assigned = LinkedZones.Assign(Document(group, drawn, Zone("z2", 5)), "stick", "p1", "z1", "g");

		Assert.Equal("z1:g z2:5", Buttons(assigned));
		var joined = LinkedZones.Join(LinkedZones.Split(assigned, "stick", "p1", "z1"), "stick", "p1", "z1");
		Assert.Equal(Look(Zones(assigned)[0]), Look(Zones(joined)[0]));
		Assert.Equal(kind == DeviceGroupKind.Stages ? PictureZoneShape.Rectangle : PictureZoneShape.Ellipse, Zones(assigned)[0].Shape);
		Assert.Equal(Math.Max(size, 0.065), Zones(assigned)[0].Width, 9);

		// A little is lost to the gaps between the parts.
		static object Look(PictureZone zone) => (zone.Shape, Math.Round(zone.X, 1), Math.Round(zone.Y, 1), Math.Round(zone.Width, 1), Math.Round(zone.Height, 1), zone.LabelX, zone.LabelY);
	}

	[Fact]
	public void AZoneThatAHatHadBeforeItsGroup_LooksLikeOneForAWholeControl_OnceAllDirectionsAreInIt()
	{
		var early = Zone("z1", size: 0.02) with { Hat = 1, LabelX = 1.1, LabelY = 0.2 };
		var part = Zone("z2", size: 0.02) with { Hat = 1, Direction = HatDirection.Left };
		var document = Document(Reported with { Parts = Reported.Parts!.Remove("left") }, early, part, Zone("z3", 5));

		// Not yet: without one of its directions, the hat isn't this control.
		var pressed = GroupEdits.Fill(document, "stick", "g", "press", DeviceInput.OfButton(23));
		Assert.Equal(Zones(document), Zones(pressed));

		var whole = GroupEdits.Fill(document, "stick", "g", "left", DeviceInput.OfHat(1, HatDirection.Left));
		Assert.Equal(["z2", "z3"], Zones(whole).Where(zone => Zones(document).Contains(zone)).Select(static zone => zone.Id));
		var assigned = Zones(LinkedZones.Assign(whole with { Devices = document.Devices!.SetItem("stick", Of(document)) }, "stick", "p1", "z1", "g"))[0];
		// It stays the hat's own: without the group, it stands for the hat again.
		Assert.Equal(assigned with { Group = null, Hat = 1 }, Zones(whole)[0]);
		Assert.Equal((PictureZoneShape.Ellipse, 0.065), (assigned.Shape, Math.Round(assigned.Width, 9)));

		// Whoever changes it afterwards keeps that.
		var small = PictureEdits.ChangeZone(whole, "stick", "p1", "z1", zone => zone with { Shape = PictureZoneShape.Rectangle, Width = 0.03 });
		Assert.Equal(Zones(small), Zones(GroupEdits.Fill(small, "stick", "g", "press", DeviceInput.OfButton(24))));
	}

	[Fact]
	public void AGroupThatIsNotThere_ChangesNoZone()
	{
		var document = Document(Castle, Zone("z1", 5));

		Assert.Same(document, LinkedZones.Assign(document, "stick", "p1", "z1", "gone"));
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

	private static string Blocks(ProfileDocument document) =>
		string.Join(' ', LinkedZones.Blocks(Of(document), PictureEdits.Of(document, "stick")[0]).Select(static block => $"{block.Group}[{string.Join(',', block.Zones)}]"));

	/// <summary>The device from two sides: a cross of five zones in each half, in no order.</summary>
	private static ProfileDocument TwoSides(DeviceGroupDto group, params ImmutableArray<PictureZone> more) => Document(group,
	[
		Zone("a1", 18, 0.24, 0.4, 0.03), Zone("b1", 16, 0.7, 0.32, 0.03), Zone("a2", 16, 0.2, 0.32, 0.03) with { LabelX = -0.3, LabelY = 0.2 }, Zone("b2", 22, 0.7, 0.4, 0.03), Zone("a3", 17, 0.2, 0.48, 0.03),
		Zone("b3", 19, 0.66, 0.4, 0.03), Zone("a4", 22, 0.2, 0.4, 0.03), Zone("b4", 18, 0.74, 0.4, 0.03), Zone("a5", 19, 0.16, 0.4, 0.03), Zone("b5", 17, 0.7, 0.48, 0.03), ..more,
	]);

	[Fact]
	public void AControlThatThePictureShowsTwice_HasALabelForEachSide()
	{
		Assert.Equal("g[2,0,4,8,6] g[1,7,9,5,3]", Blocks(TwoSides(Castle)));

		// A side with only some of the parts, and one with a single one, which has a label as any other zone.
		Assert.Equal("g[2,0,1] g[4,3]", Blocks(Document(Castle, Zone("a", 18, 0.1), Zone("b", 22, 0.12), Zone("c", 16, 0.1, 0.3), Zone("d", 22, 0.8), Zone("e", 18, 0.8, 0.5))));
		Assert.Equal("g[2,0] [1]", Blocks(Document(Castle, Zone("a", 18, 0.1), Zone("b", 18, 0.8), Zone("c", 16, 0.1, 0.3))));
	}

	[Fact]
	public void WhatIsDoneToOneSide_LeavesTheOtherAlone()
	{
		var document = TwoSides(Castle);

		var joined = LinkedZones.Join(document, "stick", "p1", "b2");
		Assert.Equal("a1:18 a2:16 b2:g a3:17 a4:22 a5:19", Buttons(joined));
		var whole = Zones(joined)[2];
		Assert.True(whole is { X: > 0.6, LabelX: null } && whole.X + whole.Width < 0.8);

		// The place of a label stays on its side, and only that side is asked what it lacks.
		var removed = LinkedZones.Remove(document, "stick", "p1", "a2");
		Assert.Equal("a1", Assert.Single(Zones(removed), static zone => zone.LabelX is not null).Id);
		Assert.Equal(["up"], LinkedZones.Missing(Of(removed), PictureEdits.Of(removed, "stick")[0], Zones(removed)[0]).Select(static part => part.Key));
		Assert.Empty(LinkedZones.Missing(Of(removed), PictureEdits.Of(removed, "stick")[0], Zones(removed)[1]));
		var added = Zones(LinkedZones.Add(removed, "stick", "p1", "a1", "up"));
		Assert.True(added[^1] is { Button: 16, X: < 0.4 });
		Assert.Equal(1.0, Zones(LinkedZones.FreeLabel(document, "stick", "p1", "b1")).Count(static zone => zone.LabelX is not null));
	}

	[Fact]
	public void ZonesOfOneGroup_ShareALabel_InTheOrderOfTheParts()
	{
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
		Assert.Equal(part, parts[LinkedZones.Nearest(Places(DeviceGroupKind.Hat, parts), x, y)].Key);
		Assert.Equal(1, LinkedZones.Nearest(Places(DeviceGroupKind.Stages, [GroupParts.Stage(1), GroupParts.Stage(2)]), 0.3, y));
		Assert.Equal(-1, LinkedZones.Nearest([], x, y));

		// One that is covered can not be meant.
		Assert.Equal(1, LinkedZones.Nearest([null, (1.0, 0.0)], -1.0, 0.0));
	}

	[Theory]
	[InlineData(0.1, -0.1, "press")]
	[InlineData(-0.6, 0.2, "y")]
	[InlineData(0.1, 0.8, "x")]
	[InlineData(0.2, -0.7, "twist")]
	public void OnAStick_EachPartHasASideOfTheMiddle(double x, double y, string part)
	{
		var parts = GroupParts.Of(DeviceGroupKind.Thumbstick);
		Assert.Equal(["x", "y", "twist", "press"], parts.Select(static part => part.Key));
		Assert.Equal(part, parts[LinkedZones.Nearest(Places(DeviceGroupKind.Thumbstick, parts), x, y)].Key);
	}

	private static readonly DeviceGroupDto Wheel = new() { Kind = DeviceGroupKind.Wheel, Name = "Wheel", Parts = Parts(("up", 9), ("down", 10), ("press", 11), ("pressHarder", 12)) };

	private static string SignsOf(DeviceGroupKind kind, bool isLeft, params string[] parts) => string.Join(' ', LinkedZones.Signs(kind, [..GroupParts.Of(kind).Where(part => parts.Contains(part.Key)),
		..parts.Contains("pressHarder") && kind == DeviceGroupKind.Hat ? GroupParts.Of(DeviceGroupKind.Wheel).Where(static part => part.Key == "pressHarder") : []], isLeft).Select(static at => FormattableString.Invariant($"{at.X},{at.Y}")));

	[Fact]
	public void PressAndSecondPress_AreBesideEachOther()
	{
		Assert.Equal("0,-1 0,1 -0.75,0 0.75,0", SignsOf(DeviceGroupKind.Wheel, false, "up", "down", "press", "pressHarder"));
		Assert.Equal("0,-1 0,1 0.75,0 -0.75,0", SignsOf(DeviceGroupKind.Wheel, true, "up", "down", "press", "pressHarder"));

		// Alone it is in the middle.
		Assert.Equal("0,-1 0,1 0,0", SignsOf(DeviceGroupKind.Wheel, true, "up", "down", "press"));
	}

	[Fact]
	public void InAHat_ThePressStaysInTheMiddle_AndTheSecondOneTakesACorner()
	{
		string[] cross = ["up", "right", "down", "left", "press", "pressHarder"];
		Assert.Equal("0,-1 1,0 0,1 -1,0 0,0 1,-1", SignsOf(DeviceGroupKind.Hat, false, cross));
		Assert.Equal("0,-1 1,0 0,1 -1,0 0,0 -1,-1", SignsOf(DeviceGroupKind.Hat, true, cross));

		// One that a direction has is taken, and with all of them it is between the middle and the corner.
		Assert.EndsWith(" 1,1", SignsOf(DeviceGroupKind.Hat, false, [..cross, "upRight"]));
		Assert.EndsWith(" 0.5,-0.5", SignsOf(DeviceGroupKind.Hat, false, [..cross, "upRight", "downRight", "downLeft", "upLeft"]));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void TheZonesOfAWheel_AreWhereItsSymbolsWere_AndJoinedTheyKeepTheSides(bool isLeft)
	{
		var whole = Zone("z1", size: 0.3) with { Group = "g", IsSecondPressLeft = isLeft };
		var split = LinkedZones.Split(Document(Wheel, whole), "stick", "p1", "z1");
		var zones = Zones(split).ToDictionary(static zone => zone.Button!.Value);
		Assert.All(zones.Values, static zone => Assert.False(zone.IsSecondPressLeft));
		Assert.True(zones[9].Y < zones[11].Y && zones[11].Y < zones[10].Y);
		Assert.Equal(zones[11].Y, zones[12].Y);
		Assert.Equal(isLeft, zones[12].X < zones[11].X);
		Assert.InRange(zones[11].Width / zones[9].Width, 0.4, 0.5);

		var joined = Assert.Single(Zones(LinkedZones.Join(split, "stick", "p1", "z1")));
		Assert.Equal(("g", isLeft), (joined.Group, joined.IsSecondPressLeft));
	}

	[Fact]
	public void TheSideOfTheSecondPress_IsStored()
	{
		var device = Document(Wheel, Zone("z1", size: 0.3) with { Group = "g", IsSecondPressLeft = true }, Zone("z2", size: 0.1, x: 0.1) with { Group = "g" }).Devices!["stick"]!;
		var stored = device.Ui!["pictures"]!.ToJsonString();
		Assert.Single(System.Text.RegularExpressions.Regex.Matches(stored, "\"secondPress\":\"left\""));
		Assert.Equal([true, false], DevicePictures.Of(device!)[0].Zones.Select(static zone => zone.IsSecondPressLeft));
	}

	private static ImmutableArray<(double X, double Y)?> Places(DeviceGroupKind kind, ImmutableArray<GroupPart> parts) =>
		PartPlaces.OfSigns(Zone("whole", size: 0.4) with { Shape = PictureZoneShape.Ellipse }, kind, parts, 0.02, 0.02, []);
}
