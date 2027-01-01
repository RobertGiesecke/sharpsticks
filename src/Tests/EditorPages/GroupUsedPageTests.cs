using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Grouped inputs in the details of a device: what was used since a part is asked for, and a second input for a part.</summary>
public sealed class GroupUsedPageTests
{
	private readonly MadeUpListener _Listener = new();

	private async Task<EditorPage> OpenAsync(string groups, string group)
	{
		var profile = Change("used", $$"""
			"devices": { "left": { "name": "Left stick", "buttons": { "26": { "name": "Flaps down" } }, "groups": {{groups}},
			  "identities": {{System.Text.Json.Nodes.JsonNode.Parse(ProfileJson.Write(Flight))!["devices"]!["left"]!["identities"]!.ToJsonString()}} } },
			"routes": [], "layerControls": []
			""");
		var host = new EditorHost(profile).With(Connected);
		host.Services = host.Services with { Listener = _Listener };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-devices");
		await page.ClickAsync(page.All("#devices-list .row").Single(static row => row["data-device"] == "device/left"));
		await page.ClickAsync($"[data-group=\"{group}\"] .gr-row");
		return page;
	}

	private static string[] Used(EditorPage page) => [..page.All("#group-used [role=option]").Select(static one => one.Text)];
	private static string? Selected(EditorPage page) => page.All("#group-used [role=option]").SingleOrDefault(static one => one["aria-selected"] == "true")?.Text;
	private static GroupPartDto? Part(EditorPage page, string group, string part) => page.Host.Stored("used").Devices!["left"].Groups![group].Parts?.GetValueOrDefault(part);

	private const string Switch = """{ "t6": { "kind": "switch", "name": "T6" }, "t5": { "kind": "switch", "name": "T5", "parts": { "down": { "button": 31 } } } }""";

	[Fact]
	public async Task ASwitch_IsUsedBothWays_ThenEachPartIsChosenWithEnter()
	{
		await using var page = await OpenAsync(Switch, "t6");
		await page.ClickAsync("#group-part-up");
		await page.UntilAsync(() => page.Text("#group-ask") == "Use the switch, then choose the button for up.");
		Assert.Equal(("group-used", 0), (page.FocusedId, Used(page).Length));

		// Away and back: nothing is filled in, and the one that is on now is meant.
		_Listener.Press(0, 26);
		_Listener.Press(0, 26, isHeld: false);
		_Listener.Press(0, 27);
		await page.UntilAsync(() => Used(page).Length == 2);
		Assert.Equal(["Button 27", "Button 26Flaps down"], Used(page));
		Assert.Equal("Button 27", Selected(page));
		Assert.Null(Part(page, "t6", "up"));

		await page.PressAsync("Enter");
		Assert.Equal("Use the switch, then choose the button for down.", page.Text("#group-ask"));
		Assert.Equal(("Button 26Flaps down", 1), (Selected(page), Used(page).Length));
		await page.PressAsync("Enter");
		Assert.True(page.HasTakenKey, "The same Enter would click the line of the group, which gets the focus.");

		Assert.False(page.Has("#group-used"));
		await page.UntilAsync(() => (Part(page, "t6", "up")?.Button, Part(page, "t6", "down")?.Button) == (27, 26));
		Assert.False(_Listener.IsListening);
	}

	[Fact]
	public async Task AClickTakesAny_TheArrowsGoThroughThem_AndOneOfAnotherGroupSaysSo()
	{
		await using var page = await OpenAsync(Switch, "t6");
		await page.ClickAsync("#group-part-up");
		await page.UntilAsync(() => _Listener.IsListening);
		_Listener.Press(0, 31);
		_Listener.Press(0, 40);
		_Listener.Press(1, 3);
		_Listener.Move(0, Axis.Slider1, 0.9);
		await page.UntilAsync(() => Used(page).Length == 2);
		Assert.Equal(["Button 40", "Button 31T5 down"], Used(page));

		await page.PressAsync("ArrowRight");
		Assert.Equal("Button 31T5 down", Selected(page));
		await page.ClickAsync("#group-used-clear");
		Assert.Empty(Used(page));
		await page.UntilAsync(() => _Listener.IsListening);
		_Listener.Press(0, 31);
		await page.UntilAsync(() => Used(page).Length == 1);

		await page.ClickAsync("#group-used-0");
		await page.UntilAsync(() => (Part(page, "t6", "up")?.Button, Part(page, "t5", "down")) == (31, null));
	}

	[Fact]
	public async Task WhatMayHaveBeenOn_IsDimAndLast_AndOnlyMeantIfItIsTheOnlyOne()
	{
		await using var page = await OpenAsync(Switch, "t6");
		await page.ClickAsync("#group-part-up");
		await page.UntilAsync(() => _Listener.IsListening);
		_Listener.WasOn(0, 36);
		await page.UntilAsync(() => Used(page).Length == 1);
		Assert.Equal(("Button 36", "It may have been on before."), (Selected(page), page.One("#group-used-0")["title"]));
		_Listener.WasOn(0, 30);
		await page.UntilAsync(() => Used(page).Length == 2);
		Assert.Null(Selected(page));
		await page.PressAsync("Enter");
		Assert.Equal("Use the switch, then choose the button for up.", page.Text("#group-ask"));

		_Listener.Press(0, 27);
		await page.UntilAsync(() => Used(page).Length == 3);
		Assert.Equal(("Button 27", "Button 36"), (Selected(page), Used(page)[1]));
	}

	[Fact]
	public async Task APartWithAButton_CanGetTheDirectionThatComesWithIt()
	{
		await using var page = await OpenAsync("""{ "hat4": { "kind": "hat", "name": "Hat 4", "parts": { "up": { "button": 53, "hat": 4, "direction": "up" }, "down": { "button": 55 } } } }""", "hat4");
		Assert.False(page.Has("#group-more-up"));
		await page.ClickAsync("#group-more-down");
		await page.UntilAsync(() => page.Text("#group-ask") == "Use it, then choose the hat direction that comes with Button 55.");

		// Only what can stand beside the button is listed.
		_Listener.Press(0, 55);
		_Listener.Push(0, 4, HatDirection.Down);
		await page.UntilAsync(() => Used(page).Length == 1);
		Assert.Equal(("Hat 4 down", "group-used"), (Selected(page), page.FocusedId));
		await page.PressAsync("Enter");

		await page.UntilAsync(() => Part(page, "hat4", "down") is { Button: 55, Hat: 4, Direction: HatDirection.Down });
		Assert.Equal(("Button 55 and Hat 4 down", "group-part-down"), (page.Text("#group-part-down"), page.FocusedId));
		Assert.False(page.Has("#group-ask") || page.Has("#group-more-down"));
	}

	[Fact]
	public async Task APartThatHasAnInput_KeepsIt_IfTheAskingIsCanceled()
	{
		await using var page = await OpenAsync(Switch, "t5");
		await page.ClickAsync("#group-part-down");
		await page.UntilAsync(() => _Listener.IsListening);
		Assert.Equal("Cancel", page.Text("#group-skip"));
		_Listener.Press(0, 12);
		_Listener.Press(0, 13);
		await page.UntilAsync(() => Used(page).Length == 2);
		Assert.Equal(("Use it for down. It is on now. (Enter)", "Use it for down. It is on now."), (page.One("#group-used-0")["title"], page.One("#group-used-1")["title"]));

		await page.ClickAsync("#group-skip");
		Assert.Equal((false, "Button 31", "group-part-down"), (page.Has("#group-ask"), page.Text("#group-part-down"), page.FocusedId));

		// One without an input is skipped.
		await page.ClickAsync("#group-part-up");
		Assert.Equal("Skip", page.Text("#group-skip"));
	}

	[Fact]
	public async Task TheSecondInput_CanBeChosenFromTheList_OrLeftOut()
	{
		await using var page = await OpenAsync("""{ "hat4": { "kind": "hat", "name": "Hat 4", "parts": { "left": { "hat": 4, "direction": "left" } } } }""", "hat4");
		await page.ClickAsync("#group-more-left");
		Assert.Equal("Cancel", page.Text("#group-skip"));
		await page.ClickAsync("#group-skip");
		Assert.Equal((false, "group-part-left"), (page.Has("#group-ask"), page.FocusedId));

		await page.ClickAsync("#group-more-left");
		await page.ClickAsync("#group-choose");
		await page.UntilAsync(() => page.Has("#picker-text"));
		Assert.Equal("What does the device report with Hat 4 left?", page.One("#picker-text")["aria-label"]);
		Assert.DoesNotContain(page.All("#pick-list .pick-row"), static row => row.Text.StartsWith("Hat ", StringComparison.Ordinal));
		await page.FillAsync("#picker-text", "Button 12");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => Part(page, "hat4", "left") is { Button: 12, Hat: 4 });
		Assert.False(page.Has("#group-ask"));
	}
}
