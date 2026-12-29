using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The names of inputs and outputs as links, and the card that says more about them.</summary>
public sealed class LinksPageTests
{
	private const string ButtonAxis =
		"""
		{ "type": "globals.buttonAxis", "category": "source", "output": "axis", "centered": true, "properties": [
		  { "name": "left", "value": "buttonSource", "required": true }, { "name": "right", "value": "buttonSource", "required": true }, { "name": "shape", "value": "modifier", "required": false } ] }
		""";

	private static readonly ProfileDocument _Links = Change("Links",
		$$"""
		"curves": {},
		"layers": [{ "id": "main" }, { "id": "aim", "name": "Aim" }],
		"layerControls": [{ "kind": "hold", "id": "hold-aim", "source": { "kind": "button", "device": "left", "button": 2 }, "layer": "aim" }],
		"computed": { "cs-1": { "name": "Rudder keys", "type": "globals.buttonAxis", "settings": {
		  "left": { "kind": "button", "device": "left", "button": 5 }, "right": { "kind": "button", "device": "left", "button": 1 } } } },
		"routes": [
		  {{AxisRoute("twist", "right", "z", "x")}},
		  {{AxisRoute("blend", "left", "y", "y", more: """
		    , "modifier": { "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.2 },
		      "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1" } }] }
		    """)}},
		  { "kind": "macro", "id": "macro", "layer": "main", "source": { "kind": "button", "device": "left", "button": 1 },
		    "onPress": [{ "kind": "press", "output": "vjoy", "button": 1 }, { "kind": "pressKey", "key": "F5" }] },
		  { "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "pedals", "axis": "z" }, "zones": [
		    { "id": "z1", "min": 0.1, "max": 0.4, "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } },
		    { "id": "z2", "min": 0.5, "max": 0.9, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }] },
		  { "kind": "button", "id": "key", "layer": "main", "source": { "kind": "key", "key": "F7" }, "target": { "kind": "mouseButton", "button": "left" } },
		  { "kind": "axis", "id": "computed", "layer": "main", "source": { "kind": "computed", "source": "cs-1" }, "target": { "output": "vjoy", "axis": "rz" } },
		  { "kind": "mergedAxis", "mode": "sum", "id": "merged", "layer": "main", "first": { "source": { "kind": "axis", "device": "pedals", "axis": "slider1" } },
		    "second": { "source": { "kind": "axis", "device": "pedals", "axis": "slider2" } }, "target": { "output": "vjoy", "axis": "slider2" } },
		  {{AxisRoute("bad", "right", "rx", "z", more: """, "modifier": { "kind": "ref", "curve": "nope" }""")}},
		  {{string.Join(", ", ((string[])["x", "z", "rx", "ry", "rz", "slider1"]).Select(static (target, number) => AxisRoute($"l{number}", "left", "slider1", target, "aim")))}}
		]
		""");

	private static async Task<EditorPage> OpenAsync()
	{
		var page = await EditorPage.OpenAsync(new EditorHost(ButtonAxis, _Links).With(Connected));
		await page.UntilAsync(() => page.All("[data-route=computed] .link").Count > 0);
		return page;
	}

	private static PageElement Link(EditorPage page, string route, int number = 0) => page.All($"main [data-route={route}] .link")[number];
	private static string[] Links(EditorPage page, string route) => [..page.All($"main [data-route={route}] .link").Select(static link => link.Text)];
	private static string[] Uses(EditorPage page) => [..page.All("#control-card-uses .q").Select(static use => use.Text)];
	private static string? SelectedRoute(EditorPage page) => page.All(".rt-row.on").SingleOrDefault()?["data-route"];

	/// <summary>The tab, the device and the selected control.</summary>
	private static string Place(EditorPage page) =>
		$"{string.Join(' ', page.All("main .h .b.on").Select(static on => on.Text))} | {page.All("#control-selected").SingleOrDefault()?["data-control"]}";

	private static async Task SelectAsync(EditorPage page, string route)
	{
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync($"main [data-route={route}]");
	}

	private static async Task PressOnAsync(EditorPage page, PageElement link, string key)
	{
		await page.FocusAsync($"#{link.Id}");
		await page.PressAsync(key);
	}

	[Fact]
	public async Task ARow_HasLinksForItsInputsAndItsOutput_ButNotForTheStepsOfAMacro()
	{
		await using var page = await OpenAsync();

		Assert.Equal(["Twist", "Roll"], Links(page, "twist")[..2]);
		Assert.Equal(["Left toe", "Right toe", "Wheel brake"], Links(page, "merged")[..3]);
		Assert.Equal(["Left trigger"], Links(page, "macro"));
	}

	[Fact]
	public async Task TheCard_OpensAfterAMoment_StaysUnderThePointer_AndClosesBehindIt()
	{
		await using var page = await OpenAsync();

		await page.HoverAsync(Link(page, "twist"));
		await page.PassAsync(150);
		Assert.Empty(page.Card);
		await page.PassAsync(350);
		Assert.Equal("Twist | Device | Right stick | Input | Z", page.Card);
		Assert.Equal(["Main: Roll"], Uses(page));

		await page.HoverAsync("#control-card [data-line]");
		await page.PassAsync(700);
		Assert.StartsWith("Twist", page.Card, StringComparison.Ordinal);

		await page.HoverAsync(Link(page, "twist", 1));
		await page.PassAsync(700);
		Assert.StartsWith("Roll | Device | vJoy 1 | Output | X, vJoy device 1", page.Card, StringComparison.Ordinal);
		Assert.Equal(["Main: from Twist", "Aim: from Brake lever"], Uses(page));

		await page.AwayAsync();
		Assert.Empty(page.Card);
	}

	[Fact]
	public async Task ACardOfThePointer_ClosesBehindIt_AlsoWhileAnotherLinkHasTheFocus()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "twist");
		await page.FocusAsync($"#{Link(page, "twist").Id}");
		await page.PassAsync(600);
		Assert.NotEmpty(page.Card);
		await page.PressAsync("Escape");

		Assert.NotEmpty(await page.CardAsync("#link-in .go"));
		await page.AwayAsync();
		await page.PassAsync(300);

		Assert.Empty(page.Card);
	}

	[Fact]
	public async Task AClickOnALinkInARow_SelectsTheRow_AndEnterGoesThere()
	{
		await using var page = await OpenAsync();

		await page.ClickAsync(Link(page, "twist"));
		Assert.StartsWith("Routes", Place(page), StringComparison.Ordinal);
		Assert.Equal("twist", SelectedRoute(page));

		await PressOnAsync(page, Link(page, "twist"), "Enter");
		Assert.StartsWith("Inputs Right stick", Place(page), StringComparison.Ordinal);
		Assert.EndsWith("| Z", Place(page), StringComparison.Ordinal);
		await page.ClickAsync("#back");
		Assert.StartsWith("Routes", Place(page), StringComparison.Ordinal);

		await PressOnAsync(page, Link(page, "twist", 1), "Enter");
		Assert.StartsWith("Outputs vJoy 1", Place(page), StringComparison.Ordinal);
		Assert.EndsWith("| X", Place(page), StringComparison.Ordinal);
		Assert.Equal(["Main: from Twist", "Aim: from Brake lever"], page.All("#control-uses [data-use]").Select(static use => use.Text));
		Assert.StartsWith("Twist |", await page.CardAsync("#control-uses .go"), StringComparison.Ordinal);
		Assert.StartsWith("Twist |", await page.CardAsync("main [data-control=X] .link"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task KeysAndTheMouse_HaveCardsToo_ButTheirNamesAreFixed()
	{
		await using var page = await OpenAsync();

		Assert.Equal("F7 key | Device | Keyboard", await page.CardAsync(Link(page, "key")));
		Assert.False(page.Has("[data-card=rename]"));
		Assert.Equal("Left mouse button | Device | Mouse | Output | Left", await page.CardAsync(Link(page, "key", 1)));
	}

	[Fact]
	public async Task AComputedInput_LeadsToItsDetails_AndTheseToWhatItReads()
	{
		await using var page = await OpenAsync();

		Assert.Equal("Rudder keys | Device | Computed | Input | Worked out by Button axis", await page.CardAsync(Link(page, "computed")));
		await PressOnAsync(page, Link(page, "computed"), "Enter");
		Assert.True(page.Has("#computed-details"));
		Assert.StartsWith("Button 5 |", await page.CardAsync("#computed-details .custom-pick .go"), StringComparison.Ordinal);
		Assert.StartsWith("Left trigger | Device | Left stick | Input | Button 1", await page.CardAsync(page.All("#computed-details .custom-pick .go")[1]), StringComparison.Ordinal);
		await page.ClickAsync("#computed-details .custom-pick .go");
		Assert.EndsWith("| Button 5", Place(page), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AComputedInput_HasItsDetailsInTheOrderOfAState_AndSaysAboveRemoveWhyItStays()
	{
		await using var page = await OpenAsync();
		await PressOnAsync(page, Link(page, "computed"), "Enter");

		await page.ClickAsync("#computed-remove");

		Assert.Equal(["control-use-0", "states-of", "computed-type", "source-try", "source-out", "computed-refused", "computed-remove"],
			page.All("[data-use], #states-of, #computed-type, #source-try, [data-try], #source-out, [data-reads], #computed-refused, #computed-remove").Where(static part => part["data-try"] is null).Select(static part => part.Id));
		var trying = page.One("#source-try").Parts.Split(" | ");
		Assert.Equal("Try it without the device", trying[0]);
		Assert.Equal("Would give", trying[^2]);
		Assert.Equal(["left", "right"], page.All("[data-try]").Select(static input => input["data-try"]));
	}

	[Theory]
	// The lever of a curve has no setting of its own there.
	[InlineData("globals.buttonAxis", "Brake lever")]
	// Without its type there is no form that would show them.
	[InlineData("globals.gone", "Button 5", "Brake lever", "Left trigger")]
	public async Task AComputedInput_ListsWhatItReads_OnlyWhereNoSettingShowsIt(string type, params string[] reads)
	{
		var source = _Links.Computed!["cs-1"];
		var settings = (System.Text.Json.Nodes.JsonObject)source.Settings.DeepClone();
		settings["shape"] = System.Text.Json.Nodes.JsonNode.Parse(
			"""
			{ "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.2 },
			  "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1" } }] }
			""");
		await using var page = await EditorPage.OpenAsync(new EditorHost(ButtonAxis, _Links with { Computed = _Links.Computed.SetItem("cs-1", source with { Type = type, Settings = settings }) }).With(Connected));

		await page.UntilAsync(() => page.All("[data-route=computed] .link").Count > 0);
		await PressOnAsync(page, Link(page, "computed"), "Enter");

		await page.UntilAsync(() => page.All("[data-reads]").Count == reads.Length);
		Assert.Equal(reads.Order(StringComparer.Ordinal), page.All("[data-reads]").Select(static read => read.Text).Order(StringComparer.Ordinal));
	}

	[Fact]
	public async Task TheDetails_HaveAnArrowBesideEachPicker()
	{
		await using var page = await OpenAsync();

		await SelectAsync(page, "twist");
		Assert.StartsWith("Twist |", await page.CardAsync("#link-in .go"), StringComparison.Ordinal);
		await page.ClickAsync("#origin-in");
		Assert.True(page.Has("#picker"));
		await page.PressAsync("Escape");
		Assert.False(page.Has("#picker"));
		await page.ClickAsync("#link-out .go");
		Assert.EndsWith("| X", Place(page), StringComparison.Ordinal);
		await page.ClickAsync("#back");
		Assert.Equal("Twist", page.One("#nmIn").Value);

		await SelectAsync(page, "merged");
		Assert.Equal(2, page.All("#link-in .go, #link-in2 .go").Count);
	}

	[Fact]
	public async Task TheStepsOfAMacroAndZones_LeadToTheirOutputs()
	{
		await using var page = await OpenAsync();

		await SelectAsync(page, "macro");
		var steps = page.All("#macro-press .go");
		Assert.Equal(2, steps.Count);
		Assert.StartsWith("Fire | Device | vJoy 1 | Output | Button 1, vJoy device 1", await page.CardAsync(steps[0]), StringComparison.Ordinal);
		Assert.StartsWith("F5 key | Device | Keyboard", await page.CardAsync(steps[1]), StringComparison.Ordinal);

		await SelectAsync(page, "zones");
		Assert.Equal(2, page.All(".pick-zone-out .go").Count);
		Assert.StartsWith("Fire 2 |", await page.CardAsync(".pick-zone-out .go"), StringComparison.Ordinal);
		await page.ClickAsync(".pick-zone-out .go");
		Assert.EndsWith("| Button 2", Place(page), StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheButtonOfAMode_HasItsCard()
	{
		await using var page = await OpenAsync();

		await page.ClickAsync("[data-mode=aim]");

		Assert.StartsWith("Gimbal button |", await page.CardAsync("nav .mode-active .go"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task ACardWithManyUses_ShowsFive_AndLeadsToAllOfThem()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "blend");

		Assert.StartsWith("Brake lever | Device | Left stick | Input | Slider 1", await page.CardAsync("#lever-links .go"), StringComparison.Ordinal);
		var uses = Uses(page);
		Assert.Equal(6, uses.Length);
		Assert.Equal("Main: Pitch (blend)", uses[0]);
		Assert.Equal("2 more", uses[^1]);

		await page.ClickAsync(page.All("#control-card-uses .q")[1]);
		Assert.Equal("Aim", page.Text("#routes-mode"));
		Assert.Equal("l0", SelectedRoute(page));
		await page.ClickAsync("#back");

		await page.CardAsync("#lever-links .go");
		await page.ClickAsync("[data-card=more]");
		Assert.EndsWith("| Slider 1", Place(page), StringComparison.Ordinal);
		Assert.Equal("true", page.One("[data-scope=Profile]")["aria-pressed"]);
		Assert.Equal(7, page.All("#axis-details [data-use]").Count);
	}

	[Fact]
	public async Task TheDeviceInACard_HasACardBesideIt_AndLeadsToTheDevice()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "twist");

		await page.CardAsync(Link(page, "twist"));
		await page.HoverAsync("#card-item-1");
		await page.PassAsync(500);
		var side = page.One("#side-card").Parts;
		Assert.StartsWith("Right stick", side, StringComparison.Ordinal);
		Assert.Contains("Input device", side, StringComparison.Ordinal);
		Assert.Contains("Connected", side, StringComparison.Ordinal);
		await page.HoverAsync("#side-card");
		await page.PassAsync(500);
		Assert.NotEmpty(page.Card);
		Assert.True(page.Has("#side-card"));

		await page.ClickAsync("#card-item-1");
		Assert.Equal("device/right", page.One("#device-details")["data-device"]);
		Assert.Contains("Twist", page.All("#device-details .link").Select(static link => link.Text));
		await page.ClickAsync("#back");
		Assert.StartsWith("Routes", Place(page), StringComparison.Ordinal);

		await page.CardAsync(Link(page, "twist", 1));
		await page.HoverAsync("#card-item-1");
		await page.PassAsync(500);
		side = page.One("#side-card").Parts;
		Assert.Contains("Virtual output device", side, StringComparison.Ordinal);
		Assert.Contains("vJoy device 1", side, StringComparison.Ordinal);
		await page.AwayAsync();
		Assert.Empty(page.Card);
		Assert.False(page.Has("#side-card"));
	}

	[Theory]
	[InlineData("twist", 0, "Twist")]
	[InlineData("twist", 1, "Roll")]
	[InlineData("computed", 0, "Rudder keys")]
	public async Task Rename_InACard_GoesToTheNameAndSelectsIt(string route, int link, string name)
	{
		await using var page = await OpenAsync();

		await page.CardAsync(Link(page, route, link));
		await page.ClickAsync("[data-card=rename]");
		await page.UntilAsync(() => page.FocusedId == "control-name");
		Assert.Equal(name, page.One("#control-name").Value);
		Assert.True(page.IsSelected("#control-name"));

		await page.TypeAsync("Other name");
		await page.PressAsync("Enter");
		await page.ClickAsync("#tab-routes");
		Assert.Equal("Other name", Link(page, route, link).Text);
		Assert.StartsWith("Other name |", await page.CardAsync(Link(page, route, link)), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AProblem_LeadsToTheOutputItIsAbout()
	{
		await using var page = await OpenAsync();

		await page.ClickAsync("#to-fix");
		Assert.StartsWith("Yaw | Device | vJoy 1", await page.CardAsync(".problem-line .go"), StringComparison.Ordinal);
		await page.ClickAsync(".problem-line .go");
		Assert.EndsWith("| Z", Place(page), StringComparison.Ordinal);
	}

	[Fact]
	public async Task WithTheKeyboard_TheFocusOpensTheCard_AndTheArrowsGoInAndOut()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "twist");
		var link = Link(page, "twist").Id!;
		Assert.Equal("routes-list", page.FocusedId);

		await page.PressAsync("Tab");
		Assert.Equal(link, page.FocusedId);
		Assert.Empty(page.Card);
		await page.PassAsync(600);
		Assert.StartsWith("Twist", page.Card, StringComparison.Ordinal);
		Assert.Contains("down arrow", page.Card, StringComparison.Ordinal);
		Assert.Equal("control-card-text", page.One($"#{link}")["aria-describedby"]);
		Assert.Equal("true", page.One($"#{link}")["aria-expanded"]);

		await page.PressAsync("ArrowDown");
		Assert.Equal("card-item-0", page.FocusedId);
		Assert.Equal("twist", SelectedRoute(page));
		await page.PressAsync("Tab");
		Assert.Contains("Right stick", page.One("#side-card").Parts, StringComparison.Ordinal);
		await page.PressAsync("Tab");
		await page.PassAsync(400);
		Assert.Equal("card-item-2", page.FocusedId);
		Assert.NotEmpty(page.Card);
		// That of the device is gone. There can be the one of what has the focus now.
		Assert.DoesNotContain(page.All("#side-card .card-title"), static title => title.Text == "Right stick");
		await page.PressAsync("Shift+Tab");
		Assert.Equal("card-item-1", page.FocusedId);

		await page.PressAsync("Escape");
		Assert.Empty(page.Card);
		Assert.Equal(link, page.FocusedId);
		await page.PassAsync(700);
		Assert.Empty(page.Card);
		Assert.Null(page.One($"#{link}")["aria-expanded"]);

		await page.PressAsync("ArrowDown");
		Assert.Equal("card-item-0", page.FocusedId);
		await page.PressAsync("ArrowUp");
		Assert.Equal(link, page.FocusedId);
		Assert.NotEmpty(page.Card);
		await page.PressAsync("Tab");
		await page.PassAsync(600);
		Assert.Equal(Link(page, "twist", 1).Id, page.FocusedId);
		Assert.StartsWith("Roll", page.Card, StringComparison.Ordinal);
	}

	[Fact]
	public async Task TabFromTheLastThingInACard_GoesOnBehindItsLink()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "twist");
		await PressOnAsync(page, Link(page, "twist", 1), "ArrowDown");

		var count = page.All("#control-card a, #control-card button").Count;
		await page.PressAsync([..Enumerable.Repeat("Tab", count - 1)]);
		Assert.Equal($"card-item-{count - 1}", page.FocusedId);
		await page.PressAsync("Tab");
		await page.PassAsync(500);

		Assert.StartsWith("Linear", page.Card, StringComparison.Ordinal);
		Assert.False(page.FocusedId?.StartsWith("card-item", StringComparison.Ordinal) != false);
	}

	[Fact]
	public async Task EnterOnALink_DoesNotOverrideTheRoute_AndAltLeftReturns()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "twist");

		await page.PressAsync("Tab", "Enter");
		Assert.EndsWith("| Z", Place(page), StringComparison.Ordinal);
		await page.PressAsync("Alt+ArrowLeft");
		Assert.StartsWith("Routes", Place(page), StringComparison.Ordinal);
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Escape_ClosesTheCardFirst_AndClearsTheFilterNext(bool isPointer)
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "twist");
		await page.TypeAsync("tw");
		Assert.Equal("Tw", string.Concat(page.All("main [data-route=twist] .link mark").Select(static mark => mark.Text)));

		if (isPointer)
		{
			await page.CardAsync(Link(page, "twist"));
		}
		else
		{
			await page.FocusAsync($"#{Link(page, "twist").Id}");
			await page.PassAsync(700);
		}

		Assert.NotEmpty(page.Card);
		await page.PressAsync("Escape");
		Assert.Empty(page.Card);
		Assert.True(page.Has("#routes-filter"));
		await page.PressAsync("Escape");
		Assert.False(page.Has("#routes-filter"));
	}
}
