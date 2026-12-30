using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Inputs of a device that are one physical control: the format, the checks, and what each input is called.</summary>
public sealed class DeviceGroupTests
{
	private const string Groups =
		"""
		"hat2": { "kind": "hat", "name": "Hat 2", "showAs": "part", "parts": { "right": { "button": 12 }, "up": { "button": 11, "hat": 1, "direction": "up" }, "press": { "button": 15 } } },
		"thumb": { "kind": "thumbstick", "name": "Thumbstick", "parts": { "x": { "axis": "rx" }, "y": { "axis": "ry" }, "press": { "button": 6 } } },
		"trigger": { "kind": "stages", "name": "Trigger", "parts": { "1": { "button": 1 }, "2": { "button": 2 }, "10": { "button": 3 } } },
		"wheel": { "kind": "wheel", "name": "Wheel", "showAs": "input", "parts": { "up": { "button": 13 }, "down": { "button": 14 }, "press": { "button": 20 }, "pressHarder": { "button": 21 } } }
		""";

	private static string Profile(string device, string routes = ButtonRoute) =>
		Json(routes).Replace("\"name\": \"Right stick\",", $"\"name\": \"Right stick\", {device}{(device.Length == 0 ? string.Empty : ",")}");

	private static string WithGroups(string groups, string more = "") => Profile($"{more}\"groups\": {{ {groups} }}");

	private static DeviceDto Device(string json) => ProfileJson.Parse(json).Devices!["stick"];

	private static DeviceInput Button(int number) => DeviceInput.OfButton(number);

	[Fact]
	public void Groups_SurviveTheFile()
	{
		var first = ProfileJson.Write(ProfileJson.Parse(WithGroups(Groups)));
		var document = ProfileJson.Parse(first);
		Assert.Equal(first, ProfileJson.Write(document));

		var groups = document.Devices!["stick"].Groups!;
		Assert.Equal(["hat2", "thumb", "trigger", "wheel"], groups.Keys);
		Assert.Equal((DeviceGroupKind.Hat, "Hat 2", GroupShownAs.Part), (groups["hat2"].Kind, groups["hat2"].Name, groups["hat2"].ShowAs));
		Assert.Equal(new GroupPartDto { Button = 11, Hat = 1, Direction = HatDirection.Up }, groups["hat2"].Parts!["up"]);
		Assert.Equal(Axis.Ry, groups["thumb"].Parts!["y"].Axis);
		Assert.Null(groups["trigger"].ShowAs);
		Assert.Empty(ProfileValidator.Validate(LoadedProfile.FromDocument(document)));

		// A device file has them too.
		var file = ProfileJson.Write(new DeviceFileDocument { FormatVersion = 1, FileKind = "devices", Devices = document.Devices });
		Assert.Equal(file, ProfileJson.Write(ProfileJson.ParseDevices(file)));
		Assert.Contains("\"pressHarder\"", file);
	}

	[Theory]
	[InlineData("""{ "kind": "lever" }""")]
	[InlineData("""{ "name": "Hat 2" }""")]
	[InlineData("""{ "kind": "hat", "showAs": "both" }""")]
	[InlineData("""{ "kind": "hat", "parts": { "up": { "key": "A" } } }""")]
	public void WhatIsNoGroup_IsRefused(string group) =>
		Assert.Equal("format.json", Assert.Single(Assert.Throws<ProfileException>(() => ProfileJson.Parse(WithGroups($"\"g\": {group}"))).Problems).Code);

	[Theory]
	[InlineData("""{ "kind": "wheel", "parts": { "right": { "button": 2 } } }""", "group.part.unknown", "right")]
	[InlineData("""{ "kind": "stages", "parts": { "01": { "button": 2 } } }""", "group.part.unknown", "01")]
	[InlineData("""{ "kind": "stages", "parts": { "0": { "button": 2 } } }""", "group.part.unknown", "0")]
	[InlineData("""{ "kind": "thumbstick", "parts": { "x": { "button": 2 } } }""", "group.part.kind", "x")]
	[InlineData("""{ "kind": "thumbstick", "parts": { "press": { "axis": "x" } } }""", "group.part.kind", "press")]
	[InlineData("""{ "kind": "thumbstick", "parts": { "twist": { "button": 3 } } }""", "group.part.kind", "twist")]
	[InlineData("""{ "kind": "wheel", "parts": { "twist": { "axis": "z" } } }""", "group.part.unknown", "twist")]
	[InlineData("""{ "kind": "hat", "parts": { "up": { "hat": 1 } } }""", "group.part.kind", "up")]
	[InlineData("""{ "kind": "hat", "parts": { "up": { "direction": "up" } } }""", "group.part.kind", "up")]
	[InlineData("""{ "kind": "switch", "parts": { "down": { "button": 1 }, "up": { "button": 1 } } }""", "group.part.duplicate", "up")]
	[InlineData("""{ "kind": "hat", "parts": { "right": { "hat": 1, "direction": "up" }, "up": { "button": 4, "hat": 1, "direction": "up" } } }""", "group.part.duplicate", "up")]
	public void AWrongPart_IsAnError(string group, string code, string part)
	{
		var problem = Assert.Single(ProfileValidator.Validate(Load(WithGroups($"\"g\": {group}"))));
		Assert.Equal((ProblemSeverity.Error, code, $"devices.stick.groups.g.parts.{part}"), (problem.Severity, problem.Code, problem.Path));
	}

	[Fact]
	public void AnInputInTwoGroups_IsNamedWithBoth()
	{
		var problem = Assert.Single(ProfileValidator.Validate(Load(WithGroups(
			"""
			"a": { "kind": "stages", "name": "Trigger", "parts": { "1": { "button": 1 } } }, "b": { "kind": "wheel", "name": "Wheel", "parts": { "press": { "button": 1 } } }
			"""))));
		Assert.Equal(("group.part.duplicate", "Button 1 is already 'Trigger stage 1'. It can't be 'Wheel press' as well."), (problem.Code, problem.Message));
	}

	[Fact]
	public void AGroupOfInputsThatTheDeviceLacks_IsNoProblem()
	{
		var json = WithGroups("""
			"g": { "kind": "stages", "parts": { "1": { "button": 90 } } }, "empty": { "kind": "hat" }
			""").Replace("\"productName\": \"Stick\",", "\"productName\": \"Stick\", \"buttonCount\": 8,");
		Assert.Empty(ProfileValidator.Validate(Load(json)));
	}

	// ---- What they change, and what not ----

	[Fact]
	public void TheRoutes_AreByteForByteTheSame_AndSoIsTheScript()
	{
		var without = ProfileJson.Parse(Profile(string.Empty));
		var with = ProfileJson.Parse(WithGroups(Groups));

		Assert.Equal(Routes(without), Routes(with));
		Assert.Equal(ProfileScript.Export(LoadedProfile.FromDocument(without), null, "1.2.3").Text, ProfileScript.Export(LoadedProfile.FromDocument(with), null, "1.2.3").Text);
		Assert.Equal(1, Assert.IsType<DeviceButtonSourceDto>(((ButtonRouteDto)with.Routes!.Value[0]).Source).Button);

		// Without the group again, the whole profile is as before.
		var again = with with { Devices = with.Devices!.SetItem("stick", with.Devices["stick"] with { Groups = null }) };
		Assert.Equal(ProfileJson.Write(without), ProfileJson.Write(again));

		static string Routes(ProfileDocument document) => JsonSerializer.Serialize(JsonDocument.Parse(ProfileJson.Write(document)).RootElement.GetProperty("routes"));
	}

	[Fact]
	public void JoiningAFile_BringsTheGroups_UnlessTheFileHasTheirInputs()
	{
		var profile = ProfileJson.Parse(WithGroups(Groups));
		var file = profile.Devices!.SetItem("stick", profile.Devices["stick"] with
		{
			Groups = Device(WithGroups("""
				"mine": { "kind": "switch", "name": "Rocker", "parts": { "up": { "button": 2 } } }
				""")).Groups,
		});
		var joined = DeviceFileJoin.Join(profile, "f.json", file, DeviceFileJoin.Pair(profile.Devices, file));
		Assert.Equal(["hat2", "mine", "thumb", "wheel"], joined.Devices["stick"].Groups!.Keys);
	}

	// ---- Names ----

	[Fact]
	public void AnInput_IsCalledByItsPart_UnlessItHasAName()
	{
		var device = Device(WithGroups(Groups, """ "buttons": { "15": { "name": "Lock" } }, """));

		Assert.Equal("Hat 2 right", InputNames.Name(device, Button(12)));
		Assert.Equal("Right stick, Hat 2 right", InputNames.Place("Right stick", device, Button(12)));
		Assert.Equal("Button 12", InputNames.ReportedAs(device, Button(12)));
		Assert.False(InputNames.IsNamed(device, Button(12)));

		Assert.Equal(("Lock", "Hat 2 press"), (InputNames.Name(device, Button(15)), InputNames.Shown(device, Button(15))));
		Assert.True(InputNames.IsNamed(device, Button(15)));

		Assert.Equal("Trigger stage 10", InputNames.Name(device, Button(3)));
		Assert.Equal("Thumbstick Y", InputNames.Name(device, DeviceInput.Of(Axis.Ry)));

		// It prefers the device's word.
		Assert.Equal(("Button 21", "Button 21"), (InputNames.Name(device, Button(21)), InputNames.ReportedAs(device, Button(21))));
		Assert.Contains("Wheel press harder", InputNames.SearchWords(device, Button(21)));

		// In no group.
		Assert.Equal(("Button 40", null), (InputNames.Name(device, Button(40)), InputNames.ReportedAs(device, Button(40))));
		Assert.Equal("Slider 1", InputNames.Name(device, DeviceInput.Of(Axis.Slider1)));
	}

	[Fact]
	public void SearchWords_HaveBoth_WhicheverIsShown()
	{
		foreach (var showAs in (string[])["part", "input"])
		{
			var words = InputNames.SearchWords(Device(WithGroups(Groups.Replace("\"showAs\": \"part\"", $"\"showAs\": \"{showAs}\""))), Button(12));
			Assert.Equal(["Button 12", "Hat 2 right"], words.Order());
		}
	}

	[Fact]
	public void APartReportedTwice_IsOneNameForBoth()
	{
		var up = DeviceInput.OfHat(1, HatDirection.Up);
		var device = Device(WithGroups(Groups));

		// A reported hat names the group: the name in the group isn't used once the hat has one.
		Assert.Equal(("Hat 2 up", "Hat 2 up"), (InputNames.Name(device, Button(11)), InputNames.Name(device, up)));
		Assert.Equal(("Button 11 and Hat 1 up", "Button 11 and Hat 1 up"), (InputNames.ReportedAs(device, Button(11)), InputNames.ReportedAs(device, up)));

		device = Device(WithGroups(Groups.Replace("\"name\": \"Hat 2\", ", string.Empty)));
		Assert.Equal("Hat 1 right", InputNames.Name(device, Button(12)));

		device = Device(WithGroups(Groups, """ "hats": { "1": { "name": "Trim", "directions": { "up": { "name": "Nose down" } } } }, """));
		Assert.Equal(("Trim right", "Nose down", "Nose down"), (InputNames.Name(device, Button(12)), InputNames.Name(device, Button(11)), InputNames.Name(device, up)));

		device = Device(WithGroups(Groups, """ "buttons": { "11": { "name": "Zoom" } }, "hats": { "1": { "directions": { "up": { "name": "Nose down" } } } }, """));
		Assert.Equal(("Zoom", "Zoom", "Nose down"), (InputNames.Name(device, Button(11)), InputNames.Name(device, up), InputNames.Own(device, up)));
	}

	[Fact]
	public void NewGroups_GetANameThatIsFree()
	{
		var device = Device(WithGroups(Groups));
		Assert.Equal(["Hat 3", "Trigger 2", "Wheel 2", "Thumbstick 2", "Switch"], Enum.GetValues<DeviceGroupKind>().Select(kind => InputNames.NewName(device, kind)));

		// After the hats that the device reports.
		var identities = device.Identities!.SetItem("windows", device.Identities["windows"] with { HatCount = 4 });
		Assert.Equal("Hat 5", InputNames.NewName(new() { Identities = identities }, DeviceGroupKind.Hat));
		Assert.Equal("Hat 1", InputNames.NewName(new(), DeviceGroupKind.Hat));
	}

	[Fact]
	public void Parts_AreInTheOrderOfTheKind()
	{
		var groups = Device(WithGroups(Groups)).Groups!;
		Assert.Equal(["up", "right", "press"], GroupParts.InOrder(groups["hat2"]).Select(static part => part.Kind.Key));
		Assert.Equal(["1", "2", "10"], GroupParts.InOrder(groups["trigger"]).Select(static part => part.Kind.Key));
		Assert.Equal(["press"], GroupParts.Of(DeviceGroupKind.Switch).Where(static part => part.IsExtra).Select(static part => part.Key));
	}

	/// <summary>Without groups, the words are the ones that the page has always used.</summary>
	[Fact]
	public void WithoutGroups_TheWordsAreThoseOfTheLists()
	{
		var document = ProfileJson.Parse(Profile(
			"""
			"axes": { "slider1": { "name": "Lever" } }, "buttons": { "2": { "name": "Fire" } }, "hats": { "1": { "directions": { "up": { "name": "Look" } } }, "2": { "name": "Trim" } }
			"""));
		var device = document.Devices!["stick"];
		var names = new RouteText(document);
		object[] sources =
		[
			..Enum.GetValues<Axis>().Select(static axis => new DeviceAxisSourceDto { Device = "stick", Axis = axis }),
			new DeviceButtonSourceDto { Device = "stick", Button = 1 }, new DeviceButtonSourceDto { Device = "stick", Button = 2 },
			..Enum.GetValues<HatDirection>().SelectMany(static direction =>
				Enumerable.Range(1, 3).Select(hat => new HatSourceDto { Device = "stick", Hat = hat, Direction = direction })),
		];
		foreach (var source in sources)
		{
			var (end, input) = (names.SourceOf(source), DeviceInput.Of(source)!.Value);
			Assert.Equal((end.Name, end.Origin, end.IsNamed), (InputNames.Name(device, input), InputNames.Place("Right stick", device, input), InputNames.IsNamed(device, input)));
		}

		Assert.Null(DeviceInput.Of(new KeySourceDto { Key = NamedKey.A }));
	}

	[Fact]
	public void Problems_NameTheInputByItsPart()
	{
		var device =
			"""
			"axes": { "rx": { "neutral": { "kind": "min" } } }, "groups": { "t": { "kind": "thumbstick", "name": "Thumbstick", "parts": { "x": { "axis": "rx" }, "press": { "button": 12 } } } }
			""";
		var routes = string.Join(",", AxisRoute(source: "rx", extra: """, "scale": 0.5"""), ButtonRoute.Replace("\"button\": 1 },", "\"button\": 12 },"));
		var json = Profile(device, routes).Replace("\"productName\": \"Stick\",", "\"productName\": \"Stick\", \"buttonCount\": 8,");
		var problems = ProfileValidator.Validate(Load(json));

		Assert.Contains(problems, static problem => problem.Code == "source.base.missing" && problem.Message.StartsWith("Thumbstick X of 'Right stick' rests at", StringComparison.Ordinal));
		Assert.Contains(problems, static problem => problem.Code == "button.missing" && problem.Message.EndsWith("'Thumbstick press' is Button 12.", StringComparison.Ordinal));
	}

	[Fact]
	public void TheWordOfAnInput_LeadsBackToIt()
	{
		DeviceInput[] inputs =
		[
			..Enum.GetValues<Axis>().Select(static axis => DeviceInput.Of(axis)), Button(12),
			..Enum.GetValues<HatDirection>().Select(static direction => DeviceInput.OfHat(2, direction)),
		];
		Assert.All(inputs, static input => Assert.Equal(input, InputNames.OfWord(InputNames.Word(input))));
		Assert.All((string[])["Button", "Button x", "Hat 1", "Hat 1 press", "Hat x up", "Trigger"], static word => Assert.Null(InputNames.OfWord(word)));
	}

	[Fact]
	public void ADirectionReportedAsAButton_PointsLikeAHat()
	{
		var device = Device(WithGroups(Groups));
		Assert.Equal((HatDirection.Right, null), (InputNames.PointsTo(device, Button(12)), InputNames.PointsTo(device, Button(15))));
		Assert.Null(InputNames.PointsTo(device, Button(13)));
		Assert.Equal(HatDirection.Left, InputNames.PointsTo(null, DeviceInput.OfHat(1, HatDirection.Left)));

		// The button stands for both, except where there is none.
		Assert.Equal(Button(11), InputNames.Lead(device, DeviceInput.OfHat(1, HatDirection.Up)));
		Assert.Equal(DeviceInput.OfHat(1, HatDirection.Down), InputNames.Lead(device, DeviceInput.OfHat(1, HatDirection.Down)));
	}

	[Fact]
	public void ANewName_ReplacesTheOneThatIsSeen()
	{
		var up = new HatSourceDto { Device = "stick", Hat = 1, Direction = HatDirection.Up };
		var document = ProfileJson.Parse(WithGroups(Groups, """ "hats": { "1": { "directions": { "up": { "name": "Nose down" } } } }, """));
		var end = new RouteText(document).Source(new DeviceButtonSourceDto { Device = "stick", Button = 11 });
		Assert.Equal(("Nose down", "Right stick, Hat 2 up", true, HatDirection.Up), (end.Name, end.Origin, end.IsNamed, end.Points));

		document = end.Rename!(document, "Dive");
		Assert.Equal("Dive", new RouteText(document).Source(up).Name);
		Assert.Null(document.Devices!["stick"].Buttons?.GetValueOrDefault("11"));

		// Without a name it is called by its part again, and the next name is the button's.
		document = new RouteText(document).Source(up).Rename!(document, string.Empty);
		Assert.Null(document.Devices!["stick"].Hats);
		document = new RouteText(document).Source(up).Rename!(document, "Dive");
		Assert.Equal("Dive", document.Devices!["stick"].Buttons!["11"].Name);
	}

	// ---- Pictures ----

	[Fact]
	public void AZone_CanStandForAGroup()
	{
		var zone = new PictureZone { Id = "z1", X = 0.1, Y = 0.1, Width = 0.1, Height = 0.1, Group = "hat2" };
		Assert.True(zone.IsAssigned);
		Assert.False(zone.Without().IsAssigned);

		var picture = new DevicePicture { Id = "p1", File = new string('a', 64) + ".webp", Zones = [zone, zone with { Id = "z2", Button = 3 }] };
		var ui = DevicePictures.Write(null, [picture])!;
		var read = Assert.Single(DevicePictures.Read(ui)).Zones;

		// At most one of them.
		Assert.Equal([zone, zone with { Id = "z2", Button = 3, Group = null }], read);
		Assert.Equal(ui.ToJsonString(), DevicePictures.Write(null, DevicePictures.Read(ui))!.ToJsonString());
	}

	[Fact]
	public void AZoneOfAGroup_KeepsThePlaceOfItsLabel()
	{
		var zone = new PictureZone { Id = "z1", X = 0.1, Y = 0.1, Width = 0.1, Height = 0.1, Group = "hat2", LabelX = -0.25, LabelY = 1.1 };
		var document = ProfileJson.Parse(WithGroups(Groups));
		document = document with { Devices = document.Devices!.SetItem("stick", DevicePictures.With(document.Devices["stick"], [new() { Id = "p1", File = new string('a', 64) + ".webp", Zones = [zone] }])) };

		var read = ProfileJson.Parse(ProfileJson.Write(document));
		Assert.Equal(zone, Assert.Single(Assert.Single(DevicePictures.Of(read.Devices!["stick"])).Zones));

		// It stands for something else now, and the label stays where the user put it.
		Assert.Equal(zone with { Group = null }, zone.Without());
	}
}
