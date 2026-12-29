using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A profile that follows the device library, in the editor.</summary>
public sealed class LibraryPageTests
{
	private static readonly ImmutableSortedDictionary<string, DeviceDto> Library = EditorProfiles.Flight.Devices!;

	/// <summary>The flight profile with the library's devices.</summary>
	/// <param name="own">What it has itself. Null for a profile from before, which only names the file.</param>
	private static ProfileDocument Following(string? own, string name = "Flight") => EditorProfiles.Change(name) with
	{
		DeviceFile = DeviceLibrary.FileName,
		Devices = own is null ? null : ProfileJson.Parse($$"""{ "formatVersion": 1, "id": "own", "deviceFile": "{{DeviceLibrary.FileName}}", "devices": {{own}} }""").Devices,
	};

	private static async Task<EditorPage> OpenAsync(params ProfileDocument[] profiles)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(profiles).WithLibrary(Library));
		await page.ClickAsync("#tab-devices");
		return page;
	}

	/// <summary>With the keys, as the list has them.</summary>
	private static async Task SelectAsync(EditorPage page, string name)
	{
		await page.FocusAsync("#devices-list");
		for (var step = 0; step < 10 && page.One("#device-details")["data-about"] != name; step++)
		{
			await page.PressAsync("ArrowDown");
		}

		Assert.Equal(name, page.One("#device-details")["data-about"]);
	}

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

	private static string Source(EditorPage page) => page.One("#device-source option[value=" + page.One("#device-source")["value"] + "]").Text;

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
		Assert.Equal("The library has this device too. This profile does not follow it.", page.Text("#device-shared"));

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
		Assert.Equal(["Device name Right stick Mine", "Z rests at low end", "Name of Button 1 Trigger Own trigger", "Name of Button 6 Thumb removed", "Name of Button 7 Extra", "Grouped inputs Wheel"], Own(page));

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
	public async Task ANameThatARouteNeeds_IsNotDropped()
	{
		var library = Library.SetItem("right", Library["right"] with { Buttons = Library["right"].Buttons!.Remove("1") });
		await using var page = await EditorPage.OpenAsync(new EditorHost(Following("""{ "left": {}, "pedals": {}, "right": { "name": "Mine", "buttons": { "1": { "name": "Trigger" } } } }""")).WithLibrary(library));
		await page.ClickAsync("#tab-devices");
		await SelectAsync(page, "Mine");
		Assert.True(page.One("[data-thing='buttons.1'] .lib-own-drop").IsDisabled);
		await page.ClickAsync("#own-drop-all");
		Assert.Equal(["Name of Button 1 Trigger"], Own(page));
		Assert.True(page.One("#own-drop-all").IsDisabled);
		Assert.Equal("Right stick", page.One("#device-details")["data-about"]);
	}

	[Fact]
	public void TheLines_SayWhatAPictureAGroupAndTheHardwareAre()
	{
		const string photo = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.webp";
		static ImmutableSortedDictionary<string, DeviceDto> Devices(string stick) => ProfileJson.Parse($$"""{ "formatVersion": 1, "id": "x", "deviceFile": "library.devices.json", "devices": { "stick": {{stick}} } }""").Devices!;
		var library = Devices(
			$$"""
			{ "name": "Stick", "identities": { "windows": { "productName": "One" } },
			  "groups": { "a": { "kind": "hat", "name": "Hat A", "parts": { "up": { "button": 11 } } }, "b": { "kind": "wheel", "name": "Wheel", "parts": { "up": { "button": 12 } } } },
			  "ui": { "pictures": [{ "id": "p", "name": "Front", "file": "{{photo}}", "width": 10, "height": 10, "zones": [] }] } }
			""");
		var own = Devices(
			$$"""
			{ "name": "Stick", "identities": { "windows": { "productName": "Two" } },
			  "groups": { "a": { "kind": "hat", "name": "Hat A", "parts": { "up": { "button": 11 }, "down": { "button": 12 } } } },
			  "ui": { "pictures": [{ "id": "p", "name": "Front", "file": "{{photo}}", "width": 10, "height": 10, "zones": [{ "id": "z", "x": 0, "y": 0, "width": 1, "height": 1 }] }, { "id": "q", "name": "Back", "file": "{{photo}}", "width": 10, "height": 10, "zones": [] }] } }
			""");
		var document = FollowedDevices.Of(new ProfileDocument { FormatVersion = 1, Id = "x", DeviceFile = DeviceLibrary.FileName, Devices = own }, library);
		Assert.Equal(
		[
			("Device name", (null, "Stick, same as the library")),
			("Grouped inputs", ("Hat A, Wheel", "Hat A, other parts")),
			("Assigned device on Windows", ("One", "Two")),
			("Picture Front", (null, "other zones or labels")),
			("Picture Back", (null, "new")),
		], LibraryEdits.Differences(document, "stick").Select(difference => (LibraryText.Title(document, difference), LibraryText.Values(document, difference))));
	}

	[Fact]
	public void ANewProfile_FollowsTheLibrary_WithoutWhatTheOpenOneHasItself()
	{
		var shared = new SharedDevices();
		SharedDevices.Use(shared);
		var blank = new ProfileDocument { FormatVersion = 1, Id = "new" };
		var alone = new Workspace("flight", 1, EditorProfiles.Flight with { Devices = Library.SetItem("right", Library["right"] with { Name = "Mine" }) });
		Assert.Equal((null, 3), (LibraryEdits.WithDevicesForNew(alone, blank).DeviceFile, LibraryEdits.WithDevicesForNew(alone, blank).Devices!.Count));

		shared.Saved(DeviceLibrary.FileName, 1, new() { FormatVersion = 1, FileKind = DeviceFileDocument.DevicesFileKind, Devices = Library.Remove("pedals") });
		var made = LibraryEdits.WithDevicesForNew(alone, blank);
		Assert.Equal(DeviceLibrary.FileName, made.DeviceFile);
		Assert.Equal([(null, null), ("Pedals", DeviceOrigin.Profile), (null, (DeviceOrigin?)null)], made.Devices!.Values.Select(static entry => (entry.Name, entry.From)));

		var following = new Workspace("other", 1, shared.Whole(Following("""{ "right": { "name": "Mine" } }""")));
		Assert.Equal(("right", null), Assert.Single(LibraryEdits.WithDevicesForNew(following, blank).Devices!) is var (alias, entry) ? (alias, entry.Name) : default);
	}

	[Fact]
	public async Task WhereChangesGo_IsRemembered()
	{
		await using var page = await OpenAsync(Following("""{ "left": {}, "pedals": {}, "right": {} }"""));
		await SelectAsync(page, "Right stick");
		Assert.Equal("true", page.One("#changes-library")["aria-pressed"]);
		await page.ClickAsync("#changes-profile");
		Assert.Equal("Changes stay in this profile and win over the library.", page.Text("#device-shared"));
		await page.EnterAsync("#device-name", "Mine");
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!["right"].Name == "Mine");
		Assert.Equal("Right stick", page.Host.Library["right"].Name);

		await page.ReloadAsync();
		await page.ClickAsync("#tab-devices");
		await SelectAsync(page, "Mine");
		Assert.Equal("true", page.One("#changes-profile")["aria-pressed"]);
	}

	[Fact]
	public async Task OfTheSameModel_TheUserSaysWhichOneItIs()
	{
		var hardware = Library["right"].Identities!["windows"];
		var other = Library["right"] with { Identities = Library["right"].Identities!.SetItem("windows", hardware with { InstanceGuid = Guid.Parse("00000002-0000-0000-0000-000000000009") }) };
		await using var page = await EditorPage.OpenAsync(new EditorHost(EditorProfiles.Flight).WithLibrary(ImmutableSortedDictionary<string, DeviceDto>.Empty.Add("old", other with { Name = "Old stick" })));
		await page.ClickAsync("#tab-devices");
		await SelectAsync(page, "Right stick");
		await page.ChooseAsync("#device-source", "From the library");
		Assert.Equal("Only in this profile", Source(page));
		Assert.Null(page.Host.Stored("flight").DeviceFile);

		await page.ClickAsync("[data-choice='+']");
		await page.UntilAsync(() => page.Host.Library.Count == 2);
		Assert.Equal((other.Buttons!.Count, "Right stick"), (page.Host.Library["old"].Buttons!.Count, page.Host.Library["right"].Name));
	}

	[Fact]
	public async Task AProfileFromBefore_HasAllDevices_AndIsNotRewrittenUntilItIsEdited()
	{
		await using var page = await OpenAsync(Following(null));
		Assert.True(page.Has("[data-device='device/left']") && page.Has("[data-device='device/pedals']") && page.Has("[data-device='device/right']"));
		await page.PassAsync(3000);
		Assert.Null(page.Host.Stored("flight").Devices);

		await SelectAsync(page, "vJoy 1");
		await page.EnterAsync("#device-name", "Game");
		await page.UntilAsync(() => page.Host.Stored("flight").Outputs!["vjoy"].Name == "Game");
		Assert.Equal(["left", "pedals", "right"], page.Host.Stored("flight").Devices!.Keys);
	}

	[Fact]
	public async Task AnotherWindow_ChangesTheLibrary_AndNothingHereIsLost()
	{
		var host = new EditorHost(Following("""{ "left": {}, "pedals": {}, "right": { "name": "Mine" } }""")).WithLibrary(Library);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-devices");
		using var other = new EditorSession(host.Store, EditorHost.Token) { Services = host.Services };
		other.Handle($$"""{ "type": "hello", "token": "{{EditorHost.Token}}", "protocol": {{EditorSession.ProtocolVersion}} }""");
		var text = ProfileJson.Write(new DeviceFileDocument
		{
			FormatVersion = 1, FileKind = DeviceFileDocument.DevicesFileKind,
			Devices = Library.SetItem("right", Library["right"] with { Name = "Theirs" }).SetItem("left", Library["left"] with { Name = "Their left stick" }),
		});
		Assert.Contains("\"revision\"", other.Handle($$"""{ "type": "deviceFile.save", "id": 1, "name": "{{DeviceLibrary.FileName}}", "baseRevision": {{host.Store.DeviceFileRevision(DeviceLibrary.FileName)}}, "document": {{text}} }"""), StringComparison.Ordinal);

		await page.UntilAsync(() => page.All("[data-device] .nm").Any(static cell => cell.Text == "Their left stick"));
		Assert.Contains(page.All("[data-device] .nm"), static cell => cell.Text == "Mine");
		Assert.True(page.One("#undo").IsDisabled);
	}
}
