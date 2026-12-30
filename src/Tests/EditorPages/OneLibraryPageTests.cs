using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.LibraryPages;

namespace SharpSticks.Tests.EditorPages;

/// <summary>
/// One device library for all profiles of a PC, whatever its file is called. The folder is one from before the library: two profiles
/// follow a device file with a name of its own, and a third one has its devices itself, but follows the file on its other branch.
/// </summary>
public sealed class OneLibraryPageTests
{
	private const string FileName = "My devices.devices.json";

	private static EditorHost FolderFromBefore(string? text = null)
	{
		var third = EditorProfiles.Change("Third") with { Devices = Library.SetItem("right", Library["right"] with { Name = "My stick", Buttons = null }) };
		var host = new EditorHost(third, Old("Flight"), Old("Training"));
		File.WriteAllText(PathIn(host), text ?? ProfileJson.Write(new DeviceFileDocument
		{
			FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = Library.Remove("pedals"),
		}));
		host.Store.CreateBranch("third", BranchList.MainId, "Shared", ProfileJson.Write(Old("Third")));
		return host;

		static ProfileDocument Old(string name) => EditorProfiles.Change(name) with { DeviceFile = FileName, Devices = null };
	}

	private static string PathIn(EditorHost host) => Path.Combine(host.Folder, FileName);
	private static string[] DeviceFiles(EditorHost host) => [..Directory.GetFiles(host.Folder, "*.devices.json").Select(static path => Path.GetFileName(path))];

	private static async Task<EditorPage> OpenAsync(EditorHost host)
	{
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-devices");
		return page;
	}

	[Fact]
	public async Task FromTheLibrary_IsTheFileThatTheOthersFollow()
	{
		await using var page = await OpenAsync(FolderFromBefore());
		var others = Others(page.Host);
		var library = File.ReadAllText(PathIn(page.Host));
		await SelectAsync(page, "My stick");
		Assert.Contains("The library has this device too", page.Text("#device-shared"), StringComparison.Ordinal);

		await page.ChooseAsync("#device-source", "From the library");
		await page.UntilAsync(() => page.Host.Stored("third").DeviceFile is not null);
		Assert.Equal((FileName, "From the library", "Changes also apply to Flight and Training."), (page.Host.Stored("third").DeviceFile, Source(page), page.Text("#device-shared")));
		Assert.Equal([FileName], DeviceFiles(page.Host));
		Assert.Equal(library, File.ReadAllText(PathIn(page.Host)));
		Assert.Equal(others, Others(page.Host));
	}

	[Fact]
	public async Task SaveToTheLibrary_IsTheSameFile()
	{
		await using var page = await OpenAsync(FolderFromBefore());
		var others = Others(page.Host);
		await SelectAsync(page, "Pedals");
		Assert.Equal("The library does not have this device yet.", page.Text("#device-shared"));

		await page.ClickAsync("#device-save");
		await page.UntilAsync(() => page.Host.Store.ReadDeviceFile(FileName).Devices!.ContainsKey("pedals"));
		await page.UntilAsync(() => page.Host.Stored("third").DeviceFile is not null);
		Assert.Equal(FileName, page.Host.Stored("third").DeviceFile);
		Assert.Equal([FileName], DeviceFiles(page.Host));
		Assert.Equal(Library.Keys, page.Host.Store.ReadDeviceFile(FileName).Devices!.Keys);
		Assert.Equal(others, Others(page.Host));
	}

	/// <summary>
	/// The only profile that follows the file goes back to a version from before that, and another one never did. No profile names the
	/// file then, and it is the library all the same.
	/// </summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task AFileThatNoProfileNames_IsStillTheLibrary(bool goesBack)
	{
		const string before = "20201220-100000-000";
		var own = EditorProfiles.Flight with { Devices = Library.SetItem("right", Library["right"] with { Name = "My stick" }) };
		var host = goesBack ? new EditorHost(EditorProfiles.Flight with { DeviceFile = FileName, Devices = null }).WithVersion(before, own) : new EditorHost(own);
		File.WriteAllText(PathIn(host), ProfileJson.Write(new DeviceFileDocument
		{
			FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = Library,
		}));
		var library = File.ReadAllText(PathIn(host));
		await using var page = await EditorPage.OpenAsync(host);
		if (goesBack)
		{
			await page.ClickAsync("#tab-profile");
			await page.UntilAsync(() => page.Has($"#pf-version-{before}"));
			await page.ClickAsync($"#pf-version-{before}");
			await page.UntilAsync(() => !page.One("#pf-back").IsDisabled);
			await page.ClickAsync("#pf-back");
			await page.UntilAsync(() => page.Host.Stored("flight").DeviceFile is null);
			Assert.Equal("“Default” has its own devices and doesn’t follow the library.", page.Text(OwnDevices));
			await page.ClickAsync("[data-about=ownDevices] .b");
			Assert.False(page.Has(OwnDevices));
			Assert.True(page.Has("#devices-list"));
		}

		Assert.Equal(ProfileJson.Write(own), ProfileJson.Write(page.Host.Stored("flight")));
		await page.ClickAsync("#tab-devices");
		await SelectAsync(page, "My stick");
		Assert.Equal("Only in this profile", Source(page));
		Assert.Contains("The library has this device too", page.Text("#device-shared"), StringComparison.Ordinal);
		Assert.False(page.Has("#device-save"));

		await page.ChooseAsync("#device-source", "From the library");
		await page.UntilAsync(() => page.Host.Stored("flight").DeviceFile is not null);
		Assert.Equal((FileName, "My stick"), (page.Host.Stored("flight").DeviceFile, page.Host.Stored("flight").Devices!["right"].Name));
		Assert.Equal([FileName], DeviceFiles(page.Host));
		Assert.Equal(library, File.ReadAllText(PathIn(page.Host)));
	}

	private const string OwnDevices = "[data-about=ownDevices] .toast-text";

	/// <summary>What the library knows of the stick and the profile doesn't: named, and there after "Use the library". What both have stays as it was.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task WhatIsMissingHere_IsNamed_AndComesWithTheLibrary(bool usesSelect)
	{
		var axes = Library["right"].Axes!;
		var known = DevicePictures.With(Library["right"] with
		{
			Axes = axes.SetItem("z", axes["z"] with { Neutral = new() { Kind = NeutralKind.Min } }),
			Groups = ProfileJson.Parse(
				"""
				{ "formatVersion": 1, "id": "groups", "devices": { "right": { "groups": {
				  "wheel": { "kind": "wheel", "name": "Wheel", "parts": { "up": { "button": 13 }, "down": { "button": 14 } } },
				  "other": { "kind": "wheel", "name": "Other wheel", "parts": { "up": { "button": 15 }, "down": { "button": 16 } } } } } } }
				""").Devices!["right"].Groups,
		}, [new() { Id = "p1", File = new string('a', 64) + ".webp", Name = "Front", Width = 800, Height = 600 }]);
		await using var page = await OpenAsync(FolderFromBefore(TextOf(Library.SetItem("right", known))));
		var library = page.Host.Store.ReadDeviceFile(FileName);
		await SelectAsync(page, "My stick");
		Assert.Equal("The library has this device too, with 2 groups, 1 resting position, 3 names and 1 picture that are missing here.", page.Text("#device-shared"));

		if (usesSelect)
		{
			await page.ChooseAsync("#device-source", "From the library");
			Assert.Equal("From the library", Source(page));
		}
		else
		{
			await page.ClickAsync("#device-use-library");
			Assert.Equal(("From the library", "device-source"), (Source(page), page.FocusedId));
		}

		Assert.Equal(["Device name: Right stick → My stick"], page.All(".lib-own-text").Select(static line => line.Text));
		Assert.Equal("2 routes now behave differently.", page.Text(".toast[data-about=change] .toast-text"));
		await page.UntilAsync(() => page.Host.Stored("third").DeviceFile is not null);
		var own = page.Host.Stored("third").Devices!;
		Assert.Equal(TextOf(Library.SetItem("right", known with { Name = "My stick" })), TextOf(Library.SetItem("right", DeviceLibrary.Whole(library.Devices, own)["right"])));
		Assert.Equal(DeviceOrigin.Profile, own["left"].From);
		Assert.Equal(TextOf(library.Devices!), TextOf(page.Host.Store.ReadDeviceFile(FileName).Devices!));

		await page.ClickAsync(".toast[data-about=change] .b");
		Assert.Equal("Only in this profile", Source(page));
		Assert.False(page.Has(".toast[data-about=change]"));
		await page.UntilAsync(() => page.Host.Stored("third").DeviceFile is null);
		Assert.Null(page.Host.Stored("third").Devices!["right"].Groups);
	}

	[Fact]
	public async Task WithNothingMissing_TheSettingsAreTheSame_OrOthers()
	{
		await using var page = await OpenAsync(FolderFromBefore());
		await SelectAsync(page, "Left stick");
		Assert.Equal("The library has this device too, with the same settings.", page.Text("#device-shared"));

		await page.EnterAsync("#device-name", "Mine");
		Assert.Equal("The library has this device too, with other settings.", page.Text("#device-shared"));
		await page.ClickAsync("#device-use-library");
		await page.UntilAsync(() => page.Host.Stored("third").DeviceFile is not null);
		Assert.Equal(("Mine", null), (page.Host.Stored("third").Devices!["left"].Name, page.Host.Stored("third").Devices!["left"].Buttons));
	}

	/// <summary>From before, when following the library removed whatever the profile lacked. Nobody can tell that from what somebody has removed.</summary>
	[Fact]
	public async Task WhatIsRemovedHere_ComesBackAtOnce_IfItIsMuch()
	{
		await using var page = await LibraryPages.OpenAsync(Following("""
			{ "left": { "buttons": { "1": null, "2": null, "11": null } }, "pedals": {},
			  "right": { "name": "Mine", "buttons": { "1": null, "6": null, "18": null }, "axes": { "z": { "name": null } } } }
			"""));
		await SelectAsync(page, "Left stick");
		Assert.Equal((3, false), (page.All(".lib-own-line").Count, page.Has("#own-drop-removed")));

		await SelectAsync(page, "Mine");
		Assert.Equal(5, page.All(".lib-own-line").Count);
		await page.ClickAsync("#own-drop-removed");
		Assert.Equal(["Device name: Right stick → Mine"], page.All(".lib-own-text").Select(static line => line.Text));
		Assert.Equal("own-drop-0", page.FocusedId);
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!["right"] is { Name: "Mine", Buttons: null, Axes: null, Removed: null });

		await page.PressAsync("Ctrl+z");
		Assert.Equal(5, page.All(".lib-own-line").Count);
	}

	[Fact]
	public async Task AVersionWithItsOwnDevices_IsNotSaidAnymore_AfterUndo()
	{
		const string before = "20201220-100000-000";
		await using var page = await EditorPage.OpenAsync(new EditorHost(Following("""{ "left": {}, "right": {}, "pedals": {} }""")).WithLibrary(Library));
		page.Host.WithVersion(before, EditorProfiles.Flight);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has($"#pf-version-{before}"));
		await page.ClickAsync($"#pf-version-{before}");
		await page.UntilAsync(() => !page.One("#pf-back").IsDisabled);
		await page.ClickAsync("#pf-back");
		await page.UntilAsync(() => page.Has(OwnDevices));

		await page.PressAsync("Ctrl+z");
		Assert.False(page.Has(OwnDevices));
		await page.UntilAsync(() => page.Host.Stored("flight").DeviceFile is not null);
	}

	[Fact]
	public async Task ABranchWithItsOwnDevices_IsSaid_IfTheOneBeforeFollowed()
	{
		await using var page = await OpenAsync(FolderFromBefore());
		await SwitchAsync(page, "Shared");
		Assert.False(page.Has(OwnDevices));

		await page.ClickAsync("#tab-routes");
		await SwitchAsync(page, "Default");
		Assert.Equal("“Default” has its own devices and doesn’t follow the library.", page.Text(OwnDevices));

		// It isn't true there anymore.
		await SwitchAsync(page, "Shared");
		Assert.False(page.Has(OwnDevices));
		await SwitchAsync(page, "Default");
		await page.ClickAsync("[data-about=ownDevices] .b");
		Assert.True(page.Has("#devices-list"));

		static async Task SwitchAsync(EditorPage page, string name)
		{
			await page.ClickAsync("#branch");
			await page.ClickAsync(page.All("#branch-dialog .row").First(row => row.Text.StartsWith(name, StringComparison.Ordinal)));
			await page.UntilAsync(() => page.Text("#branch") == name);
		}
	}

	private static string TextOf(ImmutableSortedDictionary<string, DeviceDto> devices) => ProfileJson.Write(new DeviceFileDocument
	{
		FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = devices,
	});

	/// <summary>Nothing is made beside it or in its place, because the others would lose their devices.</summary>
	[Theory]
	[InlineData("""{ "formatVersion": 1, "fileKind": "devices", "devices": 1 }""")]
	[InlineData("{ half of")]
	public async Task AFileThatCantBeRead_IsStillTheLibrary(string text)
	{
		await using var page = await OpenAsync(FolderFromBefore(text));
		await SelectAsync(page, "My stick");
		await page.ClickAsync("#device-save");
		await page.UntilAsync(() => page.Has("[data-about=device-source] .toast-text"));
		Assert.StartsWith("The device library can’t be read: ", page.Text("[data-about=device-source] .toast-text"), StringComparison.Ordinal);
		Assert.Equal([FileName], DeviceFiles(page.Host));
		Assert.Equal(text, File.ReadAllText(PathIn(page.Host)));
		Assert.Null(page.Host.Stored("third").DeviceFile);
	}

	private static string Others(EditorHost host) => $"{host.Store.Read("flight")}{host.Store.Read("training")}";
}
