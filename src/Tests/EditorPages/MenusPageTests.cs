using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>
/// The menus of a right-click on the page: that each kind of row has the entries it should, and that they do what they say.
/// How entries are made of the controls of the page is in <see cref="MenusTests"/>.
/// </summary>
public sealed class MenusPageTests
{
	private static PageElement Row(EditorPage page, string rows, string text) => page.All(rows).First(row => row.Text.Contains(text, StringComparison.Ordinal));
	private static bool IsOn(EditorPage page, string selector) => page.One(selector).HasClass("on");

	private static async Task CloseAsync(EditorPage page)
	{
		await page.PressAsync("Escape");
		Assert.False(page.Has("#menu"));
	}

	private static async Task AssertAsksAsync(EditorPage page, string picker = "#picker")
	{
		Assert.False(page.Has("#menu"));
		Assert.True(page.Has(picker));
		await page.PressAsync("Escape");
		Assert.False(page.Has(picker));
	}

	[Fact]
	public async Task AMode()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		int Modes() => page.All("[data-mode]").Count;

		Assert.Equal(["Add child mode", "Rename [F2] (Main keeps its name.)"], await page.MenuAsync("[data-mode=main]"));
		Assert.True(page.HasTakenKey);
		// A dimmed entry does nothing, and the menu stays.
		await page.ChooseInMenuAsync("Rename");
		Assert.True(page.Has("#menu"));
		await CloseAsync(page);
		Assert.Equal("mode-tree", page.FocusedId);

		Assert.Equal(["Add child mode", "Rename [F2]", "Change its button…", "Go to its button", "/ Delete mode"], await page.MenuAsync("[data-mode=gimbals-fine]"));
		Assert.True(IsOn(page, "[data-mode=gimbals-fine]"));
		await page.ChooseInMenuAsync("Rename");
		Assert.Equal("mode-name", page.FocusedId);
		Assert.True(page.IsSelected("#mode-name"));

		var before = Modes();
		await page.MenuAsync("[data-mode=landing]");
		await page.ChooseInMenuAsync("Add child mode");
		Assert.Equal(before + 1, Modes());
		await page.MenuAsync("[data-mode].on");
		await page.ChooseInMenuAsync("Delete mode");
		Assert.Equal(before, Modes());

		await page.MenuAsync("[data-mode=gimbals-fine]");
		await page.ChooseInMenuAsync("Change its button…");
		await AssertAsksAsync(page);
	}

	[Fact]
	public async Task ARoute()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		const string yaw = "main [data-route=yaw]";
		const string selected = "main .rt-row.on";
		await page.ClickAsync("[data-mode=gimbals]");

		Assert.Equal(["Go to input", "Go to output", "Go to it in Main", "/ Override [Enter]", "Block here"], await page.MenuAsync(yaw));
		await page.ChooseInMenuAsync("Block here");
		Assert.Contains("Blocked", page.Text(selected), StringComparison.Ordinal);
		Assert.Equal(["Go to input", "/ Unblock"], await page.MenuAsync(selected));
		await page.ChooseInMenuAsync("Unblock");
		Assert.DoesNotContain("Blocked", page.Text(yaw), StringComparison.Ordinal);

		await page.MenuAsync(yaw);
		await page.ChooseInMenuAsync("Override");
		Assert.False(page.One(selected).HasClass("inh"));
		Assert.Equal(["Go to input", "Go to output", "/ Change input…", "Change output…", "/ Block here", "Back to inherited [Delete]"], await page.MenuAsync(selected));
		await page.ChooseInMenuAsync("Back to inherited");
		Assert.True(page.One(yaw).HasClass("inh"));

		await page.ClickAsync("[data-mode=main]");
		Assert.Equal(["Go to input", "Go to output", "/ Change input…", "Change output…", "/ Delete [Delete]"], await page.MenuAsync(yaw));
		await page.ChooseInMenuAsync("Change output…");
		await AssertAsksAsync(page);
		await page.MenuAsync(yaw);
		await page.ChooseInMenuAsync("Go to input");
		Assert.True(IsOn(page, "#tab-inputs"));
		Assert.Contains("Twist", page.Text("#controls .row.on"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheKeys_OpenItForTheSelectedRow_AndGoThroughIt()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		string? Chosen() => page.All("#menu .menu-item.on").SingleOrDefault()?.One(".nm").Text;
		await page.ClickAsync("main [data-route=yaw]");
		await page.PressAsync("Shift+F10");
		Assert.Equal(5, page.Menu.Length);
		Assert.Null(Chosen());

		foreach (var (key, chosen) in new[]
		{
			("ArrowDown", "Go to input"), ("ArrowUp", "Delete"), ("Home", "Go to input"), ("End", "Delete"), ("c", "Change input…"), ("c", "Change output…"),
		})
		{
			await page.PressAsync(key);
			Assert.Equal((key, chosen), (key, Chosen()));
		}

		Assert.Equal(page.One("#menu .menu-item.on").Id, page.One("#menu")["aria-activedescendant"]);
		// The letters went to the menu and not to the filter of the list.
		Assert.False(page.Has("#routes-filter"));
		await page.PressAsync("Tab");
		Assert.False(page.Has("#menu"));
		Assert.Equal("routes-list", page.FocusedId);

		await page.PressAsync("ContextMenu", "Shift", "Shift");
		Assert.True(page.Has("#menu"));
		Assert.False(page.Has(".search-back"));
		await page.PressAsync("g", "Enter");
		Assert.Contains("Twist", page.Text("#controls .row.on"), StringComparison.Ordinal);

		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("main [data-route=yaw]");
		await page.PressAsync("Shift+F10", "End", "Enter");
		Assert.False(page.Has("main [data-route=yaw]"));
		// The keys go on in the list.
		Assert.Equal("routes-list", page.FocusedId);
	}

	[Fact]
	public async Task AClickBesideIt_OnlyClosesIt_AndARightClickOpensTheNextOne()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.MenuAsync("main [data-route=fire]");
		await page.ClickAsync("#menu-back");
		Assert.False(page.Has("#menu"));
		Assert.True(IsOn(page, "main [data-route=fire]"));

		await page.MenuAsync("main [data-route=fire]");
		await page.MenuAsync("main [data-route=center]");
		Assert.Single(page.All("#menu"));
		Assert.True(IsOn(page, "main [data-route=center]"));
	}

	[Theory]
	[InlineData("#nmIn")]
	[InlineData("header")]
	[InlineData("#routes-scroll")]
	public async Task WhereThereIsNoMenu_TheBrowserShowsItsOwn(string selector)
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("main [data-route=yaw]");
		Assert.Empty(await page.MenuAsync(selector));
		Assert.False(page.HasTakenKey);
	}

	[Fact]
	public async Task InputsAndOutputs()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		PageElement Control(string text) => Row(page, "#controls .row.ctl", text);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(".ctl-devices [data-device='Right stick']");

		Assert.Equal(["Add route in Main", "Merge with another axis…", "Split into two halves…", "Rename [F2]", "/ Part of a stick…", "Add zones"], await page.MenuAsync(Control("Twist")));
		await page.ChooseInMenuAsync("Rename");
		Assert.Equal("control-name", page.FocusedId);
		await page.PressAsync("Escape");
		Assert.Equal(["Add route in Main", "Rename [F2]", "/ Part of a hat, trigger or wheel…", "Button as state"], await page.MenuAsync(Control("Trigger")));
		Assert.Equal("Add route in Main [Enter]", (await page.MenuAsync(Control("No route")))[0]);
		await page.ChooseInMenuAsync("Add route in Main");
		await AssertAsksAsync(page);

		await page.ClickAsync("#tab-outputs");
		Assert.Equal(["Add route in Main", "Rename [F2]"], await page.MenuAsync(Control("Yaw")));
	}

	[Fact]
	public async Task AState()
	{
		const string zone = """ "type": "axisZone", "settings": { "axis": { "kind": "axis", "device": "right", "axis": "z" }, "min": """;
		await using var page = await EditorPage.OpenAsync(Change("States",
			$$""" "computed": { "used": { "name": "Twisted right", {{zone}} 0.2, "max": 1 } }, "free": { "name": "Twisted left", {{zone}} -1, "max": -0.2 } } } """,
			"""{ "kind": "button", "id": "high", "layer": "main", "source": { "kind": "computed", "source": "used" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 30 } }"""));
		await page.ClickAsync("#tab-states");

		Assert.Equal("/ Remove state (It is still used.)", (await page.MenuAsync(Row(page, "#controls .row.ctl", "Twisted right")))[^1]);
		Assert.Equal("/ Remove state", (await page.MenuAsync(Row(page, "#controls .row.ctl", "Twisted left")))[^1]);
		await page.ChooseInMenuAsync("Remove state");
		Assert.Contains("Twisted right", Assert.Single(page.All("#controls .row.ctl")).Text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ADevice()
	{
		var host = new EditorHost(Flight).With(Connected with
		{
			Devices = Connected.Devices!.Value.Add(new() { ProductName = "Rudder", ProductGuid = new("00000004-0000-0000-0000-504944564944"), InstanceGuid = new("00000004-0000-0000-0000-000000000001"), Axes = [Axis.X], Number = 3 }),
			Outputs = Connected.Outputs!.Value.Add(new() { DeviceId = 2, Status = OutputSlotStatus.Free, Axes = [Axis.X], ButtonCount = 32 }),
		});
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-devices");
		await page.UntilAsync(() => page.All("#devices-list .dv").Any(static row => row.Text.Contains("Rudder", StringComparison.Ordinal)));
		Task<string[]> MenuAsync(string device) => page.MenuAsync(Row(page, "#devices-list .dv", device));

		Assert.Equal(
			["Show inputs [Enter]", "Route everything…", "Rename [F2]", "Assign to another device…", "/ Add hat switch", "Add button with stages", "Add scroll wheel", "/ Save to the library", "Remove from profile (Something in this profile still uses it.)"],
			await MenuAsync("Right stick"));
		await CloseAsync(page);
		Assert.Equal("devices-list", page.FocusedId);
		await MenuAsync("Right stick");
		await page.ChooseInMenuAsync("Rename");
		Assert.Equal("device-name", page.FocusedId);
		await MenuAsync("Right stick");
		await page.ChooseInMenuAsync("Assign to another device…");
		await AssertAsksAsync(page, "#devices-picker");
		await MenuAsync("Left stick");
		await page.ChooseInMenuAsync("Show inputs");
		Assert.True(IsOn(page, "#tab-inputs"));
		Assert.Contains("Left stick", page.Text(".ctl-devices .on"), StringComparison.Ordinal);
		await page.ClickAsync("#tab-devices");

		Assert.Equal(["Add to profile… [Enter]", "Use as existing device…", "/ Ignore"], await MenuAsync("Rudder"));
		await page.ChooseInMenuAsync("Use as existing device…");
		await AssertAsksAsync(page, "#devices-picker");
		await MenuAsync("Rudder");
		await page.ChooseInMenuAsync("Add to profile…");
		await page.PressAsync("Enter");
		Assert.Equal("Remove from profile", (await MenuAsync("Rudder"))[^1]);
		await page.ChooseInMenuAsync("Remove from profile");
		Assert.Equal("Add to profile… [Enter]", (await MenuAsync("Rudder"))[0]);

		Assert.Equal(["Show outputs [Enter]", "Rename [F2]", "Assign to another device…", "/ Remove from profile (Its outputs are still used or named.)"],
			await MenuAsync("vJoy 1"));
		await page.ChooseInMenuAsync("Show outputs");
		Assert.True(IsOn(page, "#tab-outputs"));
		await page.ClickAsync("#tab-devices");
		Assert.Equal(["Add to profile… [Enter]"], await MenuAsync("vJoy device 2"));
		Assert.Equal(["Show inputs", "Show outputs"], await MenuAsync("Mouse"));
	}

	private const string First = "20201220-100000-000";
	private const string Second = "20201221-110000-000";
	private const string Last = "20201222-120000-000";

	private static async Task<EditorPage> OpenVersionsAsync()
	{
		var before = Change("Versions");
		var now = before with { Name = "Third" };
		var page = await EditorPage.OpenAsync(new EditorHost(now).WithVersion(First, before with { Name = "First" }).WithVersion(Second, before).WithVersion(Last, now));
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has(Version(First)));
		return page;
	}

	private static string Version(string id) => $"#pf-version-{id}";

	/// <summary>What it says is only known when the version is there.</summary>
	private static async Task<string[]> VersionMenuAsync(EditorPage page, string version)
	{
		await page.MenuAsync(version);
		await page.UntilAsync(() => page.Menu.Length > 0 && !page.Menu.Any(static entry => entry.Contains("isn’t known", StringComparison.Ordinal)));
		return page.Menu;
	}

	[Fact]
	public async Task AVersion()
	{
		await using var page = await OpenVersionsAsync();
		Assert.Equal(["Save version…", "New branch…"], await page.MenuAsync("[data-menu-of=now]"));
		await page.ChooseInMenuAsync("Save version…");
		Assert.Equal("pf-version-name", page.FocusedId);
		await page.PressAsync("Escape");

		Assert.Equal(
			["Compare with the previous version", "Compare with now [C]", "/ Go back to this version (It is the same as now.)", "Branch from here…", "New profile from it…", "Rename [F2]", "/ Delete"],
			await VersionMenuAsync(page, Version(Last)));
		Assert.Contains("Go back to this version", (await VersionMenuAsync(page, Version(Second)))[2], StringComparison.Ordinal);
		await page.ChooseInMenuAsync("Compare with now");
		Assert.Equal(("now", "pf-versions"), (page.One("#ver-compare").Value, page.FocusedId));
		Assert.Equal(["Compare with the previous version [C]", "Compare with now"], (await VersionMenuAsync(page, Version(Second)))[..2]);
		await page.ChooseInMenuAsync("Compare with the previous version");
		Assert.Equal("previous", page.One("#ver-compare").Value);

		await VersionMenuAsync(page, Version(Second));
		await page.ChooseInMenuAsync("Rename");
		Assert.Equal("ver-name", page.FocusedId);
		await VersionMenuAsync(page, Version(Second));
		await page.ChooseInMenuAsync("New profile from it…");
		await AssertAsksAsync(page, "[role=dialog]");
		await VersionMenuAsync(page, Version(Second));
		await page.ChooseInMenuAsync("Go back to this version");
		await page.UntilAsync(() => !page.One("#undo").IsDisabled);
		await page.ClickAsync("#undo");

		await page.ClickAsync(Version(Second));
		await page.PressAsync("Shift+ArrowDown");
		Assert.True(page.Has("#version-range"));
		Assert.Equal(["Merge into one"], await page.MenuAsync(Version(First)));
		Assert.True(page.Has("#version-range"));
		await CloseAsync(page);
		await page.PressAsync("Shift+F10");
		Assert.Equal(["Merge into one"], page.Menu);
		await CloseAsync(page);
		Assert.Contains("Rename [F2]", await VersionMenuAsync(page, Version(Last)));
		Assert.False(page.Has("#version-range"));
	}

	[Fact]
	public async Task ABranch()
	{
		await using var page = await OpenVersionsAsync();
		await VersionMenuAsync(page, Version(Last));
		await page.ChooseInMenuAsync("Branch from here…");
		Assert.Equal("branch-input", page.FocusedId);
		await page.FillAsync("#branch-input", "Night");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Text("#branch") == "Night" && page.Has(".pf-branch"));

		// This window shows Night now, and Default still runs.
		Assert.Equal(["Compare with now", "/ Switch to Default", "Branch from here…", "New profile from it…", "Rename [F2]", "/ Delete branch… (It is the branch that runs.)"], await VersionMenuAsync(page, ".pf-branch"));
		await page.ChooseInMenuAsync("Switch to Default");
		await page.UntilAsync(() => page.Text("#branch") == "Default" && page.Has(".pf-branch"));
		var other = await VersionMenuAsync(page, ".pf-branch");
		Assert.Equal(("/ Switch to Night", "/ Delete branch…"), (other[1], other[^1]));
		await page.ChooseInMenuAsync("Rename");
		Assert.Equal("br-name", page.FocusedId);
		await VersionMenuAsync(page, ".pf-branch");
		await page.ChooseInMenuAsync("Delete branch…");
		Assert.True(page.Has("#br-remove-yes"));
	}

	private const string LabelsAll = "All labels", LabelsUsed = "Labels with a route", LabelsPointed = "Labels when pointed at";

	/// <summary>A zone of a button, one of an axis whose label was moved, and one without a control.</summary>
	private static async Task<EditorPage> OpenPictureAsync(bool isLabelMoved = false)
	{
		static PictureZone Zone(string id, double x) => new() { Id = id, X = x, Y = 0.2, Width = 0.06, Height = 0.06 };
		var page = await EditorPage.OpenAsync(Flight with
		{
			Devices = Flight.Devices!.SetItem("right", DevicePictures.With(Flight.Devices!["right"],
			[
				new()
				{
					Id = "p1", File = new string('a', 64) + ".webp", Name = "Front", Width = 800, Height = 600,
					Zones = [Zone("z1", 0.3) with { Button = 1 }, Zone("z2", 0.5) with { Axis = Axis.Z, LabelX = isLabelMoved ? 0.9 : null, LabelY = isLabelMoved ? 0.5 : null }, Zone("z3", 0.7)],
				},
			])),
		});
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		return page;
	}

	private static string Zone(int number) => $"#pictures [data-zone=z{number}]";
	private static int Zones(EditorPage page) => page.All("#pictures .pz").Count;

	[Fact]
	public async Task AZoneOfAPicture()
	{
		await using var page = await OpenPictureAsync();
		var address = page.Address;
		Assert.Equal(["Go to Trigger", "Add route in Main", "/ Edit this zone", "Tilt"], await page.MenuAsync(Zone(1)));
		// The zone was not pressed, which would go to its input.
		Assert.Equal(address, page.Address);
		await page.ChooseInMenuAsync("Add route in Main");
		await AssertAsksAsync(page);
		Assert.Equal(["Edit this zone", "Tilt"], await page.MenuAsync(Zone(3)));
		await page.MenuAsync(Zone(1));
		await page.ChooseInMenuAsync("Go to Trigger");
		Assert.True(IsOn(page, "#tab-inputs"));
		Assert.Contains("Trigger", page.Text("#controls .row.on"), StringComparison.Ordinal);

		await page.MenuAsync(Zone(1));
		await page.ChooseInMenuAsync("Edit this zone");
		Assert.True(IsOn(page, "#pic-edit"));
		Assert.True(page.One(Zone(1)).HasClass("sel"));
		Assert.Equal(["Go to Twist", "Add route in Main", "/ Tilt", "/ Change control… [Enter]", "Rename", "Make it an ellipse", "Make it an arrow around the grip", "Make it an arrow from side to side", "Make it an arrow forward and back", "Delete zone [Delete]"], await page.MenuAsync(Zone(2)));
		Assert.True(page.One(Zone(2)).HasClass("sel"));
		await page.ChooseInMenuAsync("Make it an ellipse");
		Assert.Contains("Make it a rectangle", await page.MenuAsync(Zone(2)));
		await page.ChooseInMenuAsync("Rename");
		Assert.Equal("zone-name", page.FocusedId);
		await page.MenuAsync(Zone(2));
		await page.ChooseInMenuAsync("Change control…");
		await AssertAsksAsync(page);
		await page.MenuAsync(Zone(2));
		await page.ChooseInMenuAsync("Delete zone");
		Assert.Equal(2, Zones(page));
	}

	[Fact]
	public async Task APicture_AndItsLabels()
	{
		await using var page = await OpenPictureAsync(isLabelMoved: true);
		const string box = "#pictures .pic-box";
		int Shown() => page.All("#pictures .pz-label.shown").Count;

		Assert.Equal(["Add zone here…", "Edit zones", "Camera angle…", "/ Arrange labels", $"✓ {LabelsAll}", LabelsUsed, LabelsPointed], await page.MenuAsync(box));
		Assert.Equal("false", page.One("#menu [role=menuitemcheckbox]")["aria-checked"]);
		Assert.Equal(["true", "false", "false"], page.All("#menu [role=menuitemradio]").Select(static entry => entry["aria-checked"]));
		await page.ChooseInMenuAsync("Edit zones");
		Assert.Equal("✓ Edit zones", (await page.MenuAsync(box))[1]);
		await page.ChooseInMenuAsync("Edit zones");
		Assert.False(IsOn(page, "#pic-edit"));

		var all = Shown();
		await page.MenuAsync(box);
		await page.ChooseInMenuAsync(LabelsUsed);
		Assert.Equal(all - 1, Shown());
		await page.MenuAsync(box);
		await page.ChooseInMenuAsync(LabelsPointed);
		Assert.Equal(0, Shown());
		Assert.Equal([LabelsAll, LabelsUsed, $"✓ {LabelsPointed}"], (await page.MenuAsync(box))[^3..]);
		await page.ChooseInMenuAsync(LabelsAll);

		Assert.Equal(["Let it place itself", "Arrange labels", $"/ ✓ {LabelsAll}", LabelsUsed, LabelsPointed], await page.MenuAsync($"{Zone(2)} .pz-label"));
		await page.ChooseInMenuAsync("Let it place itself");
		Assert.Equal(["Let it place itself (It does already.)", "Arrange labels (No label was moved.)"], (await page.MenuAsync($"{Zone(2)} .pz-label"))[..2]);
		await CloseAsync(page);
		await page.ClickAsync("#undo");
		await page.MenuAsync(box);
		await page.ChooseInMenuAsync("Arrange labels");
		Assert.Contains("Arrange labels (No label was moved.)", string.Join('|', await page.MenuAsync(box)), StringComparison.Ordinal);

		await page.ChooseInMenuAsync("Add zone here…");
		await AssertAsksAsync(page);
		Assert.True(IsOn(page, "#pic-edit"));
		Assert.Equal((4, 1), (Zones(page), page.All("#pictures .pz.sel").Count));
	}
}
