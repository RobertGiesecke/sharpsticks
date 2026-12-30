using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The lists in the Inputs and Outputs tabs.</summary>
public sealed class ControlsPageTests
{
	private static async Task<EditorPage> OpenAsync(string tab = "inputs", string device = "Right stick")
	{
		var page = await EditorPage.OpenAsync(new EditorHost(Flight).With(Connected));
		await page.ClickAsync($"#tab-{tab}");
		await page.ClickAsync($"[data-device='{device}']");
		return page;
	}

	private static PageElement Row(EditorPage page, string control) => page.One($"#controls [data-control='{control}']");
	private static string? Selected(EditorPage page) => page.All("#control-selected").SingleOrDefault()?["data-control"];
	private static string[] Controls(EditorPage page) => [..page.All("#controls .row.ctl").Select(static row => row["data-control"]!)];
	private static string OpenTab(EditorPage page) => page.All("button[id^=tab-].on").First().Text;

	[Fact]
	public async Task ARow_SaysTheNameAndWhatItDoes()
	{
		await using var page = await OpenAsync();

		Assert.Equal("Button 1 | Trigger | → | Fire", Row(page, "Button 1").Parts);
		Assert.Equal("Button 5 | Not named | No route", Row(page, "Button 5").Parts);

		await page.ClickAsync("[data-device='Left stick']");
		Assert.Contains("mode Landing", Row(page, "Button 11").Text, StringComparison.Ordinal);

		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-device='vJoy 1']");
		Assert.EndsWith("Trigger", Row(page, "Button 1").Parts, StringComparison.Ordinal);
	}

	[Fact]
	public async Task NamesThatBeginTheSame_LeaveThatOut_AlsoWhereARouteLeads()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Change("Weapons", """
			"outputs": { "vjoy": { "deviceId": 1, "name": "vJoy 1", "axes": ["x", "y", "z", "rx", "ry", "rz", "slider1", "slider2"], "buttonCount": 128, "buttonNames": { "61": "SwitchToWeaponGroup1", "62": "SwitchToWeaponGroup2" } } }
			""", $"{Route("one", 5, 61)}, {Route("two", 7, 62)}")).With(Connected));
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Right stick']");

		Assert.Equal(["SwitchToWeaponGroup1", "SwitchToWeaponGroup2"], page.All("#controls .ctl-use-name .cut").Select(static cut => cut.Text).Where(static name => name.StartsWith("Switch", StringComparison.Ordinal)));
		Assert.EndsWith("SwitchToWeaponGroup1", Row(page, "Button 5").Parts, StringComparison.Ordinal);

		static string Route(string id, int from, int to) =>
			$$"""{ "kind": "button", "id": "{{id}}", "layer": "main", "source": { "kind": "button", "device": "right", "button": {{from}} }, "target": { "kind": "outputButton", "output": "vjoy", "button": {{to}} } }""";
	}

	[Fact]
	public async Task TheScopes_AreChosenByKeyToo_AndShowFewerRows()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("[data-mode=landing]");
		await page.FocusAsync("#controls");
		var all = Controls(page).Length;

		foreach (var (key, scope) in page.All("[data-scope]").Select(static (button, index) => ($"Alt+{index + 1}", button["data-scope"])).Skip(1))
		{
			await page.PressAsync(key);
			Assert.Equal(scope, page.One("[data-scope].on")["data-scope"]);
			Assert.True(Controls(page).Length < all);
		}

		await page.PressAsync("Alt+1");
		Assert.Equal(all, Controls(page).Length);
	}

	[Fact]
	public async Task Typing_FiltersTheRows_AndTheArrowsGoAround()
	{
		await using var page = await OpenAsync();
		await page.FocusAsync("#controls");
		await page.TypeAsync("b2");
		var found = Controls(page);
		Assert.Contains("Button 2", found);
		Assert.DoesNotContain("X", found);
		Assert.True(Row(page, "Button 2").Find("mark") is not null);

		await page.PressAsync("ArrowUp");
		Assert.Equal(found[^1], Selected(page));
		await page.PressAsync("ArrowDown");
		Assert.Equal(found[0], Selected(page));

		await page.PressAsync("Backspace");
		Assert.Equal("Filter: b", page.Text("#controls-filter"));
		await page.PressAsync("Escape");
		Assert.False(page.Has("#controls-filter"));

		await page.TypeAsync("qqq");
		Assert.Contains("contains “qqq”", page.Text("#controls-empty"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task HomeAndEnd_SelectTheFirstAndTheLast()
	{
		await using var page = await OpenAsync();
		await page.FocusAsync("#controls");

		await page.PressAsync("End");
		Assert.Equal(Controls(page)[^1], Selected(page));
		await page.PressAsync("Home");
		Assert.Equal("X", Selected(page));
	}

	[Fact]
	public async Task F2_Renames_EscapeDoesNot_AndTheNameIsUsedInRoutes()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync(Row(page, "Button 1"));

		await page.PressAsync("F2");
		Assert.Equal("control-name", page.FocusedId);
		Assert.Equal("Trigger", page.One("#control-name").Value);
		await page.TypeAsync("Main gun");
		await page.PressAsync("Escape");
		Assert.StartsWith("Button 1 | Trigger", Row(page, "Button 1").Parts, StringComparison.Ordinal);

		await page.PressAsync("F2");
		await page.TypeAsync("Main gun");
		await page.PressAsync("Enter");
		Assert.StartsWith("Button 1 | Main gun", Row(page, "Button 1").Parts, StringComparison.Ordinal);
		Assert.Equal("controls", page.FocusedId);

		await page.ClickAsync("#tab-routes");
		Assert.Contains("Main gun", page.Text("main"), StringComparison.Ordinal);
		await page.ClickAsync("#tab-inputs");
		Assert.Equal("Button 1", Selected(page));
		await page.ClickAsync("#undo");
		Assert.StartsWith("Button 1 | Trigger", Row(page, "Button 1").Parts, StringComparison.Ordinal);
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task LeavingTheNameField_KeepsTheName()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync(Row(page, "Button 5"));
		await page.PressAsync("F2");
		Assert.Empty(page.One("#control-name").Value);

		await page.TypeAsync("Flap up");
		await page.ClickAsync(Row(page, "Button 7"));
		Assert.StartsWith("Button 5 | Flap up", Row(page, "Button 5").Parts, StringComparison.Ordinal);

		await page.FocusAsync("#controls");
		await page.PressAsync("Ctrl+z");
		Assert.StartsWith("Button 5 | Not named", Row(page, "Button 5").Parts, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("inputs", "Right stick", "main", "fire")]
	[InlineData("inputs", "Right stick", "landing", "landing-fire")]
	[InlineData("outputs", "vJoy 1", "main", "fire")]
	public async Task ADoubleClickAndEnter_OpenTheRouteOfTheMode(string tab, string device, string mode, string route)
	{
		await using var page = await OpenAsync(tab, device);
		await page.ClickAsync($"[data-mode={mode}]");

		await page.DoubleClickAsync("#controls [data-control='Button 1']");
		Assert.Equal("Routes", OpenTab(page));
		Assert.Equal(route, page.One(".rt-row.on")["data-route"]);

		await page.ClickAsync($"#tab-{tab}");
		await page.ClickAsync("#controls [data-control='Button 1']");
		await page.PressAsync("Enter");
		Assert.Equal("Routes", OpenTab(page));
		Assert.Equal(route, page.One(".rt-row.on")["data-route"]);
	}

	[Fact]
	public async Task AnOutput_CanBeRenamed_AlsoInTheStepsOfAMode()
	{
		await using var page = await OpenAsync("outputs", "vJoy 1");
		await page.ClickAsync("[data-mode=landing]");
		await page.ClickAsync(Row(page, "Button 80"));

		await page.PressAsync("F2");
		await page.TypeAsync("Gear");
		await page.PressAsync("Enter");
		Assert.StartsWith("Button 80 | Gear", Row(page, "Button 80").Parts, StringComparison.Ordinal);
		Assert.DoesNotContain("Landing gear", page.Text("nav"), StringComparison.Ordinal);
		Assert.Contains("Gear", page.Text("nav"), StringComparison.Ordinal);

		await page.ClickAsync("#undo");
		Assert.Contains("Landing gear", page.Text("nav"), StringComparison.Ordinal);
	}

	/// <summary>Also where the profile writes the id of the device in other letters, and buttons of the mouse beyond the usual three.</summary>
	[Fact]
	public async Task WhatRoutesUse_IsListedWithThem()
	{
		await using var page = await EditorPage.OpenAsync(Change("Mixed", more:
			"""
			{ "kind": "zones", "id": "z", "layer": "main", "source": { "kind": "axis", "device": "LEFT", "axis": "y" }, "zones": [
			  { "id": "a", "min": -1, "max": 0, "target": { "kind": "outputButton", "output": "VJOY", "button": 80 } }, { "id": "b", "min": 0, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 9 } }] },
			{ "kind": "button", "id": "k", "layer": "main", "source": { "kind": "key", "key": "d1" }, "target": { "kind": "key", "key": "g" } },
			{ "kind": "button", "id": "w", "layer": "main", "source": { "kind": "mouseButton", "button": "x1" }, "target": { "kind": "scroll", "direction": "up" } },
			{ "kind": "axisToScroll", "id": "s", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "x" }, "axis": "horizontal" }
			"""));
		string[] Used() => [..page.All("#controls .row.ctl").Select(static row => row.Parts).Where(static row => !row.Contains("No route", StringComparison.Ordinal))];
		async Task<string[]> UsedOnAsync(string tab, string device)
		{
			await page.ClickAsync($"#tab-{tab}");
			await page.ClickAsync($".ctl-devices [data-device='{device}']");
			return Used();
		}

		var left = await UsedOnAsync("inputs", "Left stick");
		Assert.Contains(left, static row => row.Contains("| Y |", StringComparison.Ordinal) || row.StartsWith("Y |", StringComparison.Ordinal));
		Assert.Single(await UsedOnAsync("inputs", "Mouse"));
		Assert.Single(await UsedOnAsync("inputs", "Keyboard"));
		Assert.Contains(await UsedOnAsync("outputs", "vJoy 1"), static row => row.Contains("Landing gear", StringComparison.Ordinal));
		Assert.Single(await UsedOnAsync("outputs", "Keyboard"));
	}

	[Fact]
	public async Task TheMouseAndTheKeyboard_AreInBothLists()
	{
		await using var page = await OpenAsync("inputs", "Mouse");
		Assert.NotEmpty(Controls(page));
		await page.ClickAsync("[data-device=Keyboard]");
		Assert.True(Controls(page).Length > 50);

		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-device=Mouse]");
		Assert.Contains(page.All("#controls .row.ctl"), static row => row.Text.Contains("Thumb horizontal", StringComparison.Ordinal));
		await page.ClickAsync("[data-device=Keyboard]");
		Assert.True(Controls(page).Length > 50);
	}
}