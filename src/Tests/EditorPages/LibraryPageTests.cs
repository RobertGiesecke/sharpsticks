using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.LibraryPages;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A profile that follows the device library, in the editor: how it begins to, and what is where.</summary>
public sealed class LibraryPageTests
{
	[Fact]
	public async Task ANewName_IsSavedInTheLibrary_AndWhatTheProfileHasItselfStays()
	{
		await using var page = await OpenAsync(Following("""{ "left": {}, "pedals": {}, "right": { "buttons": { "1": { "name": "Own trigger" } } } }"""));
		await SelectAsync(page, "Right stick");
		await page.EnterAsync("#device-name", "Side stick");
		await page.UntilAsync(() => page.Host.Library["right"].Name == "Side stick");

		Assert.Equal("Trigger", page.Host.Library["right"].Buttons!["1"].Name);
		var own = page.Host.Stored("flight").Devices!;
		Assert.Equal((null, "Own trigger"), (own["right"].Name, own["right"].Buttons!["1"].Name));

		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.Host.Library["right"].Name == "Right stick");
	}

	[Fact]
	public async Task TheFirstDevice_IsSavedToTheLibrary_AndTheOthersStayInTheProfile()
	{
		await using var page = await EditorPage.OpenAsync(EditorProfiles.Flight);
		await page.ClickAsync("#tab-devices");
		await SelectAsync(page, "Right stick");
		Assert.Equal(("Only in this profile", "The library does not have this device yet."), (Source(page), page.Text("#device-shared")));
		Assert.False(page.Has("#changes-library"));

		await page.ClickAsync("#device-save");
		await page.UntilAsync(() => page.Host.Stored("flight").DeviceFile is not null && page.Host.Library.Count == 1);
		Assert.Equal(("From the library", "No other profile uses this device yet."), (Source(page), page.Text("#device-shared")));
		Assert.Equal("Trigger", page.Host.Library["right"].Buttons!["1"].Name);
		var own = page.Host.Stored("flight").Devices!;
		Assert.Equal((null, DeviceOrigin.Profile, DeviceOrigin.Profile), (own["right"].From, own["left"].From, own["pedals"].From));
		Assert.Equal(ProfileJson.Write(EditorProfiles.Flight with { Devices = null }), ProfileJson.Write(page.Host.Stored("flight") with { Devices = null, DeviceFile = null }));

		// Undo takes it out of the library again.
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.Host.Library.IsEmpty);
		Assert.Equal("Only in this profile", Source(page));
	}

	[Fact]
	public async Task AProfileWithItsOwnDevices_FollowsTheLibrary_AndKeepsWhatDiffers()
	{
		var mine = EditorProfiles.Change("Mine") with { Devices = Library.Remove("right").Add("stick", Library["right"] with { Name = "My stick" }) };
		mine = mine with { Routes = [..mine.Routes!.Value.Select(static route => route is ButtonRouteDto { Source: DeviceButtonSourceDto { Device: "right" } source } button ? button with { Source = source with { Device = "stick" } } : route).Where(static route => route is ButtonRouteDto)] };
		await using var page = await EditorPage.OpenAsync(new EditorHost(mine, Following("""{ "left": {}, "right": {}, "pedals": {} }""", "Other")).WithLibrary(Library));
		await page.ClickAsync("#tab-devices");
		await SelectAsync(page, "My stick");
		Assert.Equal("The library has this device too, with other settings.", page.Text("#device-shared"));

		await page.ChooseAsync("#device-source", "From the library");
		await page.UntilAsync(() => page.Host.Stored("mine").DeviceFile is not null);
		Assert.Equal(("My stick", "Changes also apply to Other."), (page.One("#device-details")["data-about"], page.Text("#device-shared")));
		var own = page.Host.Stored("mine").Devices!;
		Assert.Equal((null, "My stick", null), (own["right"].From, own["right"].Name, own["right"].Buttons));
		Assert.All(page.Host.Stored("mine").Routes!.Value.OfType<ButtonRouteDto>().Select(static route => route.Source).OfType<DeviceButtonSourceDto>(), static source => Assert.NotEqual("stick", source.Device));
		Assert.Equal("Right stick", page.Host.Library["right"].Name);

		await page.ChooseAsync("#device-source", "Only in this profile");
		await page.UntilAsync(() => page.Host.Stored("mine").Devices!["right"].From == DeviceOrigin.Profile);
		Assert.Equal("My stick", page.One("#device-details")["data-about"]);
	}

	/// <summary>
	/// Two profiles have the same hardware by the same ids, but not all names and resting places. The first makes the library,
	/// and the second joins it. Nothing of either is lost, and the page says what of the second isn't in the library.
	/// </summary>
	[Fact]
	public async Task ASecondProfile_JoinsTheLibraryOfTheFirst_AndEachDifferenceIsSomewhere()
	{
		var first = EditorProfiles.Flight with { Devices = Rests(Library, ("pedals", "z", NeutralKind.Min), ("pedals", "slider1", NeutralKind.Min)) };
		var devices = Rests(Library, ("pedals", "z", NeutralKind.Center), ("pedals", "slider1", NeutralKind.Min), ("right", "z", NeutralKind.Center));
		var right = devices["right"];
		var second = EditorProfiles.Change("Training") with
		{
			Devices = devices
				.SetItem("right", right with { Name = "Right VPC", Buttons = right.Buttons!.SetItem("1", new() { Name = "Fire" }).SetItem("9", new() { Name = "Pinky" }) })
				.SetItem("pedals", devices["pedals"] with { Axes = devices["pedals"].Axes!.SetItem("slider1", devices["pedals"].Axes!["slider1"] with { Name = "Toe left" }) }),
		};
		await using var page = await EditorPage.OpenAsync(new EditorHost(first, second));
		await page.OpenProfileAsync("Flight");
		await page.ClickAsync("#tab-devices");
		foreach (var name in (string[])["Left stick", "Right stick", "Pedals"])
		{
			await SelectAsync(page, name);
			await page.ClickAsync("#device-save");
			Assert.Equal("From the library", Source(page));
		}

		await page.UntilAsync(() => page.Host.Library.Count == 3 && page.Host.Stored("flight") is { DeviceFile: not null, Devices: { } own } && own.Values.All(static entry => entry.From is null));
		Assert.Equal(Text(first.Devices!), Text(InEffect("flight")));
		Assert.Equal(Text(first.Devices!), Text(page.Host.Library));

		await page.OpenProfileAsync("Training");
		await page.ClickAsync("#tab-devices");
		foreach (var name in (string[])["Left stick", "Right VPC", "Pedals"])
		{
			await SelectAsync(page, name);
			Assert.Equal($"The library has this device too, with {(name == "Left stick" ? "the same" : "other")} settings.", page.Text("#device-shared"));
			await page.ChooseAsync("#device-source", "From the library");
			Assert.Equal(("From the library", "Changes also apply to Flight."), (Source(page), page.Text("#device-shared")));
		}

		// The library is what the first one has made it. Whatever the second one has otherwise is still in effect there.
		await page.UntilAsync(() => page.Host.Stored("training") is { DeviceFile: not null, Devices: { } own } && own.Values.All(static entry => entry.From is null));
		Assert.Equal(Text(first.Devices!), Text(page.Host.Library));
		Assert.Equal(Text(second.Devices!), Text(InEffect("training")));

		// The page says so, for each of them.
		Assert.DoesNotContain("only in this profile", Note(page, "left"), StringComparison.Ordinal);
		Assert.Contains("2 only in this profile", Note(page, "pedals"), StringComparison.Ordinal);
		Assert.Contains("4 only in this profile", Note(page, "right"), StringComparison.Ordinal);
		await SelectAsync(page, "Pedals");
		Assert.Equal(["Name of Slider 1: Left toe → Toe left", "Z rests at: low end → center"], Own(page).Order(StringComparer.Ordinal));
		await SelectAsync(page, "Right VPC");
		Assert.Equal(["Device name: Right stick → Right VPC", "Name of Button 1: Trigger → Fire", "Name of Button 9: Pinky", "Z rests at: center"], Own(page).Order(StringComparer.Ordinal));

		// What goes to the library is in both then, and the first one is said to change.
		await SelectAsync(page, "Pedals");
		await page.ClickAsync("[data-thing='axes.z.neutral'] button");
		await page.UntilAsync(() => page.Host.Library["pedals"].Axes!["z"].Neutral!.Kind == NeutralKind.Center);
		Assert.Equal("1 only in this profile", page.Text("#device-own b"));
		Assert.Equal("1 route in Flight now behaves differently, because an axis rests elsewhere in the library.", page.Text("[data-about='deviceFile.routes'] .toast-text"));
		await page.UntilAsync(() => page.Host.Stored("training").Devices!["pedals"].Axes!.GetValueOrDefault("z")?.Neutral is null);
		Assert.Equal(Text(second.Devices!), Text(InEffect("training")));
		Assert.Equal(NeutralKind.Center, InEffect("flight")["pedals"].Axes!["z"].Neutral!.Kind);

		ImmutableSortedDictionary<string, DeviceDto> InEffect(string id) => DeviceLibrary.Whole(page.Host.Library, page.Host.Stored(id).Devices);

		static string Text(ImmutableSortedDictionary<string, DeviceDto> devices) =>
			ProfileJson.Write(new DeviceFileDocument { FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = devices });

		static ImmutableSortedDictionary<string, DeviceDto> Rests(ImmutableSortedDictionary<string, DeviceDto> devices, params ReadOnlySpan<(string Device, string Axis, NeutralKind Kind)> places)
		{
			foreach (var (alias, axis, kind) in places)
			{
				var axes = devices[alias].Axes!;
				devices = devices.SetItem(alias, devices[alias] with { Axes = axes.SetItem(axis, axes[axis] with { Neutral = new() { Kind = kind } }) });
			}

			return devices;
		}
	}

	/// <summary>The lines of "Only in this profile": what it is, the library's value and the profile's.</summary>
	private static string[] Own(EditorPage page) => [..page.All(".lib-own-text").Select(static line => line.Text)];

	private static string Note(EditorPage page, string device) => page.One($"[data-device='device/{device}']").Text;

	[Fact]
	public async Task WhatIsOnlyInTheProfile_IsListed_SavedAndDropped()
	{
		await using var page = await OpenAsync(Following(
			"""
			{ "left": {}, "pedals": {}, "right": {
			  "name": "Mine", "buttons": { "1": { "name": "Own trigger" }, "6": null, "7": { "name": "Extra" } }, "axes": { "z": { "neutral": { "kind": "min" } } },
			  "groups": { "wheel": { "kind": "wheel", "name": "Wheel", "parts": { "up": { "button": 13 } } } }
			} }
			"""));
		Assert.Contains("6 only in this profile", Note(page, "right"), StringComparison.Ordinal);
		Assert.DoesNotContain("only in", Note(page, "left"), StringComparison.Ordinal);
		await SelectAsync(page, "Mine");
		Assert.Equal(["Device name: Right stick → Mine", "Z rests at: low end", "Name of Button 1: Trigger → Own trigger", "Name of Button 6: Thumb → removed", "Name of Button 7: Extra", "Grouped inputs: Wheel"], Own(page));

		// One to the library, one dropped.
		await page.ClickAsync("[data-thing='buttons.1'] button");
		await page.UntilAsync(() => page.Host.Library["right"].Buttons!["1"].Name == "Own trigger");
		await page.ClickAsync("[data-thing='axes.z.neutral'] .lib-own-drop");
		Assert.Equal("4 only in this profile", page.Text("#device-own b"));
		await page.PressAsync("Ctrl+z");
		Assert.Equal("5 only in this profile", page.Text("#device-own b"));

		await page.ClickAsync("#own-save-all");
		await page.UntilAsync(() => page.Host.Library["right"].Name == "Mine");
		Assert.False(page.Has("#device-own"));
		Assert.Equal((false, "Extra", NeutralKind.Min), (page.Host.Library["right"].Buttons!.ContainsKey("6"), page.Host.Library["right"].Buttons!["7"].Name, page.Host.Library["right"].Axes!["z"].Neutral!.Kind));
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!["right"] is { Name: null, Buttons: null, Groups: null });
	}

	private const string ChangeNotice = ".toast[data-about=change]";

	/// <summary>The library with two groups and a resting position at the right stick.</summary>
	private static ImmutableSortedDictionary<string, DeviceDto> WithMore()
	{
		var axes = Library["right"].Axes!;
		return Library.SetItem("right", Library["right"] with
		{
			Axes = axes.SetItem("z", axes["z"] with { Neutral = new() { Kind = NeutralKind.Min } }),
			Groups = ProfileJson.Parse(
				"""
				{ "formatVersion": 1, "id": "groups", "devices": { "right": { "groups": {
				  "wheel": { "kind": "wheel", "name": "Wheel", "parts": { "up": { "button": 13 }, "down": { "button": 14 } } },
				  "other": { "kind": "wheel", "name": "Other wheel", "parts": { "up": { "button": 15 }, "down": { "button": 16 } } } } } } }
				""").Devices!["right"].Groups,
		});
	}

	private static string LibraryOf(EditorPage page) => ProfileJson.Write(new DeviceFileDocument
	{
		FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = page.Host.Library,
	});

	private const string Follows = """{ "left": {}, "pedals": {}, "right": {} }""";

	/// <summary>Only those that follow the library for this device are named.</summary>
	[Theory]
	[InlineData(true, "1 name was removed from the library, also for Combat and Racing.")]
	[InlineData(false, "1 name was removed from the library.")]
	public async Task WhatIsRemovedHere_IsRemovedForAll_AndANoticeSaysForWhom(bool hasOthers, string text)
	{
		var flight = Following("""{ "left": {}, "pedals": {}, "right": { "buttons": { "1": { "name": "Fire" }, "6": null } } }""");
		var apart = Following("""{ "left": {}, "pedals": {}, "right": { "from": "profile", "name": "Its own" } }""", "Apart");
		await using var page = await EditorPage.OpenAsync(new EditorHost(hasOthers ? [flight, apart, Following(Follows, "Combat"), Following(Follows, "Racing")] : [flight, apart]).WithLibrary(Library));
		await page.OpenProfileAsync("Flight");
		await page.ClickAsync("#tab-devices");
		await SelectAsync(page, "Right stick");
		var before = LibraryOf(page);
		Assert.Equal("Remove it from the library, for all profiles.", page.One("[data-thing='buttons.6'] button")["title"]);
		Assert.Equal("Save this one to the library.", page.One("[data-thing='buttons.1'] button")["title"]);

		await page.ClickAsync("[data-thing='buttons.6'] button");
		await page.UntilAsync(() => page.Has(ChangeNotice));
		Assert.Equal(text, page.Text($"{ChangeNotice} .toast-text"));
		await page.UntilAsync(() => !page.Host.Library["right"].Buttons!.ContainsKey("6"));

		await page.ClickAsync($"{ChangeNotice} .b");
		Assert.False(page.Has(ChangeNotice));
		Assert.Equal(["Name of Button 1: Trigger → Fire", "Name of Button 6: Thumb → removed"], Own(page));
		await page.UntilAsync(() => LibraryOf(page) == before);

		// Nobody loses anything by a changed name.
		await page.ClickAsync("[data-thing='buttons.1'] button");
		await page.UntilAsync(() => page.Host.Library["right"].Buttons!["1"].Name == "Fire");
		Assert.False(page.Has(ChangeNotice));
	}

	[Fact]
	public async Task AllToTheLibrary_SaysOnlyWhatIsRemoved_AndWhatRoutesOfOthersDoThen()
	{
		var flight = Following("""
			{ "left": {}, "pedals": {}, "right": { "name": "Mine", "buttons": { "1": null, "6": null, "7": { "name": "Extra" } },
			  "axes": { "z": { "neutral": null } }, "groups": { "wheel": null, "other": null } } }
			""");
		await using var page = await EditorPage.OpenAsync(new EditorHost(flight, Following(Follows, "Combat"), Following(Follows, "Racing")).WithLibrary(WithMore()));
		await page.OpenProfileAsync("Flight");
		await page.ClickAsync("#tab-devices");
		await SelectAsync(page, "Mine");
		Assert.Equal(7, page.All(".lib-own-line").Count);
		var before = LibraryOf(page);
		var (combat, racing) = (page.Host.Store.Read("combat"), page.Host.Store.Read("racing"));

		await page.ClickAsync("#own-save-all");
		await page.UntilAsync(() => page.Has(ChangeNotice));
		Assert.Equal("2 groups, 1 resting position and 2 names were removed from the library, also for Combat and Racing. "
			+ "2 routes in Combat and 2 routes in Racing now behave differently, because an axis rests elsewhere in the library.", page.Text($"{ChangeNotice} .toast-text"));
		await page.UntilAsync(() => page.Host.Library["right"] is { Name: "Mine", Groups: null });
		Assert.Equal((false, false, "Extra", null), (page.Host.Library["right"].Buttons!.ContainsKey("1"), page.Host.Library["right"].Buttons!.ContainsKey("6"), page.Host.Library["right"].Buttons!["7"].Name, page.Host.Library["right"].Axes!["z"].Neutral));
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!["right"] is { Name: null, Buttons: null });
		Assert.False(page.Has("[data-about='deviceFile.routes']"));

		await page.ClickAsync($"{ChangeNotice} .b");
		Assert.Equal(7, page.All(".lib-own-line").Count);
		await page.UntilAsync(() => LibraryOf(page) == before);
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!["right"] is { Name: "Mine" });
		Assert.Equal((combat, racing), (page.Host.Store.Read("combat"), page.Host.Store.Read("racing")));
	}

	[Fact]
	public async Task AnInput_SaysWhereItsNameIs_AndWhereANewOneGoes()
	{
		await using var page = await OpenAsync(Following("""{ "left": {}, "pedals": { "from": "profile", "name": "Old pedals", "axes": { "z": { "name": "Seesaw" } } }, "right": {} }"""));
		await SelectAsync(page, "Right stick");
		await page.ClickAsync("#device-inputs");
		await page.ClickAsync(page.All("[data-control]").First(static row => row.Text.Contains("Trigger", StringComparison.Ordinal)));
		Assert.False(page.Has("#input-own"));
		Assert.Contains("It is saved in the library and changes in every profile that follows it.", page.One("#axis-name, #nmIn")["title"], StringComparison.Ordinal);

		await page.ChooseAsync("#input-saved", "This profile only");
		Assert.Contains("It changes only in this profile. The library keeps its own.", page.One("#axis-name, #nmIn")["title"], StringComparison.Ordinal);
		await page.EnterAsync(page.Has("#nmIn") ? "#nmIn" : "#axis-name", "Shoot");
		Assert.Equal("Only in this profile, the library says “Trigger”", page.Text("#input-own"));
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!["right"].Buttons?["1"].Name == "Shoot");

		// Saved in the library, it is no difference anymore.
		await page.ChooseAsync("#input-saved", "Library, for all profiles");
		await page.EnterAsync(page.Has("#nmIn") ? "#nmIn" : "#axis-name", "Fire");
		Assert.False(page.Has("#input-own"));
		await page.UntilAsync(() => page.Host.Library["right"].Buttons!["1"].Name == "Fire");
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!["right"].Buttons is null);
	}

	[Fact]
	public async Task ThePictures_SayWhereTheirChangesGo_AndAZoneStaysInTheProfile()
	{
		var right = Library["right"];
		var library = Library.SetItem("right", DevicePictures.With(right,
			[new() { Id = "p1", File = new string('a', 64) + ".webp", Name = "Front", Width = 800, Height = 600, Zones = [new() { Id = "z1", X = 0.4, Y = 0.4, Width = 0.1, Height = 0.1, Button = 1 }] }]));
		await using var page = await EditorPage.OpenAsync(new EditorHost(Following("""{ "left": { "from": "profile", "name": "Left stick" }, "pedals": {}, "right": {} }""")).WithLibrary(library));
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-pic-device='Right stick']");
		Assert.False(page.Has("#pictures-changes"));
		await page.ClickAsync("#pic-edit");
		await page.ChooseAsync("#pictures-changes", "This profile");
		await page.ClickAsync("#pz-p1-z1");
		Assert.Contains("It changes only in this profile.", page.One("#zone-name")["title"], StringComparison.Ordinal);
		await page.ClickAsync("#zone-shape");
		await page.UntilAsync(() => DevicePictures.Of(page.Host.Stored("flight").Devices!["right"]) is [{ Zones: [{ Shape: PictureZoneShape.Ellipse }] }]);
		Assert.Equal(PictureZoneShape.Rectangle, DevicePictures.Of(page.Host.Library["right"])[0].Zones[0].Shape);

		await page.ChooseAsync("#pictures-changes", "Library");
		await page.EnterAsync("#zone-name", "Fire");
		await page.UntilAsync(() => page.Host.Library["right"].Buttons!["1"].Name == "Fire");
		Assert.Equal(PictureZoneShape.Rectangle, DevicePictures.Of(page.Host.Library["right"])[0].Zones[0].Shape);

		// A device that is only in the profile has no such choice.
		await page.ClickAsync("[data-pic-device='Left stick']");
		Assert.False(page.Has("#pictures-changes"));
	}

	[Fact]
	public async Task ANewPicture_IsStoredInTheLibrary_AndASecondProfileShowsIt()
	{
		var file = new string('b', 64) + ".webp";
		const string Own = """{ "left": {}, "right": {}, "pedals": {} }""";
		await using var page = await OpenAsync(Following(Own), Following(Own, "Training"));
		await SelectAsync(page, "Right stick");
		Assert.False(page.Has(".pic-view"));
		await page.GivePictureAsync(file);
		await page.UntilAsync(() => DevicePictures.Of(page.Host.Library["right"]) is [var stored] && stored.File == file);
		Assert.Empty(DevicePictures.Of(page.Host.Stored("flight").Devices!["right"]));

		var id = DevicePictures.Of(page.Host.Library["right"])[0].Id;
		await page.OpenProfileAsync("Training");
		await SelectAsync(page, "Right stick");
		Assert.Equal(id, page.One(".pic-view")["data-picture"]);
		Assert.Empty(DevicePictures.Of(page.Host.Stored("training").Devices!["right"]));
	}

	/// <summary>A file that profiles share since before there was a library.</summary>
	[Theory]
	[InlineData(null)]
	[InlineData("""{ "left": {}, "right": {}, "pedals": {} }""")]
	public async Task AFileWithAnotherName_GetsTheChanges_AndTheLibraryStays(string? own)
	{
		const string Desk = "desk.devices.json";
		var host = new EditorHost(Following(own) with { DeviceFile = Desk }).WithLibrary(Library);
		var library = File.ReadAllText(Path.Combine(host.Folder, DeviceLibrary.FileName));
		Assert.Equal(Desk, host.Store.CreateDeviceFile("desk", library));
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-devices");
		await SelectAsync(page, "Right stick");
		await page.EnterAsync("#device-name", "Side stick");
		await page.UntilAsync(() => host.Store.ReadDeviceFile(Desk).Devices!["right"].Name == "Side stick");

		Assert.Equal(library, File.ReadAllText(Path.Combine(host.Folder, DeviceLibrary.FileName)));
		var stored = host.Stored("flight");
		Assert.Equal((Desk, null), (stored.DeviceFile, stored.Devices?["right"].Name));
	}

	[Fact]
	public async Task ANameThatARouteNeeds_IsNotDropped()
	{
		var library = Library.SetItem("right", Library["right"] with { Buttons = Library["right"].Buttons!.Remove("1") });
		await using var page = await EditorPage.OpenAsync(new EditorHost(Following("""{ "left": {}, "pedals": {}, "right": { "name": "Mine", "buttons": { "1": { "name": "Trigger" } } } }""")).WithLibrary(library));
		await page.ClickAsync("#tab-devices");
		await SelectAsync(page, "Mine");
		Assert.True(page.One("[data-thing='buttons.1'] .lib-own-drop").IsDisabled);
		await page.ClickAsync("#own-drop-all");
		Assert.Equal(["Name of Button 1: Trigger"], Own(page));
		Assert.True(page.One("#own-drop-all").IsDisabled);
		Assert.Equal("Right stick", page.One("#device-details")["data-about"]);
	}
}
