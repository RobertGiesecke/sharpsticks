using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>States that an extension works out from something outside: adding one, what it is now, and why it has no data.</summary>
public sealed class OutsideSourcePageTests
{
	private const string Kinds =
		"""
		{ "type": "demo.shipState", "category": "source", "output": "button", "label": "Ship state", "description": "What the ship is doing.", "choosesOnly": true, "properties": [{ "name": "ship", "value": "string", "required": false }] },
		{ "type": "demo.lamp", "category": "source", "output": "button", "label": "Lamp", "properties": [] },
		{ "type": "demo.fuel", "category": "source", "output": "axis", "centered": false, "label": "Fuel", "properties": [] }
		""";

	private static ProfileDocument Profile(string computed = "") => Change("Computed", $$"""
		"layers": [{ "id": "main" }], "layerControls": [], "computed": { {{computed}} }, "routes": [ {{AxisRoute("plain", "left", "x", "x")}} ]
		""");

	private const string Both =
		"""
		"gear": { "name": "Gear down", "type": "demo.shipState", "settings": {} },
		"lamp": { "type": "demo.lamp", "settings": {} }
		""";

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(string computed = "", string kinds = Kinds)
	{
		var host = new EditorHost(kinds, Profile(computed)).With(Connected);
		var run = new LiveRun(host) { ComputedAxes = ["fuel"], IsWatch = true };
		run.Say();
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-states");
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		return (page, run);
	}

	private static async Task AddAsync(EditorPage page, string kind)
	{
		await page.ClickAsync("#state-add");
		await page.FillAsync("#picker-text", kind);
		await page.PressAsync("Enter");
	}

	private static string[] Rows(EditorPage page) => [..page.All("main .row.ctl").Select(static row => row.Text)];

	[Fact]
	public async Task Add_OffersTheButtonsOfExtensions_AndTheNewOneIsAStateToo()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;

		await AddAsync(page, "your own code");
		Assert.Equal(["Lamp", "Ship state"], page.All("#pick-list .pick-row").Select(static row => row.One(".nm").Text));
		Assert.Contains("or add one", page.Text("#no-control"), StringComparison.Ordinal);
		await page.AnswerAsync("Ship state");
		Assert.Contains("Ship state", Assert.Single(Rows(page)), StringComparison.Ordinal);

		await page.EnterAsync("#computed-name", "Gear down");
		Assert.Contains("Gear down", Assert.Single(Rows(page)), StringComparison.Ordinal);
		await page.ClickAsync("#computed-invert");
		await page.UntilAsync(() => page.Host.Edited("computed").Computed?.Values.ToArray() is [{ Type: "demo.shipState", Name: "Gear down", Inverted: true }]);

		await page.ClickAsync("#computed-remove");
		Assert.Empty(Rows(page));
	}

	private const string Named =
		"""
		{ "type": "demo.ship", "category": "source", "output": "button", "label": "Ship state", "choosesOnly": true, "properties": [{ "name": "field", "value": "text", "required": true }],
		  "entries": [{ "name": "Gear down", "group": "Flight", "description": "Locked.", "values": { "field": "gear" } }, { "name": "Landed", "group": "Flight", "values": { "field": "landed" } }] },
		{ "type": "demo.stick", "category": "source", "output": "button", "label": "Stick state", "properties": [{ "name": "device", "value": "inputDevice", "required": true }, { "name": "function", "value": "enum", "required": true, "options": ["shift1", "zoom"], "offersEach": true }] }
		""";

	private static string[] Offered(EditorPage page) => [..page.All("#pick-list .pick-row").Select(static row => row.One(".nm").Text)];

	[Fact]
	public async Task WhatAnExtensionOffersByName_IsAddedWithThatName_AndOnlyOnce()
	{
		var (page, _) = await OpenAsync(kinds: Named);
		await using var closes = page;

		await AddAsync(page, "your own code");
		Assert.Equal(["Gear down", "Landed", "Shift 1", "Zoom", "Ship state"], Offered(page));
		await page.AnswerAsync("gear");
		Assert.Contains("Gear down", Assert.Single(Rows(page)), StringComparison.Ordinal);
		await page.UntilAsync(() => page.Host.Edited("computed").Computed?.Values.ToArray() is [{ Type: "demo.ship", Name: "Gear down" } added] && added.Settings.ToJsonString() == """{"field":"gear"}""");

		// The second time it leads to the one that is there.
		await AddAsync(page, "your own code");
		Assert.Contains("already", page.All("#pick-list .pick-row")[0].Text, StringComparison.Ordinal);
		await page.AnswerAsync("gear");
		Assert.Single(Rows(page));
		await AddAsync(page, "your own code");
		await page.AnswerAsync("zoom");
		Assert.Equal(2, Rows(page).Length);
	}

	[Fact]
	public async Task TheDetails_NameTheEntry_AndCanChangeIt()
	{
		var (page, _) = await OpenAsync(kinds: Named);
		await using var closes = page;
		await AddAsync(page, "your own code");
		await page.AnswerAsync("gear");
		Assert.Equal("Locked.", page.Text("#computed-about"));
		Assert.False(page.Has("[data-setting=field] input"));
		var list = "[data-offered] select";
		Assert.Equal(["Gear down", "Landed", "Something else…"], page.All(list + " option").Select(static option => option.Text));

		await page.ChooseAsync(list, "Landed");
		await page.UntilAsync(() => Field() == "landed");
		// What none of them has can still be typed.
		await page.ChooseAsync(list, "Something else…");
		await page.EnterAsync("[data-setting=field] input", "doors");
		await page.UntilAsync(() => Field() == "doors");
		Assert.True(page.Has("[data-setting=field] input"));

		string? Field() => page.Host.Edited("computed").Computed?.Values.SingleOrDefault()?.Settings["field"]?.GetValue<string>();
	}

	[Fact]
	public async Task OneThatNeedsADevice_AsksForItNext()
	{
		var (page, _) = await OpenAsync(kinds: Named);
		await using var closes = page;
		await AddAsync(page, "your own code");
		await page.AnswerAsync("zoom");
		await page.UntilAsync(() => page.FocusedId is { } id && id.EndsWith("device", StringComparison.Ordinal));
	}

	/// <summary>A hundred of them would bury the inputs of the devices.</summary>
	[Fact]
	public async Task AQuestionAboutAnInput_FindsThemWhileSomebodyTypes()
	{
		var (page, _) = await OpenAsync(kinds: Named);
		await using var closes = page;

		await AddAsync(page, "button…");
		Assert.DoesNotContain("Zoom", Offered(page));
		await page.EnterAsync("#picker-text", "zoom");
		Assert.Equal("Zoom", Offered(page)[0]);
		Assert.Contains("Stick state", page.All("#pick-list .pick-row")[0].Text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task WithoutSuchAnExtension_ThereIsNothingToAdd()
	{
		var (page, _) = await OpenAsync(kinds: """{ "type": "demo.fuel", "category": "source", "output": "axis", "centered": false, "properties": [] }""");
		await using var closes = page;
		await page.ClickAsync("#state-add");
		Assert.Equal(["Axis zone…", "Button…", "Program…", "Custom expression…", "New custom source…"], Offered(page));
	}

	/// <summary>The other list and the pickers have it as well, but only once.</summary>
	[Fact]
	public async Task ItIsStillAComputedInput()
	{
		var (page, _) = await OpenAsync(Both);
		await using var closes = page;
		Assert.Equal(2, Rows(page).Length);

		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Computed]");
		Assert.Equal(2, Rows(page).Length);
		await page.ClickAsync("#tab-states");
		await AddAsync(page, "button…");
		Assert.Single(page.All("#pick-list .pick-row"), static row => row.Text.Contains("Lamp", StringComparison.Ordinal));
	}

	[Fact]
	public async Task OneThatMayOnlyChoose_SaysSo_AndOffersNoRoute()
	{
		var (page, _) = await OpenAsync(Both);
		await using var closes = page;

		await page.ClickAsync("main [data-control='GEAR']");
		Assert.True(page.Has("#computed-about"));
		Assert.True(page.Has("#computed-chooses"));
		Assert.False(page.Has("#control-add"));
		// It is a state already.
		Assert.False(page.Has("#state-of-this"));

		await page.ClickAsync("main [data-control='LAMP']");
		Assert.False(page.Has("#computed-chooses"));
		Assert.True(page.Has("#control-add"));
	}

	[Fact]
	public async Task TheDetails_SayWhatItIsNow_AndWhatIsWrong()
	{
		var (page, run) = await OpenAsync(Both);
		await using var closes = page;
		await page.ClickAsync("main [data-control='GEAR']");
		run.SetComputed("gear", true);
		await page.UntilAsync(() => page.Has("#computed-now") && page.One("#computed-now").Parts == "Now | yes");
		Assert.False(page.Has(".live-problem"));
		// It has no input that could be moved here.
		Assert.False(page.Has("#source-try"));

		run.SetComputed("gear", null);
		run.Say((SetupPartKind.Source, "gear", "The ship simulator isn’t running."), (SetupPartKind.Output, "lamp", "Not this one."));
		await page.UntilAsync(() => page.Has(".live-problem"));
		Assert.Equal("The ship simulator isn’t running.", page.Text(".live-problem"));
		Assert.Equal("Now | No data", page.One("#computed-now").Parts);
		// Nothing of it has to be fixed.
		Assert.False(page.Has("#computed-details .bad"));

		// That one has nothing to say, although an output with the same key has.
		await page.ClickAsync("main [data-control='LAMP']");
		Assert.False(page.Has(".live-problem"));
		await page.ClickAsync("main [data-control='GEAR']");
		Assert.True(page.Has(".live-problem"));

		run.Say();
		await page.UntilAsync(() => !page.Has(".live-problem"));
		run.SetComputed("gear", false);
		await page.UntilAsync(() => page.One("#computed-now").Parts == "Now | no");
		Assert.False(page.Has("#computed-now .live"));
	}

	[Fact]
	public async Task WhenNothingCanSayAnything_TheTextGoes()
	{
		var (page, run) = await OpenAsync(Both);
		await using var closes = page;
		run.Say((SetupPartKind.Source, "gear", "The ship simulator isn’t running."));
		await page.ClickAsync("main [data-control='GEAR']");
		Assert.True(page.Has(".live-problem"));

		run.Forget();
		await page.UntilAsync(() => !page.Has(".live-problem"));
	}

	private static ProfileDocument WithRoute(string source) => Change("Computed", $$"""
		"layers": [{ "id": "main" }], "layerControls": [], "computed": { {{Both}} }, "routes": [
			{ "kind": "button", "id": "press", "layer": "main", "source": { "kind": "computed", "source": "{{source}}" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } }
		]
		""");

	[Fact]
	public async Task TheLists_SayWhatHasNoData()
	{
		var host = new EditorHost(Kinds, WithRoute("lamp")).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		run.Say();
		await using var page = await EditorPage.OpenAsync(host);
		await page.UntilAsync(() => run.Asked.Count > 0);
		run.Set("press", LiveRun.Button(false));
		Assert.False(page.Has(".no-data"));
		run.Set("press", new() { Active = true });
		await page.UntilAsync(() => page.Has("[data-route=press] .rt-note .no-data"));
		Assert.False(page.Has("[data-route=press] .bad"));

		await page.ClickAsync("#tab-states");
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		run.SetComputed("lamp", null);
		run.SetComputed("gear", null);
		await page.UntilAsync(() => page.All("main .row.ctl .right .no-data").Count() == 2);
		run.SetComputed("gear", false);
		await page.UntilAsync(() => page.All("main .row.ctl .right .no-data").Count() == 1);
	}

	[Fact]
	public async Task OneThatMayOnlyChoose_CantBeTheInputOfARoute()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Kinds, WithRoute("lamp")).With(Connected));
		await page.ClickAsync("[data-route=press]");
		Assert.False(page.Has(".input-refused"));

		await page.ClickAsync("#origin-in");
		var row = Assert.Single(page.All("#pick-list .pick-row.refused"));
		Assert.Contains("Gear down", row.Text, StringComparison.Ordinal);
		Assert.EndsWith("can’t press anything", row.One("[title]").Text, StringComparison.Ordinal);
		await page.ClickAsync("#pick-list .pick-row.refused");
		// The question stays.
		Assert.True(page.Has("#picker"));

		// Where only that one is found, nothing is selected, not even what would make a new one.
		await page.FocusAsync("#picker-text");
		await page.TypeAsync("gear");
		Assert.True(page.Has("#pick-list .pick-row.refused"));
		Assert.False(page.Has("#picker .pick-row.on"));
		await page.PressAsync("Enter");
		Assert.True(page.Has("#picker"));
		// The arrow keys get there, to read why.
		await page.PressAsync("ArrowDown");
		Assert.True(page.Has(".pick-first > .pick-row.on"));
		await page.PressAsync("ArrowDown");
		Assert.True(page.Has("#pick-list .pick-row.refused.on"));
	}

	[Fact]
	public async Task ARouteThatHasItAnyway_SaysWhy_BesideTheInput()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Kinds, WithRoute("gear")).With(Connected));
		await page.ClickAsync("[data-route=press]");
		await page.UntilAsync(() => page.Has(".names > .input-refused"));
		Assert.EndsWith("can't press anything, so it can't be the input of a route.", page.Text(".input-refused"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheReasonOfTheExtension_IsInTheDetails_ThePickerAndTheProblem()
	{
		const string reason = "The game doesn't allow that.";
		var with = WithRoute("gear");
		var profile = with with
		{
			Computed = with.Computed!.SetItem("switched", new()
			{
				Name = "Gear switched", Type = BuiltInSources.ButtonState,
				Settings = System.Text.Json.Nodes.JsonNode.Parse("""{ "button": { "kind": "computed", "source": "gear" }, "how": "toggle" }""")!.AsObject(),
			}),
		};
		var kinds = Kinds.Replace("\"label\": \"Ship state\"", "\"label\": \"Demo ship\"", StringComparison.Ordinal).Replace("\"choosesOnly\": true", $"\"choosesOnly\": true, \"choosesOnlyReason\": \"{reason}\"", StringComparison.Ordinal);
		await using var page = await EditorPage.OpenAsync(new EditorHost(kinds, profile).With(Connected));
		await page.ClickAsync("[data-route=press]");
		await page.UntilAsync(() => page.Has(".names > .input-refused"));
		Assert.EndsWith($"can't be the input of a route. {reason}", page.Text(".input-refused"), StringComparison.Ordinal);
		await page.ClickAsync("#origin-in");
		Assert.Equal(["Comes from Gear down. The game doesn't allow that.", reason], page.All("#pick-list .pick-row.refused .pick-why").Select(static why => why.Text).Order());
		// The marks go on beside their rows, although two of those are higher now.
		Assert.Equal(["top:250px", "top:295px", "top:350px"], page.All("#pick-list .list-mark").Select(static mark => mark["style"]).TakeLast(3));
		await page.PressAsync("Escape");

		await page.ClickAsync("#tab-states");
		await page.ClickAsync("main [data-control='GEAR']");
		Assert.Equal($"{reason} You can use this for modes, curves and lights.", page.Text("#computed-chooses"));
		Assert.False(page.Has("#source-try"));
		Assert.Equal("Demo ship", page.Text("#computed-details .axis-title"));
		Assert.Equal(2, page.All("[data-use]").Count());

		// Nothing here leads to a route that would only be an error.
		await page.ClickAsync("main [data-control='SWITCHED']");
		Assert.Equal($"This comes from Gear down. {reason} You can use this for modes, curves and lights.", page.Text("#state-chooses"));
		Assert.False(page.Has("#control-add"));
		await page.PressAsync("Enter");
		Assert.False(page.Has("#picker"));
	}
}
