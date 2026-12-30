using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.LibraryPages;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The devices of the library that a profile doesn't have, those that it ignores, and a library that is gone.</summary>
public sealed class LibraryDevicesPageTests
{
	/// <summary>The same without the only route of the pedals, so that they needn't be in the profile.</summary>
	private static ProfileDocument WithoutPedals(ProfileDocument profile) => profile with { Routes = [..profile.Routes!.Value.Where(static route => route.Id != "seesaw")] };

	private static async Task<EditorPage> OpenConnectedAsync(ProfileDocument profile, ImmutableSortedDictionary<string, DeviceDto>? library)
	{
		var host = new EditorHost(profile).With(EditorProfiles.Connected);
		var page = await EditorPage.OpenAsync(library is null ? host : host.WithLibrary(library));
		await page.ClickAsync("#tab-devices");
		await page.UntilAsync(() => page.Has("[data-device^='hw/']"));
		return page;
	}

	private static PageElement Other(EditorPage page) => page.One("[data-device^='hw/']");

	[Fact]
	public async Task ADeviceOfTheLibrary_IsAddedWithoutAName()
	{
		await using var page = await OpenConnectedAsync(WithoutPedals(Following("""{ "left": {}, "right": {} }""")), Library.SetItem("pedals", Library["pedals"] with { Name = "My pedals" }));
		Assert.Equal(["Connected", "My pedals", "Pedals, in the library"], Cells(Other(page)).Take(3));
		await page.ClickAsync(Other(page));
		Assert.Equal("The library knows it as “My pedals”. Adding it brings its names and pictures.", page.Text("#device-known"));

		await page.ClickAsync("#device-add");
		Assert.False(page.Has("#devices-picker"));
		Assert.Equal("device/pedals", page.One("#device-details")["data-device"]);
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!.ContainsKey("pedals"));
		Assert.Equal(new DeviceDto(), page.Host.Stored("flight").Devices!["pedals"]);

		await page.PressAsync("Ctrl+z");
		Assert.Equal("My pedals", Cells(Other(page))[1]);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task AnIgnoredDevice_StaysInTheList_AndIsNotOffered(bool hasLibrary)
	{
		var profile = hasLibrary ? Following("""{ "left": {}, "right": {} }""") : EditorProfiles.Flight with { Devices = Library.Remove("pedals") };
		await using var page = await OpenConnectedAsync(WithoutPedals(profile), hasLibrary ? Library.Remove("pedals") : null);
		await page.ClickAsync(Other(page));
		Assert.False(page.Has("#device-known"));
		await page.ClickAsync("#device-ignore");
		Assert.Equal(["Ignored", "Pedals"], Cells(Other(page)).Take(2));
		Assert.Equal("Stop ignoring", page.Text("#device-ignore"));
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!.Values.Any(static entry => entry.Ignored));
		var (alias, ignored) = page.Host.Stored("flight").Devices!.Single(static entry => entry.Value.Ignored);
		Assert.Equal((3, "Pedals"), (page.Host.Stored("flight").Devices!.Count, ignored.Identities!["windows"].ProductName));

		// It is no device of the profile, and no other one can become it.
		Assert.False(page.Has($"[data-device='device/{alias}']"));
		await SelectAsync(page, "Right stick");
		await page.ClickAsync("#device-assign");
		Assert.DoesNotContain(page.All("[data-choice]"), static choice => choice.Text.Contains("Pedals", StringComparison.Ordinal));
		await page.PressAsync("Escape");

		// An edit of another device leaves it ignored, and so does opening the profile again.
		await page.EnterAsync("#device-name", "Side stick");
		await page.UntilAsync(() => (hasLibrary ? page.Host.Library : page.Host.Stored("flight").Devices!)["right"].Name == "Side stick");
		Assert.True(page.Host.Stored("flight").Devices![alias].Ignored);
		await page.ReloadAsync();
		await page.ClickAsync("#tab-devices");
		await page.UntilAsync(() => page.Has("[data-device^='hw/']"));
		Assert.Equal("Ignored", Cells(Other(page))[0]);

		await page.ClickAsync(Other(page));
		await page.ClickAsync("#device-ignore");
		Assert.Equal("Connected", Cells(Other(page))[0]);
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!.Count == 2);
	}

	[Fact]
	public async Task AnIgnoredDevice_CanBeAdded_AndIsNotIgnoredThen()
	{
		await using var page = await OpenConnectedAsync(WithoutPedals(Following("""{ "left": {}, "right": {}, "pedals": { "ignored": true } }""")), Library);
		Assert.Equal(["Ignored", "Pedals", "Pedals, in the library"], Cells(Other(page)).Take(3));
		await page.ClickAsync(Other(page));
		await page.ClickAsync("#device-add");
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!["pedals"] is { Ignored: false });
		Assert.Equal("Pedals", page.One("#device-details")["data-about"]);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task ADeviceThatTheLibraryLacks_BecomesAnother_AndItsRoutesFollow(bool isKnown)
	{
		// As if the profile were from another PC, whose library has the pedals by another id.
		var library = isKnown ? Library.Remove("pedals").Add("rudder", Library["pedals"]) : Library.Remove("pedals");
		await using var page = await OpenConnectedAsync(Following("""{ "left": {}, "right": {}, "pedals": { "axes": { "z": { "name": "Mine" } } } }"""), library);
		Assert.Equal(["No device", "pedals", "Not in the library"], Cells(page.One("[data-device='device/pedals']")).Take(3));
		await page.ClickAsync("[data-device='device/pedals']");
		Assert.True(page.Has("#device-lost"));
		Assert.False(page.Has("#device-remove"));

		await page.ClickAsync("#device-assign");
		Assert.Equal(["Pedals", isKnown ? "in the library, connected" : "connected, not in the library"], Cells(Assert.Single(page.All("[data-choice]"))));
		await page.ClickAsync("[data-choice]");
		var alias = isKnown ? "rudder" : "pedals";
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!.GetValueOrDefault(alias) is { Axes: not null } entry && (isKnown || entry.From == DeviceOrigin.Profile));
		var stored = page.Host.Stored("flight");
		Assert.Equal((3, "Mine"), (stored.Devices!.Count, stored.Devices[alias].Axes!["z"].Name));
		Assert.Equal(alias, Assert.IsType<DeviceAxisSourceDto>(Assert.IsType<AxisRouteDto>(stored.Routes!.Value.Single(static route => route.Id == "seesaw")).Source).Device);
		Assert.Equal($"device/{alias}", page.One("#device-details")["data-device"]);
		Assert.Equal("Connected", Cells(page.One($"[data-device='device/{alias}']"))[0]);
	}

	[Fact]
	public void APicker_HearsADeviceOfTheLibrary_ByItsNames_AndNoIgnoredOne()
	{
		var shared = new SharedDevices();
		SharedDevices.Use(shared);
		shared.Saved(DeviceLibrary.FileName, 1, new() { FormatVersion = 1, FileKind = DeviceFileDocument.DevicesFileKind, Devices = Library });
		var pedals = EditorProfiles.Connected.Devices.OrEmpty().Single(static device => device.ProductName == "Pedals");
		var heard = new HeardControl(new(1, 1, new(RuntimeControlKind.Axis, 0, (int)Axis.Z)), pedals);
		PickerItem? Hear(string own, Action<ProfileDocument>? after = null)
		{
			var work = new Workspace("flight", 1, shared.Whole(WithoutPedals(Following(own))));
			return PickerControls.Find(work, picked =>
			{
				after?.Invoke(picked.Apply(work.Document));
				return null;
			}).Hear!(EditorProfiles.Connected, heard);
		}

		ProfileDocument? then = null;
		var item = Hear("""{ "left": {}, "right": {} }""", document => then = document)!;
		Assert.Equal(("Seesaw", "Pedals, Z, not in this profile"), (item.Text, item.Sub));

		// It has a name, so none is asked for, and nothing but an empty entry comes into the profile.
		Assert.Null(item.Choose());
		Assert.Equal(new DeviceDto(), ProfileJson.Parse(ProfileJson.Write(then!)).Devices!["pedals"]);
		Assert.Null(Hear("""{ "left": {}, "right": {}, "pedals": { "ignored": true } }"""));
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
	public async Task AMissingLibrary_CanBeMadeAgain_AndItsDevicesWaitForHardware()
	{
		// The profile names the library of a PC that this one isn't.
		var host = new EditorHost(Following("""{ "left": {}, "right": { "name": "Side stick" }, "pedals": {} }""")).With(EditorProfiles.Connected);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-devices");
		Assert.True(page.Has("#library-missing"));
		Assert.False(page.Has("[data-device^='device/']"));

		await page.ClickAsync("#library-make");
		await page.UntilAsync(() => page.Has("[data-device='device/left']"));
		Assert.False(page.Has("#library-missing"));
		Assert.Empty(page.Host.Library);
		var rows = page.All(".dv").Where(static row => row.Text.Contains("Not in the library", StringComparison.Ordinal)).Select(Cells).ToList();
		Assert.Equal(["left", "pedals", "Side stick"], rows.Select(static cells => cells[1]).Order(StringComparer.OrdinalIgnoreCase));
		Assert.All(rows, static cells => Assert.Equal("No device", cells[0]));

		foreach (var (alias, name) in ((string, string)[])[("left", "Left"), ("right", "Right"), ("pedals", "Pedals")])
		{
			await page.ClickAsync($"[data-device='device/{alias}']");
			await page.ClickAsync("#device-assign");
			await page.ClickAsync(page.All("[data-choice]").Single(choice => Cells(choice)[0] == name));
			Assert.Equal("Connected", Cells(page.One($"[data-device='device/{alias}']"))[0]);
		}

		// Until then the profile has errors, and is only a draft.
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!.Values.All(static device => device.From == DeviceOrigin.Profile));
		Assert.Equal(["Left", "Pedals", "Side stick"], page.Host.Stored("flight").Devices!.Values.Select(static device => device.Name));
	}

	private const string Broken = """{ "formatVersion": 1, "fileKind": "devices", "devices": 1 }""";

	/// <summary>Another program deletes the library or breaks it.</summary>
	private static async Task LoseAsync(EditorPage page, bool isGone)
	{
		var path = Path.Combine(page.Host.Folder, DeviceLibrary.FileName);
		if (isGone)
		{
			File.Delete(path);
		}
		else
		{
			File.WriteAllText(path, Broken);
		}

		page.Host.Services.Sessions.NoticeFiles(page.Host.Store);
		await page.UntilAsync(() => !page.Has("[data-device='device/left']"));
	}

	private static string[] KeptFiles(EditorPage page) => [..Directory.GetFiles(Path.Combine(page.Host.Folder, "library-copies"), "unreadable-*").Select(File.ReadAllText)];

	/// <summary>The app has kept what the library was last, and the first button brings that back.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task ALibraryThatGoesAway_ComesBackFromItsCopy(bool isGone)
	{
		await using var page = await OpenAsync(Following("""{ "left": {}, "right": {}, "pedals": {} }"""));
		await LoseAsync(page, isGone);
		Assert.Contains(isGone ? "is missing" : "can’t be read", page.Text("#library-missing"), StringComparison.Ordinal);
		Assert.Equal(!isGone, page.Text("#library-missing").Contains(": something is wrong in line 1 of library.devices.json. Use the last copy of it, ", StringComparison.Ordinal));
		Assert.Equal(!isGone, page.Text("#library-missing").Contains("which. The damaged file is kept in the folder library-copies.", StringComparison.Ordinal));
		Assert.Contains("No pictures without the device library.", page.Text("#pictures"), StringComparison.Ordinal);
		Assert.False(page.Text("#devices-state").Contains("can’t be read", StringComparison.Ordinal));
		Assert.Equal(["library-copy", "library-make"], page.All("#library-missing button").Select(static button => button["id"]));
		Assert.StartsWith("Use the copy from today, ", page.Text("#library-copy"), StringComparison.Ordinal);

		// It asks first.
		await page.ClickAsync("#library-copy");
		Assert.StartsWith("The device library becomes what it was today, ", page.Text("#library-missing > span"), StringComparison.Ordinal);
		Assert.Equal(["library-copy-yes", "library-copy-no"], page.All("#library-missing button").Select(static button => button["id"]));
		Assert.Equal("library-copy-yes", page.FocusedId);
		await page.ClickAsync("#library-copy-no");
		Assert.Equal("library-copy", page.FocusedId);
		Assert.Equal(isGone ? null : Broken, OnDisk(page));

		await UseAsync(page);
		Assert.Equal(isGone ? [] : [Broken], KeptFiles(page));
		await UndoAsync(page, isGone);

		// Not once the library was changed.
		await UseAsync(page);
		await SelectAsync(page, "Right stick");
		await page.EnterAsync("#device-name", "Side stick");
		await page.UntilAsync(() => page.Host.Library["right"].Name == "Side stick");
		await page.ClickAsync(Undo);
		Assert.Equal(TooLate, page.Text(Notice));
		Assert.Equal("Side stick", page.Host.Library["right"].Name);
	}

	private const string Notice = "[data-about=libraryRenewed] .toast-text";
	private const string Undo = "[data-about=libraryRenewed] .toast-actions .b";
	private const string TooLate = "This can’t be undone: The device library was changed since, so it stays as it is.";

	private static string? OnDisk(EditorPage page) =>
		Path.Combine(page.Host.Folder, DeviceLibrary.FileName) is var path && File.Exists(path) ? File.ReadAllText(path) : null;

	private static async Task UseAsync(EditorPage page)
	{
		await page.ClickAsync("#library-copy");
		await page.ClickAsync("#library-copy-yes");
		await page.UntilAsync(() => page.Has("[data-device='device/left']"));
		Assert.False(page.Has("#library-missing"));
		Assert.StartsWith("The device library is now the copy from today, ", page.Text(Notice), StringComparison.Ordinal);
		Assert.Equal(Library.Values.Select(static device => device.Name), page.Host.Library.Values.Select(static device => device.Name));
		Assert.True(page.One("#undo").IsDisabled);
	}

	/// <summary>With Undo in the notice. Then everything is as it was, and the copy is offered again.</summary>
	private static async Task UndoAsync(EditorPage page, bool isGone)
	{
		await page.ClickAsync(Undo);
		await page.UntilAsync(() => page.Has("#library-copy"));
		Assert.Equal(isGone ? null : Broken, OnDisk(page));
		Assert.Empty(KeptFiles(page));
		Assert.False(page.Has(Notice));
		Assert.False(page.Has("[data-device='device/left']"));
	}

	/// <summary>One press on the wrong button must not cost the copy.</summary>
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task ANewLibrary_CanBeUndone_AndTheCopyUsed(bool isGone)
	{
		await using var page = await OpenAsync(Following("""{ "left": {}, "right": {}, "pedals": {} }"""));
		await LoseAsync(page, isGone);
		await MakeAsync();
		Assert.Equal(isGone ? [] : [Broken], KeptFiles(page));
		await UndoAsync(page, isGone);
		await UseAsync(page);
		await UndoAsync(page, isGone);

		// Not once the library was changed.
		await MakeAsync();
		page.Host.EditElsewhere(static _ => Library);
		await page.ClickAsync(Undo);
		Assert.Equal(TooLate, page.Text(Notice));
		Assert.Equal(Library.Count, page.Host.Library.Count);

		async Task MakeAsync()
		{
			await page.ClickAsync("#library-make");
			await page.UntilAsync(() => page.Has("[data-device='device/left']"));
			Assert.Equal("The device library is new and empty.", page.Text(Notice));
			Assert.Empty(page.Host.Library);
		}
	}

	/// <summary>An empty library would be worse than none for a profile that has all of it.</summary>
	[Fact]
	public async Task AProfileFromBefore_IsOnlyOfferedTheCopy()
	{
		var host = new EditorHost(Following(null)).WithLibrary(Library);
		var folder = Directory.CreateDirectory(Path.Combine(host.Folder, "library-copies")).FullName;
		File.Move(Path.Combine(host.Folder, DeviceLibrary.FileName), Path.Combine(folder, "20201229-120000-000.json"));
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-devices");
		Assert.Equal(["library-copy"], page.All("#library-missing button").Select(static button => button["id"]));
		Assert.StartsWith("Use the copy from 29 Dec 2020, ", page.Text("#library-copy"), StringComparison.Ordinal);
		await page.ClickAsync("#library-copy");
		Assert.StartsWith("The device library becomes what it was on 29 Dec 2020, ", page.Text("#library-missing > span"), StringComparison.Ordinal);
	}

	/// <summary>Then only the user can repair it, and nothing is offered that would replace it.</summary>
	[Fact]
	public async Task ABrokenLibraryWithoutACopy_IsSaid()
	{
		var host = new EditorHost(Following("""{ "left": {}, "right": {}, "pedals": {} }"""));
		File.WriteAllText(Path.Combine(host.Folder, DeviceLibrary.FileName), Broken);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-devices");
		Assert.False(page.Has("#library-missing"));
		Assert.Contains("can’t be read", page.Text("#devices-state"), StringComparison.Ordinal);
	}
}
