using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.LibraryPages;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What the page says of a change of the device library, and what such a change leaves alone.</summary>
public sealed class LibraryChangesPageTests
{
	[Fact]
	public async Task AnotherRestingPlace_SaysWhichOtherProfilesItChanges()
	{
		// Training rests on the library, and Racing sets its own.
		await using var page = await OpenAsync(Following("""{ "left": {}, "right": {}, "pedals": {} }"""), Following("""{ "left": {}, "right": {}, "pedals": {} }""", "Training"),
			Following("""{ "left": {}, "right": {}, "pedals": { "axes": { "z": { "neutral": { "kind": "min" } } } } }""", "Racing"));
		await SelectAsync(page, "Pedals");
		await page.EnterAsync("#device-name", "Rudder");
		await page.UntilAsync(() => page.Host.Library["pedals"].Name == "Rudder");
		Assert.False(page.Has("[data-about='deviceFile.routes']"));

		await page.ChooseAsync($"#{ProblemField.RestId("pedals", "Z")}", "Unsigned, 0 to 1");
		await page.UntilAsync(() => page.Has("[data-about='deviceFile.routes']"));
		Assert.Equal("1 route in Training now behaves differently, because an axis rests elsewhere in the library.", page.Text("[data-about='deviceFile.routes'] .toast-text"));
		Assert.Equal(NeutralKind.Min, page.Host.Library["pedals"].Axes!["z"].Neutral!.Kind);

		// Another name changes nothing of that. Undo does.
		await page.EnterAsync("#device-name", "Feet");
		await page.UntilAsync(() => page.Host.Library["pedals"].Name == "Feet");
		Assert.True(page.Has("[data-about='deviceFile.routes']"));
		await page.PressAsync("Ctrl+z");
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.Host.Library["pedals"].Axes!["z"].Neutral?.Kind != NeutralKind.Min);
		await page.PassAsync(1000);
		Assert.False(page.Has("[data-about='deviceFile.routes']"));

		// It is so again.
		await page.PressAsync("Ctrl+y");
		await page.UntilAsync(() => page.Has("[data-about='deviceFile.routes']"));
	}

	[Fact]
	public async Task ALeverThatRestsElsewhere_ChangesTheRoutesThatShareItsBlend()
	{
		const string all = """{ "left": {}, "right": {}, "pedals": {} }""";
		await using var page = await OpenAsync(Following(all), WithSharedBlend(Following(all, "Racing")));
		await page.OpenProfileAsync("Flight");
		await page.ClickAsync("#tab-devices");
		await SelectAsync(page, "Left stick");

		await page.ChooseAsync($"#{ProblemField.RestId("left", "Slider1")}", "Unsigned, 0 to 1");
		await page.UntilAsync(() => page.Has("[data-about='deviceFile.routes']"));
		Assert.Equal("3 routes in Racing now behave differently, because an axis rests elsewhere in the library.", page.Text("[data-about='deviceFile.routes'] .toast-text"));
	}

	[Fact]
	public async Task UseTheLibrary_SaysWhatALeverInASharedBlendDoes()
	{
		var mine = WithSharedBlend(EditorProfiles.Change("Mine") with { Devices = Library });
		await using var page = await EditorPage.OpenAsync(new EditorHost(mine).WithLibrary(LibraryWithLever));
		await page.ClickAsync("#tab-devices");
		await SelectAsync(page, "Left stick");

		await page.ClickAsync("#device-use-library");
		await page.UntilAsync(() => page.Has(".toast[data-about=change]"));
		Assert.Equal("3 routes now behave differently.", Assert.Single(page.All(".toast .toast-text")).Text);

		await page.ClickAsync(".toast[data-about=change] .b");
		await page.UntilAsync(() => Source(page) == "Only in this profile");
		Assert.False(page.Has(".toast[data-about=change]"));
	}

	/// <summary>The notice has an Undo of its own, but that isn't the only way back.</summary>
	[Fact]
	public async Task UseTheLibrary_IsNotSaidAnymore_AfterCtrlZ()
	{
		var mine = WithSharedBlend(EditorProfiles.Change("Mine") with { Devices = Library });
		await using var page = await EditorPage.OpenAsync(new EditorHost(mine).WithLibrary(LibraryWithLever));
		await page.ClickAsync("#tab-devices");
		await SelectAsync(page, "Left stick");
		await page.ClickAsync("#device-use-library");
		await page.UntilAsync(() => page.Has(".toast[data-about=change]"));

		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => Source(page) == "Only in this profile");
		Assert.False(page.Has(".toast[data-about=change]"));
	}

	[Fact]
	public void ManyProfiles_AreSummedUp() =>
		Assert.Equal("2 routes in A, 1 route in B, 1 route in C and 5 in 2 other profiles now behave differently, because an axis rests elsewhere in the library.",
			LibraryText.ChangedRoutes([("A", 2), ("B", 1), ("C", 1), ("D", 4), ("E", 1)]));

	[Fact]
	public async Task AVersion_SaysWhetherTheLibraryHasChangedSince()
	{
		const string old = "20201220-100000-000";
		var profile = Following("""{ "left": {}, "right": { "name": "Mine" }, "pedals": {} }""");
		var host = new EditorHost(profile).WithLibrary(Library).WithVersion(old, profile with { Name = "First" });
		var kept = host.Store.KeepVersion("flight", BranchList.MainId, ProfileJson.Write(profile with { Name = "Second" }), "Kept");
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");

		// One from before the app noted what the library was.
		await ShowAsync(old);
		Assert.Equal("The device library is shared and not part of versions, so going back leaves it as it is.", page.Text("#ver-devices"));
		await ShowAsync(kept!.Version);
		Assert.False(page.Has("#ver-devices"));

		// The profile has its own name for the right stick, so that of the library is nothing to it.
		await ChangeAsync("right");
		Assert.False(page.Has("#ver-devices"));
		await ChangeAsync("left");
		Assert.Equal("The device library has changed since. It is shared and not part of versions, so going back leaves it as it is.", page.Text("#ver-devices"));

		async Task ShowAsync(string version)
		{
			await page.UntilAsync(() => page.Has($"#pf-version-{version}"));
			await page.ClickAsync($"#pf-version-{version}");
			await page.UntilAsync(() => page.Has("#ver-same") || page.Has(".ver-change"));
		}

		async Task ChangeAsync(string alias)
		{
			var library = page.Host.Library;
			page.Host.Store.WriteDeviceFile(DeviceLibrary.FileName, ProfileJson.Write(new DeviceFileDocument
			{
				FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = library.SetItem(alias, library[alias] with { Name = "Another" }),
			}));
			EditorSession.TellDeviceFile(page.Host.Services.Sessions, page.Host.Store, DeviceLibrary.FileName, null);
			await page.PassAsync(100);
		}
	}

	[Fact]
	public void Changes_OfWhatAProfileHasItself_HaveWords()
	{
		var before = Whole("""{ "left": {}, "right": { "buttons": { "18": { "name": "Mine" } }, "ui": { "pictures": [ { "id": "p" } ] } }, "pedals": { "from": "profile", "name": "Pedals" } }""");
		var after = Whole("""{ "left": { "ignored": true }, "right": { "buttons": { "18": { "name": "Mine" }, "6": null }, "ui": { "pictureOrder": ["b", "a"], "pictures": [ { "id": "p" }, { "id": "a", "removed": true } ] } }, "pedals": { "name": "Pedals" } }""");
		Assert.Equal(["Left stick, Ignored: no → yes", "Pedals, Settings: only in this profile → from the library",
				"Right stick, Button 6: as in the library → removed", "Right stick, Picture: as in the library → removed", "Right stick, Order of the pictures: as in the library → another order"],
			ProfileDiff.Compare(before, after).Select(change =>
			{
				var text = ChangeText.Of(after, before, change);
				return $"{text.Item}, {text.Setting}: {ChangeText.Value(before, change.Path, change.Before, change.After)} → {ChangeText.Value(after, change.Path, change.After, change.Before)}";
			}));

		static ProfileDocument Whole(string own) => FollowedDevices.Of(Following(own), Library);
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
