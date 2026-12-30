using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>A profile that follows the library of devices and differs in single things. All devices here are made up.</summary>
public sealed class DeviceLibraryTests
{
	private const string Product = "0000aaaa-0000-0000-0000-504944564944";
	private const string PedalProduct = "0000bbbb-0000-0000-0000-504944564944";
	private static readonly string Photo = new string('a', 64) + ".webp";
	private static readonly string Photo2 = new string('b', 64) + ".webp";
	private static readonly string Photo3 = new string('c', 64) + ".webp";

	private static readonly string Stick =
		$$"""
		{ "name": "Right stick", "identities": { "windows": { "productName": "Made up", "productGuid": "{{Product}}", "buttonCount": 32, "lastSeen": "2026-12-01T10:00:00+00:00" } },
		  "axes": { "x": { "name": "Roll" }, "z": { "name": "Twist", "neutral": { "kind": "center" } } },
		  "buttons": { "1": { "name": "Trigger" }, "12": { "name": "Zoom in" } },
		  "hats": { "1": { "name": "Trim", "directions": { "up": { "name": "Nose down" } } } },
		  "groups": { "hat2": { "kind": "hat", "name": "Hat 2", "parts": { "right": { "button": 12 }, "up": { "button": 11 } } } },
		  "ui": { "order": 1, "pictures": [ { "id": "p1", "file": "{{Photo}}", "zones": [ { "id": "z1", "x": 0.1, "y": 0.1, "width": 0.1, "height": 0.1, "button": 1 } ] }, { "id": "p2", "file": "{{Photo2}}" } ] } }
		""";

	private static readonly string Pedals = $$"""{ "name": "Pedals", "identities": { "windows": { "productName": "Made up pedals", "productGuid": "{{PedalProduct}}" } }, "axes": { "z": { "neutral": { "kind": "min" } } } }""";

	private static readonly ImmutableSortedDictionary<string, DeviceDto> Library = Devices($"\"rightStick\": {Stick}, \"pedals\": {Pedals}");

	private static ImmutableSortedDictionary<string, DeviceDto> Devices(string inside) =>
		ProfileJson.ParseDevices($$"""{ "formatVersion": 1, "fileKind": "devices", "devices": { {{inside}} } }""").Devices!;

	private static string Route(string id, string source) =>
		$$"""{ "kind": "axis", "id": "{{id}}", "layer": "main", "source": { "kind": "axis", {{source}} }, "target": { "output": "vjoy", "axis": "x" } }""";

	private static string Json(string? devices, string routes = "", string file = "\"deviceFile\": \"library.devices.json\",") =>
		$$"""
		{ "formatVersion": 1, "id": "p", {{file}} {{(devices is null ? "" : $"\"devices\": {{ {devices} }},")}}
		  "outputs": { "vjoy": { "deviceId": 1, "buttonCount": 8, "axes": ["x"] } }, "layers": [ { "id": "main" } ], "routes": [ {{routes}} ] }
		""";

	private static ProfileDocument Profile(string? devices, string routes = "") => ProfileJson.Parse(Json(devices, routes));
	private static ImmutableSortedDictionary<string, DeviceDto>? Own(string? devices) => Profile(devices).Devices;

	private static LoadedProfile Load(ProfileDocument document, ImmutableSortedDictionary<string, DeviceDto>? library = null) =>
		LoadedProfile.FromDocument(document, _ => new() { FormatVersion = 1, FileKind = "devices", Devices = library ?? Library });

	private static string Text(ImmutableSortedDictionary<string, DeviceDto>? devices) =>
		ProfileJson.Write(new DeviceFileDocument { FormatVersion = 1, FileKind = "devices", Devices = devices });

	private static string Text(ProfileDocument profile) => ProfileJson.Write(profile);
	private static string Stored(ImmutableSortedDictionary<string, DeviceDto>? own) => Text(Profile(null) with { Devices = own });

	private static ImmutableSortedDictionary<string, DeviceDto> Edited(ImmutableSortedDictionary<string, DeviceDto> devices, Func<DeviceDto, DeviceDto> change, string alias = "rightStick") =>
		devices.SetItem(alias, change(devices[alias]));

	private static DeviceDto Named(DeviceDto device, int button, string name) =>
		device with { Buttons = (device.Buttons ?? ImmutableSortedDictionary<string, NamedControlDto>.Empty).SetItem(button.ToString(), new() { Name = name }) };

	// ---- Devices that the library doesn't have ---------------------------------------------------

	[Fact]
	public void AMissingDevice_TakesItsRoutesAndNamesAlong()
	{
		var profile = Profile("""
			"old": { "name": "Mine", "buttons": { "3": { "name": "Extra" }, "4": null }, "identities": { "windows": { "productName": "Gone" } } }, "pedals": {}
			""", Route("r", "\"device\": \"old\", \"axis\": \"x\""));
		var (known, alias) = DeviceLibrary.Assign(profile, Library, "old", "rightStick", "windows", null);
		var entry = known.Devices!["rightStick"];
		Assert.Equal(("rightStick", 2, "Mine", "Extra"), (alias, known.Devices.Count, entry.Name, entry.Buttons!["3"].Name));
		Assert.Null(entry.Identities);
		Assert.Contains("\"device\": \"rightStick\"", Text(known), StringComparison.Ordinal);

		// The library may have removed something else by that number, so what the profile had removed counts no more.
		Assert.Equal(Library["rightStick"].Buttons!.Count + 1, DeviceLibrary.Whole(Library, known.Devices)["rightStick"].Buttons!.Count);

		var (other, same) = DeviceLibrary.Assign(profile, Library, "old", null, "windows", new() { ProductName = "Another" });
		Assert.Equal(("old", DeviceOrigin.Profile, "Another"), (same, other.Devices!["old"].From, other.Devices["old"].Identities!["windows"].ProductName));

		// One that is there, and one that the profile has already.
		Assert.Same(profile, DeviceLibrary.Assign(profile, Library, "pedals", "rightStick", "windows", null).Profile);
		Assert.Same(profile, DeviceLibrary.Assign(profile, Library, "old", "pedals", "windows", null).Profile);
	}

	// ---- The format ----

	private const string EveryKind =
		"""
		"pedals": { "from": "profile", "name": "My pedals" },
		"rightStick": { "name": "Mine", "identities": { "linux": null },
		  "axes": { "x": { "name": null }, "z": { "neutral": { "kind": "min" } } }, "buttons": { "1": null, "3": { "name": "Lock" } },
		  "hats": { "1": { "name": null, "directions": { "right": { "name": "Right" }, "up": null } } },
		  "groups": { "hat2": null, "t": { "kind": "stages", "parts": { "1": { "button": 1 } } } }, "ui": { "order": null, "pictures": [ { "id": "p2", "removed": true } ] } },
		"rudder": { "ignored": true },
		"throttle": {}
		""";

	[Fact]
	public void EveryKindOfEntry_SurvivesTheFile()
	{
		var document = Profile(EveryKind);
		var text = Text(document);
		Assert.Equal(text, Text(ProfileJson.Parse(text)));

		// As it was written, apart from white space.
		Assert.True(JsonNode.DeepEquals(JsonNode.Parse(Json(EveryKind)), JsonNode.Parse(text)), text);

		var stick = document.Devices!["rightStick"];
		Assert.Equal(["axes.x.name", "buttons.1", "groups.hat2", "hats.1.directions.up", "hats.1.name", "identities.linux", "ui.order", "ui.pictures.p2"], stick.Removed!.Order(StringComparer.Ordinal));
		Assert.Equal(new(), document.Devices["throttle"]);
		Assert.True(document.Devices["rudder"].Ignored);
		Assert.Equal(DeviceOrigin.Profile, document.Devices["pedals"].From);
		Assert.Empty(DevicePictures.Of(stick));
	}

	[Fact]
	public void NullsAreWrittenWhereTheSerializerWouldHaveTheValue()
	{
		var text = Text(Profile(""" "rightStick": { "ui": { "order": 2 }, "axes": { "z": { "name": null } , "x": { "name": "Roll" } }, "name": "Mine", "buttons": { "2": { "name": "b" }, "1": null } } """));
		var filled = Text(Profile(""" "rightStick": { "ui": { "order": 2 }, "axes": { "z": { "name": "Z" } , "x": { "name": "Roll" } }, "name": "Mine", "buttons": { "2": { "name": "b" }, "1": { "name": "B" } } } """));
		Assert.Equal(filled.Replace("\"Z\"", "null").Replace("{\n          \"name\": \"B\"\n        }", "null"), text);
	}

	[Theory]
	[InlineData("\"rightStick\": null", "devices.rightStick")]
	[InlineData(""" "rightStick": { "axes": null } """, "devices.rightStick.axes")]
	[InlineData(""" "rightStick": { "hats": { "1": null } } """, "devices.rightStick.hats.1")]
	[InlineData(""" "rightStick": { "groups": { "g": { "kind": "hat", "parts": { "up": null } } } } """, "devices.rightStick.groups.g.parts.up")]
	[InlineData(""" "rightStick": { "axes": { "z": { "neutral": { "kind": null } } } } """, "devices.rightStick.axes.z.neutral.kind")]
	public void NullForADeviceOrInsideOfAThing_IsRefused(string devices, string path)
	{
		var problem = Assert.Single(Assert.Throws<ProfileException>(() => Profile(devices)).Problems);
		Assert.Equal(("format.null", path), (problem.Code, problem.Path));
	}

	[Fact]
	public void WithoutALibrary_NothingCanBeRemoved()
	{
		var problem = Assert.Single(Assert.Throws<ProfileException>(() => ProfileJson.Parse(Json(""" "rightStick": { "name": "A", "groups": { "g": null } } """, file: ""))).Problems);
		Assert.Equal(("format.null", "devices.rightStick.groups.g"), (problem.Code, problem.Path));
		Assert.Equal("format.null", Assert.Single(Assert.Throws<ProfileException>(() => Devices("\"a\": null")).Problems).Code);
	}

	// ---- Merging ----

	[Fact]
	public void WithNothingOfItsOwn_TheDevicesAreThoseOfTheFile()
	{
		Assert.Same(Library, Load(Profile(null)).Devices);

		// And one without a library has all to itself, the same object too.
		var alone = ProfileJson.Parse(Json($"\"rightStick\": {Stick}", file: ""));
		Assert.Same(alone.Devices, LoadedProfile.FromDocument(alone).Devices);
	}

	[Fact]
	public void EachThing_IsTakenWholeFromTheProfileOrTheLibrary()
	{
		var devices = Load(Profile(
			$$"""
			"rightStick": { "axes": { "z": { "neutral": { "kind": "min" } } }, "buttons": { "3": { "name": "Lock" }, "12": null },
			  "groups": { "hat2": null }, "ui": { "pictures": [ { "id": "p1", "file": "{{Photo3}}" }, { "id": "p2", "removed": true } ] } },
			"pedals": {}
			""")).Devices;
		var stick = devices["rightStick"];

		Assert.Equal(("Right stick", "Twist", NeutralKind.Min), (stick.Name, stick.Axes!["z"].Name, stick.Axes["z"].Neutral!.Kind));
		Assert.Equal(["1", "3"], stick.Buttons!.Keys);
		Assert.Null(stick.Groups);
		Assert.Equal("Roll", stick.Axes["x"].Name);
		var picture = Assert.Single(DevicePictures.Of(stick));
		Assert.Equal((Photo3, 0), (picture.File, picture.Zones.Length));
		Assert.Same(Library["pedals"], devices["pedals"]);
		Assert.Null(stick.Removed);
	}

	[Fact]
	public void ADeviceOnlyInThisProfile_DoesNotReadTheLibrary_AndIgnoredOnesAreGone()
	{
		var profile = Load(Profile(""" "pedals": { "from": "profile", "name": "My pedals" }, "rightStick": { "ignored": true }, "box": { "from": "profile", "name": "Box" } """));
		Assert.Equal(["box", "pedals"], profile.Devices.Keys);
		Assert.Equal(("My pedals", null, null), (profile.Devices["pedals"].Name, profile.Devices["pedals"].Axes, profile.Devices["pedals"].From));
		Assert.Equal(("Right stick", 1), (profile.Ignored["rightStick"].Name, profile.Ignored["rightStick"].Identities!.Count));

		// Also without a library, known by its hardware.
		var alone = LoadedProfile.FromDocument(ProfileJson.Parse(Json($"\"a\": {Stick}, \"b\": {{ \"ignored\": true, \"identities\": {{ \"windows\": {{ \"productName\": \"B\" }} }} }}", file: "")));
		Assert.Equal(("a", "b"), (Assert.Single(alone.Devices.Keys), Assert.Single(alone.Ignored.Keys)));
	}

	[Fact]
	public void ARouteOfAnIgnoredDevice_SaysSo()
	{
		var problems = ProfileValidator.Validate(Load(Profile(""" "pedals": { "ignored": true } """, Route("a", "\"device\": \"pedals\", \"axis\": \"z\""))));
		Assert.Contains(problems, static problem => problem.Code == "device.unknown" && problem.Message.StartsWith("This profile ignores 'Pedals'.", StringComparison.Ordinal));
	}

	[Fact]
	public void OnlyDevicesWithAnEntry_AreInTheProfile()
	{
		// Another profile saves a device to the library. It is offered here, and not in the profile.
		var library = Library.Add("throttle", new() { Name = "Throttle" });
		var profile = Load(Profile(""" "rightStick": {}, "pedals": { "ignored": true } """), library);
		Assert.Equal(["rightStick"], profile.Devices.Keys);
		Assert.Equal(["throttle"], profile.Offered.Keys);
		Assert.Equal(["pedals"], profile.Ignored.Keys);
		Assert.Same(library["rightStick"], profile.Devices["rightStick"]);

		// From before the library: all devices of the file, whatever it has.
		var old = Load(Profile(null), library);
		Assert.Same(library, old.Devices);
		Assert.Empty(old.Offered);
		Assert.Equal(["pedals", "rightStick"], DeviceLibrary.WithEntries(Profile(null), Library).Devices!.Keys);
		Assert.Equal(["pedals", "rightStick"], DeviceLibrary.Own(Library, null, Library).Keys);
	}


	[Fact]
	public void AfterTheLastDeviceIsRemoved_TheProfileStillHasNone()
	{
		var own = DeviceLibrary.Remove(Library, DeviceLibrary.Remove(Library, null, "pedals"), "rightStick");
		var text = Stored(own);
		Assert.Equal("{}", JsonNode.Parse(text)!["devices"]!.ToJsonString());
		var profile = Load(ProfileJson.Parse(text));
		Assert.Empty(profile.Devices);
		Assert.Equal(2, profile.Offered.Count);
		Assert.Equal("{}", JsonNode.Parse(Stored(DeviceLibrary.Own(Library, own, profile.Devices)))!["devices"]!.ToJsonString());
	}

	[Fact]
	public void AnEntryThatTheLibraryHasNoDeviceFor_IsAnError_AndStays()
	{
		var document = Profile(""" "rightStick": {}, "throttle": { "buttons": { "1": { "name": "Fire" } } }, "box": {} """, Route("a", "\"device\": \"throttle\", \"axis\": \"z\""));
		var profile = Load(document);
		Assert.Equal(["rightStick"], profile.Devices.Keys);
		Assert.Equal(["box", "throttle"], profile.Missing.Keys);

		var problems = ProfileValidator.Validate(profile).Where(static problem => problem.Severity == ProblemSeverity.Error).ToList();
		Assert.Equal(["devices.box", "devices.throttle"], problems.Where(static problem => problem.Code == "device.library.missing").Select(static problem => problem.Path).Order());
		Assert.Equal("The device library of this PC has no 'throttle'.", Assert.Single(problems, static problem => problem.Code == "device.unknown").Message);

		// An edit of another device leaves it, until the user removes it or the library has it again.
		var own = DeviceLibrary.Own(Library, document.Devices, Edited(profile.Devices, static device => device with { Name = "Mine" }));
		Assert.Equal(["box", "rightStick", "throttle"], own.Keys);
		Assert.Equal("Fire", DeviceLibrary.Whole(Library.Add("throttle", new() { Name = "Throttle" }), own)["throttle"].Buttons!["1"].Name);
		Assert.Equal(["rightStick", "throttle"], DeviceLibrary.Remove(Library, own, "box")!.Keys);
		Assert.Same(own, DeviceLibrary.Save(Library, own, "box").Own);
	}

	[Fact]
	public void AsAScript_TheProfileTakesItsDevicesAlong()
	{
		var document = Profile(""" "rightStick": { "buttons": { "1": { "name": "Fire" } } }, "pedals": {} """, Route("a", "\"device\": \"rightStick\", \"axis\": \"z\""));
		var alone = document with { DeviceFile = null, Devices = Load(document).Devices };
		Assert.Equal(ProfileScript.Export(LoadedProfile.FromDocument(alone)).Text, ProfileScript.Export(Load(document)).Text);
	}
	[Fact]
	public void AGroupThatComesToTheLibraryLater_DoesNotBreakAProfileWithItsOwn()
	{
		var own = Own(""" "pedals": {}, "rightStick": { "groups": { "mine": { "kind": "stages", "name": "Mine", "parts": { "1": { "button": 11 } } } } } """);
		var whole = DeviceLibrary.Whole(Library, own);
		Assert.Equal(["mine"], whole["rightStick"].Groups!.Keys);
		Assert.DoesNotContain(ProfileValidator.Validate(Load(Profile(null) with { Devices = own })), static problem => problem.Severity == ProblemSeverity.Error);

		// The profile hasn't removed it, so nothing is written about it.
		Assert.Equal(Stored(own), Stored(DeviceLibrary.Own(Library, own, whole)));
	}

	[Fact]
	public void AGroupThatHidesOnesOfTheLibrary_NamesThem_AndDroppingItBringsThemBack()
	{
		var own = Own(
			"""
			"rightStick": { "groups": {
			  "a": { "kind": "stages", "parts": { "1": { "button": 11 } } }, "b": { "kind": "stages", "parts": { "1": { "button": 12 } } }, "c": { "kind": "stages", "parts": { "1": { "button": 1 } } } } }
			""");

		// Two groups over the same one of the library. A zone of it stands for a group that the device in effect doesn't have, which is no problem.
		var library = Edited(Library, static device => device with { Ui = (JsonObject)JsonNode.Parse($$"""{ "pictures": [ { "id": "p1", "file": "{{Photo}}", "zones": [ { "id": "z1", "x": 0.1, "y": 0.1, "width": 0.1, "height": 0.1, "group": "hat2" } ] } ] }""")! });
		var differences = DeviceLibrary.Differences(library, own);
		Assert.Equal([("groups.a", "hat2"), ("groups.b", "hat2"), ("groups.c", "")], differences.Select(static difference => (difference.Thing, string.Join(',', difference.Hides))));
		Assert.DoesNotContain(ProfileValidator.Validate(Load(Profile(null) with { Devices = own }, library)), static problem => problem.Severity == ProblemSeverity.Error);

		own = DeviceLibrary.Drop(library, own, "rightStick", "groups.a");
		Assert.Equal(["b", "c"], DeviceLibrary.Whole(library, own)["rightStick"].Groups!.Keys);
		own = DeviceLibrary.Drop(library, own, "rightStick", "groups.b");
		Assert.Equal(["c", "hat2"], DeviceLibrary.Whole(library, own)["rightStick"].Groups!.Keys);

		// Replacing the library's own group is no hiding: both values are in the line.
		Assert.Empty(Assert.Single(DeviceLibrary.Differences(library, Own(""" "rightStick": { "groups": { "hat2": { "kind": "stages", "parts": { "1": { "button": 11 } } } } } """))).Hides);
	}

	[Fact]
	public void WhenTheLibraryArrivesAtTheProfilesValue_TheProfileKeepsItsOwn_AndItIsListedThroughout()
	{
		var own = Own(""" "rightStick": { "buttons": { "1": { "name": "Fire" }, "12": null } } """);
		foreach (var name in new[] { "Trigger", "Fire", "Main gun" })
		{
			var library = Edited(Library, device => Named(device, 1, name) with { Buttons = Named(device, 1, name).Buttons!.Remove("12") });
			var whole = DeviceLibrary.Whole(library, own);
			Assert.Equal("Fire", whole["rightStick"].Buttons!["1"].Name);
			Assert.Equal([("buttons.1", name == "Fire"), ("buttons.12", true)], DeviceLibrary.Differences(library, own).Select(static difference => (difference.Thing, difference.IsSame)));

			// An edit of something else keeps it, wherever that goes.
			var edited = Edited(whole, static device => device with { Name = "Mine" });
			Assert.Equal(["buttons.1", "buttons.12", "name"], DeviceLibrary.Differences(library, DeviceLibrary.Own(library, own, edited)).Select(static difference => difference.Thing));
			Assert.Equal(Stored(own), Stored(DeviceLibrary.Change(library, own, edited).Own));
		}

		// Setting it to the library's value ends the difference, and so do dropping and saving.
		var same = Edited(Library, static device => Named(device, 1, "Fire"));
		Assert.Equal(["buttons.12"], DeviceLibrary.Differences(Library, DeviceLibrary.Own(Library, own, Edited(DeviceLibrary.Whole(Library, own), static device => Named(device, 1, "Trigger")))).Select(static difference => difference.Thing));
		Assert.Equal("buttons.12", Assert.Single(DeviceLibrary.Differences(same, DeviceLibrary.Drop(same, own, "rightStick", "buttons.1"))).Thing);
		var (saved, rest) = DeviceLibrary.Save(same, own, "rightStick", "buttons.1");
		Assert.Same(same, saved);
		Assert.Equal("buttons.12", Assert.Single(DeviceLibrary.Differences(same, rest)).Thing);
	}

	[Fact]
	public void TwoProfilesFollow_ANewNameReachesOnlyTheOneWithoutItsOwn()
	{
		var own = Own(""" "rightStick": { "buttons": { "1": { "name": "Fire" } } } """);
		var renamed = Edited(Library, static device => Named(device, 1, "Main gun"));
		Assert.Equal("Main gun", DeviceLibrary.Whole(renamed, null)["rightStick"].Buttons!["1"].Name);
		Assert.Equal("Fire", DeviceLibrary.Whole(renamed, own)["rightStick"].Buttons!["1"].Name);
	}

	// ---- Where changes go ----

	private static DeviceDto EditOfEverything(DeviceDto device) => Named(device, 1, "Fire") with
	{
		Name = "Stick",
		Identities = device.Identities!.Add("linux", new() { ProductName = "Made up on Linux" }),
		Axes = device.Axes!.SetItem("z", new() { Name = "Twist", Neutral = new() { Kind = NeutralKind.Min } }).Remove("x"),
		Hats = device.Hats!.SetItem("1", new() { Name = "Trim", Directions = ImmutableSortedDictionary<string, NamedControlDto>.Empty.Add("left", new() { Name = "Left" }) }),
		Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("t", new() { Kind = DeviceGroupKind.Stages, Parts = ImmutableSortedDictionary<string, GroupPartDto>.Empty.Add("1", new() { Button = 1 }) }),
		Ui = (JsonObject)JsonNode.Parse($$"""{ "order": 3, "pictures": [ { "id": "p3", "file": "{{Photo3}}" }, { "id": "p2", "file": "{{Photo2}}" }, { "id": "p1", "file": "{{Photo}}", "name": "Front" } ] }""")!,
	};

	[Fact]
	public void ChangesForThisProfile_LeaveTheLibrary_AndComeBackFromTheFile()
	{
		var whole = Edited(Library, EditOfEverything);
		var own = DeviceLibrary.Own(Library, null, whole);

		Assert.Equal("{}", JsonNode.Parse(Stored(own))!["devices"]!["pedals"]!.ToJsonString());
		Assert.Equal(Text(whole), Text(DeviceLibrary.Whole(Library, own)));
		var read = ProfileJson.Parse(Stored(own));
		Assert.Equal(Text(whole), Text(Load(read).Devices));

		// Nothing differs: nothing is written.
		Assert.Equal(Nothing, Stored(DeviceLibrary.Own(Library, own, Library)));
	}

	private static readonly string Nothing = Stored(Own(""" "pedals": {}, "rightStick": {} """));

	[Fact]
	public void ChangesForTheLibrary_EndTheDifferenceOfThatThing_AndLeaveTheOthers()
	{
		var own = Own(""" "rightStick": { "name": "Mine", "buttons": { "1": { "name": "Fire" }, "12": null } } """);
		var whole = Edited(DeviceLibrary.Whole(Library, own), static device => Named(device, 1, "Main gun"));

		var changed = DeviceLibrary.Change(Library, own, whole);

		Assert.Equal(("Main gun", "Zoom in", "Right stick"), (changed.Library["rightStick"].Buttons!["1"].Name, changed.Library["rightStick"].Buttons!["12"].Name, changed.Library["rightStick"].Name));
		Assert.Equal(["buttons.12", "name"], DeviceLibrary.Differences(changed.Library, changed.Own).Select(static difference => difference.Thing));
		Assert.Equal(Text(whole), Text(DeviceLibrary.Whole(changed.Library, changed.Own)));
	}

	[Fact]
	public void EverythingCanGoToTheLibrary()
	{
		var whole = Edited(Library, EditOfEverything);
		var changed = DeviceLibrary.Change(Library, null, whole);
		Assert.Equal(Nothing, Stored(changed.Own));
		Assert.Equal(Text(whole), Text(changed.Library));
	}

	[Fact]
	public void ANewOrARemovedDevice_IsAMatterOfTheProfile()
	{
		var changed = DeviceLibrary.Change(Library, null, Library.Remove("pedals").Add("box", new() { Name = "Box" }));
		Assert.Same(Library, changed.Library);
		Assert.Equal(["box", "rightStick"], changed.Own!.Keys);
		Assert.Equal(("Box", DeviceOrigin.Profile), (changed.Own["box"].Name, changed.Own["box"].From));
	}

	[Fact]
	public void WhenADeviceWasSeenLast_IsNoDifference()
	{
		var whole = Edited(Library, static device => device with { Identities = device.Identities!.SetItem("windows", device.Identities["windows"] with { LastSeen = DateTimeOffset.UnixEpoch }) });
		Assert.Equal(Nothing, Stored(DeviceLibrary.Own(Library, null, whole)));
	}

	// ---- The list of differences ----

	[Fact]
	public void Differences_HaveBothValues()
	{
		var own = Own(
			"""
			"rightStick": { "name": "Right stick", "axes": { "z": { "neutral": { "kind": "min" } } }, "buttons": { "1": { "name": "Fire" }, "3": { "name": "Lock" } }, "groups": { "hat2": null, "gone": null } },
			"pedals": { "from": "profile", "name": "Mine" }
			""");
		var differences = DeviceLibrary.Differences(Library, own);
		Assert.Equal(["axes.z.neutral", "buttons.1", "buttons.3", "groups.gone", "groups.hat2", "name"], differences.Select(static difference => difference.Thing));
		Assert.Equal(["groups.gone", "name"], differences.Where(static difference => difference.IsSame).Select(static difference => difference.Thing));
		Assert.Equal(("\"Trigger\"", "\"Fire\""), (differences[1].Library, differences[1].Own));
		Assert.Equal((null, "\"Lock\""), (differences[2].Library, differences[2].Own));
		Assert.Null(differences[4].Own);
		Assert.Empty(DeviceLibrary.Differences(Library, own, "pedals"));
		Assert.Equal(6, DeviceLibrary.Differences(Library, own, "RIGHTSTICK").Length);
	}

	[Fact]
	public void SavingADifference_ChangesTheLibrary_AndNotWhatIsInEffect()
	{
		var own = DeviceLibrary.Own(Library, null, Edited(Library, EditOfEverything));
		var whole = Text(DeviceLibrary.Whole(Library, own));
		var (library, rest) = (Library, own);
		foreach (var difference in DeviceLibrary.Differences(Library, own))
		{
			(library, rest) = DeviceLibrary.Save(library, rest, "rightStick", difference.Thing);
			Assert.Equal(whole, Text(DeviceLibrary.Whole(library, rest)));
		}

		Assert.Equal(Nothing, Stored(rest));
		Assert.Equal(whole, Text(library));

		// All at once.
		var (all, nothing) = DeviceLibrary.Save(Library, own, "rightStick");
		Assert.Equal(Nothing, Stored(nothing));
		Assert.Equal(whole, Text(all));
	}

	[Fact]
	public void Dropping_FollowsTheLibraryAgain()
	{
		var own = Own(""" "rightStick": { "name": "Mine", "groups": { "hat2": null } } """);
		own = DeviceLibrary.Drop(Library, own, "rightStick", "groups.hat2");
		Assert.Equal(("Mine", 1), (DeviceLibrary.Whole(Library, own)["rightStick"].Name, DeviceLibrary.Whole(Library, own)["rightStick"].Groups!.Count));
		Assert.Equal(new(), DeviceLibrary.Drop(Library, own, "rightStick", "name")!["rightStick"]);
		Assert.Equal(new(), DeviceLibrary.Drop(Library, own, "rightStick")!["rightStick"]);

		// One that is only in the profile has nothing to follow.
		own = Own(""" "pedals": { "from": "profile", "name": "Mine" } """);
		Assert.Same(own, DeviceLibrary.Drop(Library, own, "pedals"));
	}

	[Fact]
	public void AName_IsNeededWhileTheInputIsUsed_AndTheLibraryHasNone()
	{
		var profile = Profile(""" "rightStick": { "axes": { "x": { "name": "Mine" }, "y": { "name": "Pitch" }, "rx": { "name": "Free" } } } """,
			$"{Route("a", "\"device\": \"rightStick\", \"axis\": \"x\"")}, {Route("b", "\"device\": \"rightStick\", \"axis\": \"y\"")}");
		Assert.False(DeviceLibrary.IsNameNeeded(profile, Library, "rightStick", "axes.x.name"));
		Assert.True(DeviceLibrary.IsNameNeeded(profile, Library, "rightStick", "axes.y.name"));
		Assert.False(DeviceLibrary.IsNameNeeded(profile, Library, "rightStick", "axes.rx.name"));
		Assert.False(DeviceLibrary.IsNameNeeded(profile, Library, "rightStick", "axes.y.neutral"));
	}

	// ---- Where a device comes from ----

	[Fact]
	public void Follow_Differ_OnlyHere_FollowAgain_WhatDiffersStays_AndWhatIsMissingComes()
	{
		var own = DeviceLibrary.Own(Library, null, Edited(Library, EditOfEverything));
		var expected = Text(DeviceLibrary.Whole(Library, own));
		var differs = own!["rightStick"];
		Assert.NotNull(differs.Removed);

		own = DeviceLibrary.OnlyHere(Library, own, "rightStick");
		Assert.Equal(expected, Text(DeviceLibrary.Whole(Library, own)));
		Assert.False(DeviceLibrary.Follows(Library, own, "rightStick"));
		Assert.Equal(expected, Text(Load(ProfileJson.Parse(Stored(own))).Devices));

		// The library isn't read for it now.
		Assert.Equal("Stick", DeviceLibrary.Whole(Edited(Library, static device => device with { Name = "Other" }), own)["rightStick"].Name);

		// A copy doesn't say what was removed before. The library has it, so it is there again.
		own = DeviceLibrary.Follow(Library, own, "rightStick");
		Assert.Equal(Stored(own!.SetItem("rightStick", differs with { Removed = null })), Stored(own));

		// With a library that has changed in between, what is in effect stays and is listed.
		var renamed = Edited(Library, static device => Named(device, 12, "Look"));
		var later = DeviceLibrary.Follow(renamed, DeviceLibrary.OnlyHere(Library, null, "rightStick"), "rightStick");
		Assert.Equal(Text(Library), Text(DeviceLibrary.Whole(renamed, later)));
		Assert.Equal("buttons.12", Assert.Single(DeviceLibrary.Differences(renamed, later)).Thing);
	}

	[Fact]
	public void AnEditOfADeviceThatIsOnlyHere_StaysHere()
	{
		var own = DeviceLibrary.OnlyHere(Library, null, "rightStick");
		var changed = DeviceLibrary.Change(Library, own, Edited(DeviceLibrary.Whole(Library, own), static device => device with { Name = "Mine" }));
		Assert.Same(Library, changed.Library);
		Assert.Equal(("Mine", DeviceOrigin.Profile), (changed.Own!["rightStick"].Name, changed.Own["rightStick"].From));
	}

	[Fact]
	public void SavingADeviceThatTheLibraryLacks_MakesTheProfileFollowIt()
	{
		var own = Own(""" "box": { "from": "profile", "name": "Box" }, "other": { "from": "profile", "name": "Other" } """);
		var (library, rest) = DeviceLibrary.Save(Library, own, "box");
		(library, rest) = DeviceLibrary.Save(library, rest, "other");
		Assert.Equal((new(), new()), (rest!["box"], rest["other"]));
		Assert.Equal(("Box", "Other", null), (library["box"].Name, library["other"].Name, library["other"].From));
	}

	[Fact]
	public void RemoveAddIgnore_OnlyTouchTheProfile()
	{
		var own = DeviceLibrary.Remove(Library, null, "pedals");
		Assert.Equal(["rightStick"], DeviceLibrary.Whole(Library, own).Keys);
		own = DeviceLibrary.Ignore(Library, own, "pedals");
		Assert.Equal("""{"ignored":true}""", JsonNode.Parse(Stored(own))!["devices"]!["pedals"]!.ToJsonString());
		Assert.Equal(["pedals"], DeviceLibrary.Ignored(Library, own).Keys);

		// An edit of another device leaves that as it is.
		Assert.True(DeviceLibrary.Own(Library, own, DeviceLibrary.Whole(Library, own))!["pedals"].Ignored);

		own = DeviceLibrary.StopIgnoring(Library, own, "pedals");
		Assert.Equal(["rightStick"], own!.Keys);
		own = DeviceLibrary.Add(Library, own, "pedals");
		Assert.Equal(Nothing, Stored(own));

		// Unknown to the library.
		var hardware = Library["pedals"].Identities;
		own = DeviceLibrary.Ignore(Library, null, "rudder", hardware, "Rudder");
		Assert.Equal((2, "Rudder"), (DeviceLibrary.Whole(Library, own).Count, DeviceLibrary.Ignored(Library, own)["rudder"].Name));
		Assert.Equal(Nothing, Stored(DeviceLibrary.StopIgnoring(Library, own, "rudder")));
		Assert.Empty(DeviceLibrary.Whole(Library, DeviceLibrary.NoDevices));
	}

	// ---- Joining ----

	[Fact]
	public void Joining_NeverChangesWhatTheProfileDoes()
	{
		var alone = ProfileJson.Parse(Json(
			$$"""
			"left": { "name": "My stick", "identities": { "windows": { "productName": "Made up", "productGuid": "{{Product}}" } }, "axes": { "x": { "neutral": { "kind": "max" } } }, "buttons": { "1": { "name": "Fire" } } },
			"pedals": { "name": "Not those pedals", "identities": { "windows": { "productName": "Else", "productGuid": "0000cccc-0000-0000-0000-504944564944" } } },
			"off": { "ignored": true, "identities": { "windows": { "productName": "Off" } } }
			""", $"{Route("a", "\"device\": \"left\", \"axis\": \"z\"")}, {Route("b", "\"device\": \"pedals\", \"axis\": \"x\"")}", file: ""));

		var (joined, renamed) = DeviceLibrary.Join(alone, "library.devices.json", Library, DeviceFileJoin.Pair(alone.Devices, Library));

		Assert.Equal([("left", "rightStick"), ("pedals", "pedals2")], renamed.Select(static entry => (entry.Key, entry.Value)));
		var loaded = Load(ProfileJson.Parse(Text(joined)));
		var before = LoadedProfile.FromDocument(alone);
		Assert.Equal(["pedals2", "rightStick"], loaded.Devices.Keys);
		Assert.Equal(Text(before.Devices.Remove("pedals").Remove("left").Add("rightStick", before.Devices["left"]).Add("pedals2", before.Devices["pedals"])), Text(loaded.Devices));
		Assert.Equal(["rightStick", "pedals2"], joined.Routes!.Value.Select(static route => ((DeviceAxisSourceDto)((AxisRouteDto)route).Source).Device));
		Assert.Equal(["off"], loaded.Ignored.Keys);

		// The library's twist rests in the middle, and that of the profile nowhere in particular. Later changes there must not reach it.
		Assert.Contains("axes.z.neutral", DeviceLibrary.Differences(Library, joined.Devices).Select(static difference => difference.Thing));

		// Out again.
		var left = LoadedProfile.FromDocument(ProfileJson.Parse(Text(DeviceLibrary.Leave(joined, Library))));
		Assert.Equal((Text(loaded.Devices), "off"), (Text(left.Devices), Assert.Single(left.Ignored.Keys)));
	}

	[Fact]
	public void JoiningApart_TakesNothingFromTheLibrary_AndAttachingADevice_BringsWhatItLacks()
	{
		var hardware = $$"""{ "windows": { "productName": "Made up", "productGuid": "{{Product}}", "instanceGuid": "0000000a-0000-0000-0000-000000000001" } }""";
		var library = Devices($$"""
			"rightStick": { "name": "Right stick", "identities": {{hardware}}, "buttons": { "1": { "name": "Trigger" }, "2": { "name": "Pinky" } } },
			"pedals": {{Pedals}}
			""");
		var alone = ProfileJson.Parse(Json(
			$$"""
			"left": { "name": "My stick", "identities": {{hardware}}, "buttons": { "1": { "name": "Fire" } } },
			"pedals": { "name": "Not those pedals", "identities": { "windows": { "productName": "Else", "productGuid": "0000cccc-0000-0000-0000-504944564944" } } }
			""", $"{Route("a", "\"device\": \"left\", \"axis\": \"z\"")}, {Route("b", "\"device\": \"pedals\", \"axis\": \"x\"")}", file: ""));

		var (joined, renamed) = DeviceLibrary.JoinApart(alone, "library.devices.json", library);
		Assert.Equal([("left", "rightStick"), ("pedals", "pedals2")], renamed.Select(static entry => (entry.Key, entry.Value)));
		Assert.All(joined.Devices!.Values, static entry => Assert.Equal(DeviceOrigin.Profile, entry.From));

		Assert.Equal(("rightStick", DevicePairKind.Certain), (DeviceLibrary.Twin(library, joined.Devices, "rightStick")!.FileAlias, DeviceLibrary.Twin(library, joined.Devices, "rightStick")!.Kind));
		var followed = DeviceLibrary.Attach(joined, library, "rightStick", "rightStick");
		Assert.Same(library, followed.Library);
		Assert.Equal(("My stick", "Fire", "Pinky"), DeviceLibrary.Whole(library, followed.Profile.Devices)["rightStick"] is var stick ? (stick.Name, stick.Buttons!["1"].Name, stick.Buttons["2"].Name) : default);
		Assert.Equal(["buttons.1", "name"], DeviceLibrary.Differences(library, followed.Profile.Devices).Select(static difference => difference.Thing));

		// Another one under an id that the library has by now for other hardware is not that one.
		Assert.Null(DeviceLibrary.Twin(library, joined.Devices, "pedals2"));
		var taken = library.Add("pedals2", library["pedals"] with { Identities = Devices("""
			"x": { "identities": { "windows": { "productName": "Third", "productGuid": "0000dddd-0000-0000-0000-504944564944" } } }
			""")["x"].Identities });
		Assert.Null(DeviceLibrary.Twin(taken, joined.Devices, "pedals2"));
		var saved = DeviceLibrary.Attach(joined, taken, "pedals2", null);
		Assert.Equal(("pedals22", "Not those pedals"), (saved.Alias, saved.Library["pedals22"].Name));
		Assert.Equal(["rightStick", "pedals22"], saved.Profile.Routes!.Value.Select(static route => ((DeviceAxisSourceDto)((AxisRouteDto)route).Source).Device));
		Assert.Equal("Third", saved.Library["pedals2"].Identities!["windows"].ProductName);
	}

	// ---- Changes of the library ----

	[Fact]
	public void Undo_LeavesWhatSomebodyHasChangedSince()
	{
		var mine = Edited(Library, static device => Named(Named(device, 1, "Fire"), 3, "Lock")).Add("box", new() { Name = "Box" });
		var changes = DeviceLibrary.Changes(Library, mine);
		Assert.Equal([("box", null), ("rightStick", "buttons.1"), ("rightStick", "buttons.3")], changes.Select(static change => (change.Device, change.Thing)).Order());
		Assert.Equal(Text(Library), Text(DeviceLibrary.Undo(mine, changes).Library));

		var theirs = Edited(mine, static device => Named(device, 1, "Theirs") with { Name = "Also theirs" });
		var (library, left) = DeviceLibrary.Undo(theirs, changes);
		Assert.Equal("buttons.1", Assert.Single(left).Thing);
		Assert.Equal(("Theirs", "Also theirs", false, false), (library["rightStick"].Buttons!["1"].Name, library["rightStick"].Name, library["rightStick"].Buttons!.ContainsKey("3"), library.ContainsKey("box")));
	}

	[Fact]
	public void Undo_OfPictures()
	{
		var mine = Edited(Library, EditOfEverything);
		Assert.Equal(Text(Library), Text(DeviceLibrary.Undo(mine, DeviceLibrary.Changes(Library, mine)).Library));
	}

	[Fact]
	public void RoutesThatBehaveDifferently_AreThoseOfAnAxisThatFollows()
	{
		var routes = $"{Route("a", "\"device\": \"pedals\", \"axis\": \"z\"")}, {Route("b", "\"device\": \"pedals\", \"axis\": \"x\"")}, {Route("c", "\"device\": \"pedals\", \"axis\": \"z\"")}";
		var moved = Edited(Library, static device => device with { Axes = device.Axes!.SetItem("z", new() { Neutral = new() { Kind = NeutralKind.Max } }) }, "pedals");
		Assert.Equal(2, DeviceLibrary.RoutesThatBehaveDifferently(Profile(null, routes), Library, moved));
		Assert.Equal(0, DeviceLibrary.RoutesThatBehaveDifferently(Profile(""" "pedals": { "axes": { "z": { "neutral": { "kind": "min" } } } } """, routes), Library, moved));
		Assert.Equal(0, DeviceLibrary.RoutesThatBehaveDifferently(Profile(null, routes), Library, Edited(Library, static device => device with { Name = "Other" }, "pedals")));
	}

	private const string Lever = """{ "kind": "axisValue", "source": { "kind": "axis", "device": "pedals", "axis": "z" } }""";
	private const string Plain = """{ "kind": "curve", "exponent": 2 }""";
	private const string Shared = """{ "kind": "ref", "curve": "S" }""";
	private const string Other = """{ "kind": "ref", "curve": "t" }""";
	private const string Computed = """ "source": { "kind": "computed", "source": "C" } """;
	private const string OnStick = """ "source": { "kind": "axis", "device": "rightStick", "axis": "x" } """;

	private const string OnRaw = """ "source": { "kind": "axis", "device": "pedals", "axis": "z", "base": "raw", "mode": "unsigned" } """;
	private const string RawLever = """{ "kind": "axisValue", "source": { "kind": "axis", "device": "pedals", "axis": "z", "base": "raw" } }""";

	private static string Blend(string normal = Plain, string factor = Plain, string precision = Plain) =>
		$$"""{ "kind": "blended", "normal": {{normal}}, "precision": {{precision}}, "factors": [ {{factor}} ] }""";

	private static string Chain(string step) => $$"""{ "kind": "chain", "steps": [ {{Plain}}, {{step}} ] }""";
	private static string Pressed(string side) => $$"""{ "kind": "whenPressed", "buttons": [ { "kind": "button", "device": "rightStick", "button": 1 } ], "notPressed": {{side}} }""";
	private static string Curves(string s, string t = Plain) => $$""" "curves": { "s": {{s}}, "t": {{t}} }, """;
	private static string WithComputed(string axis, string curves = "") => curves + $$""" "computed": { "c": { "type": "Mine", "settings": { "any": [ { "kind": "axis", "device": "pedals", "axis": "{{axis}}" } ] } } }, """;
	private static string Modified(string modifier, string source = OnStick) => $$"""{{source}}, "modifier": {{modifier}}""";

	public static TheoryData<string, string, bool> PlacesOfAnAxis => new()
	{
		// Shared: the lever of a blend, its sides, a step, and what applies while a button is pressed.
		{ Curves(Blend(factor: Lever)), Modified(Shared), true },
		{ Curves(Blend(normal: Lever)), Modified(Shared), true },
		{ Curves(Blend(precision: Chain(Lever))), Modified(Shared), true },
		{ Curves(Chain(Lever)), Modified(Shared), true },
		{ Curves(Pressed(Lever)), Modified(Shared), true },
		// Where the route uses it.
		{ Curves(Lever), Modified(Chain(Shared)), true },
		{ Curves(Lever), Modified(Blend(normal: Shared)), true },
		{ Curves(Lever), Modified(Blend(factor: Shared)), true },
		{ Curves(Lever), Modified(Pressed(Shared)), true },
		// One in another one, whichever of them comes first.
		{ Curves(Chain(Other), Blend(factor: Lever)), Modified(Shared), true },
		{ Curves(Blend(factor: Lever), Chain(Shared)), Modified(Other), true },
		// They lead to themselves.
		{ Curves(Chain(Other), Blend(normal: Shared, factor: Lever)), Modified(Shared), true },
		{ Curves(Chain(Other), Chain(Shared)), Modified(Shared), false },
		{ Curves(Chain(Shared)), Modified(Shared), false },
		// The route reads the axis in several places.
		{ Curves(Blend(normal: Lever, factor: Lever)), Modified(Blend(normal: Shared, factor: Lever), """ "source": { "kind": "axis", "device": "pedals", "axis": "z" } """), true },
		// In the route itself.
		{ "", Modified(Blend(factor: Lever)), true },
		// The raw travel is the same wherever the axis rests: read by the route, by a lever, and by the lever of a shared blend.
		{ "", OnRaw, false },
		{ "", Modified(Blend(factor: RawLever)), false },
		{ Curves(Blend(factor: RawLever)), Modified(Shared), false },
		{ Curves(Blend(factor: RawLever)), Modified(Shared, OnRaw), false },
		// One of the places that read it doesn't read the raw travel.
		{ Curves(Blend(factor: Lever)), Modified(Shared, OnRaw), true },
		{ Curves(Blend(normal: RawLever, factor: Lever)), Modified(Shared), true },
		{ Curves(Blend(factor: RawLever)), Modified(Blend(normal: Shared, factor: Lever)), true },
		// Computed inputs, also in a shared modifier.
		{ WithComputed("z"), Computed, true },
		{ WithComputed("z", Curves($$"""{ "kind": "axisValue", {{Computed}} }""")), Modified(Shared), true },
		{ WithComputed("x"), Computed, false },
		// It is there, but the route doesn't use it.
		{ WithComputed("z", Curves(Blend(factor: Lever))), OnStick, false },
		{ Curves(Blend(factor: Lever)), Modified(Other), false },
	};

	[Theory]
	[MemberData(nameof(PlacesOfAnAxis))]
	public void RoutesThatBehaveDifferently_AlsoReadTheAxisInWhatTheyShare(string shared, string route, bool isRead)
	{
		// Two such routes, and one that has nothing to do with it.
		var routes = string.Join(", ", ((string[])[route, route, OnStick]).Select(static (inside, index) =>
			$$"""{ "kind": "axis", "id": "r{{index}}", "layer": "main", "target": { "output": "vjoy", "axis": "x" }, {{inside}} }"""));

		Assert.Equal(isRead ? 2 : 0, Different(shared, routes));
	}

	[Theory]
	[InlineData(Lever, true)]
	[InlineData(Shared, true)]
	[InlineData(Other, false)]
	public void RoutesThatBehaveDifferently_AlsoHaveTheAxisAsLeverOfAFineAxis(string lever, bool isRead) =>
		Assert.Equal(isRead ? 1 : 0, Different(Curves(Lever), $$"""
			{ "kind": "fineAxis", "id": "fine", "layer": "main", {{OnStick}}, "coarse": { "output": "vjoy", "axis": "x" }, "fine": { "output": "vjoy", "axis": "y" }, "fineScale": 0.2,
			  "switchAxes": [ {{lever}} ] }
			"""));

	/// <summary>The count follows what the profile reads when it is built, not the stored position.</summary>
	[Theory]
	[InlineData("center", "min", "", "", true)]
	[InlineData("min", "center", "", "", true)]
	[InlineData("min", "max", "", "", true)]
	// It rests at no end before and after, or at the same one.
	[InlineData("center", "0.3", "", "", false)]
	[InlineData("0.3", "-0.5", "", "", false)]
	[InlineData("min", "-1", "", "", false)]
	// The route has settings of its own: it has to say what they start from as soon as the axis rests at an end.
	[InlineData("center", "min", "", """, "scale": 0.5""", true)]
	[InlineData("min", "max", "", """, "scale": 0.5""", false)]
	[InlineData("min", "max", """, "base": "axis" """, """, "scale": 0.5""", true)]
	[InlineData("center", "min", """, "base": "raw" """, """, "scale": 0.5""", false)]
	[InlineData("center", "max", """, "base": "raw", "mode": "unsigned", "invert": true""", "", false)]
	public void RoutesThatBehaveDifferently_AreThoseThatReadOtherwise(string before, string after, string source, string route, bool isOther)
	{
		var routes = $$"""{ "kind": "axis", "id": "r", "layer": "main", "source": { "kind": "axis", "device": "Pedals", "axis": "z"{{source}} }, "target": { "output": "vjoy", "axis": "x" }{{route}} }""";

		Assert.Equal(isOther ? 1 : 0, DeviceLibrary.RoutesThatBehaveDifferently(ProfileJson.Parse(Json(null, routes)), Resting(before), Resting(after)));

		static ImmutableSortedDictionary<string, DeviceDto> Resting(string at) => Edited(Library, device => device with
		{
			Axes = device.Axes!.SetItem("z", new()
			{
				Neutral = double.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, out var value) ? new() { Kind = NeutralKind.Value, Value = value } : new() { Kind = Enum.Parse<NeutralKind>(at, ignoreCase: true) },
			}),
		}, "pedals");
	}

	[Fact]
	public void RoutesThatBehaveDifferently_LeaveOutASettingThatCannotBeRead() =>
		Assert.Equal(0, Different(WithComputed("z\", \"mode\": \"sideways"), $$"""{ "kind": "axis", "id": "r", "layer": "main", {{Computed}}, "target": { "output": "vjoy", "axis": "x" } }"""));

	private static int Different(string shared, string routes) => DeviceLibrary.RoutesThatBehaveDifferently(
		ProfileJson.Parse(Json(null, routes, "\"deviceFile\": \"library.devices.json\"," + shared)), Library,
		Edited(Library, static device => device with { Axes = device.Axes!.SetItem("z", new() { Neutral = new() { Kind = NeutralKind.Max } }) }, "pedals"));

	// ---- Versions and branches ----

	[Fact]
	public void Comparing_SeesWhatIsOnlyInTheProfile_AlsoWhatItRemoved()
	{
		var before = Profile(""" "rightStick": { "name": "Mine" }, "pedals": {} """);
		var after = Profile(""" "rightStick": { "name": "Mine", "buttons": { "12": null }, "groups": { "hat2": null } } """);

		var changes = ProfileDiff.Compare(before, after);

		Assert.Equal(["devices/pedals", "devices/rightStick/buttons", "devices/rightStick/groups"], changes.Select(static change => string.Join('/', change.Path)).Order());
		Assert.Equal(Text(after), Text(ProfileDiff.Apply(before, changes)));
		Assert.Equal(Text(before), Text(ProfileDiff.Apply(after, ProfileDiff.Compare(after, before))));
	}

	[Theory]
	[InlineData("")]
	[InlineData("\"rightStick\": {}")]
	public void Comparing_TellsNoDevicesFromAllOfTheFile(string entries)
	{
		var (all, some) = (Profile(null), Profile(entries));
		Assert.Equal("devices", Assert.Single(Assert.Single(ProfileDiff.Compare(all, some)).Path));
		Assert.Equal(Text(some), Text(ProfileDiff.Apply(all, ProfileDiff.Compare(all, some))));
		Assert.Equal(Text(all), Text(ProfileDiff.Apply(some, ProfileDiff.Compare(some, all))));
		Assert.Empty(ProfileDiff.Compare(some, some));
	}

	[Fact]
	public void Merging_TakesOverWhatOnlyTheOtherSideRemoved_AndAsksAboutBoth()
	{
		var based = Profile(""" "rightStick": { "groups": { "hat2": { "kind": "hat", "name": "Mine" } }, "name": "Mine" } """);
		var theirs = Profile(""" "rightStick": { "groups": { "hat2": null }, "name": null } """);
		var ours = Profile(""" "rightStick": { "groups": { "hat2": { "kind": "hat", "name": "Ours" } }, "name": "Mine" } """);

		var changes = ProfileMerge.Compare(based, theirs, ours);
		Assert.Equal((2, 1), (changes.Length, changes.Count(static change => change.IsConflict)));
		var merged = ProfileMerge.Combine(ours, changes);
		Assert.Equal(["name"], merged.Devices!["rightStick"].Removed);
		Assert.Equal("Ours", merged.Devices["rightStick"].Groups!["hat2"].Name);
	}
}
