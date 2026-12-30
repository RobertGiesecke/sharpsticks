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

	private static string[] Rows(EditorPage page) => [..page.All("main .row.ctl").Select(static row => row.Text)];

	[Fact]
	public async Task Add_OffersTheButtonsOfExtensions_AndTheNewOneIsAStateToo()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;

		await page.ClickAsync("#state-add-custom");
		Assert.Equal(["Lamp", "Ship state"], page.All("#pick-list .pick-row").Select(static row => row.One(".nm").Text));
		Assert.Contains("one from an extension", page.Text("#no-control"), StringComparison.Ordinal);
		await page.AnswerAsync("Ship state");
		Assert.Contains("Ship state", Assert.Single(Rows(page)), StringComparison.Ordinal);

		await page.EnterAsync("#computed-name", "Gear down");
		Assert.Contains("Gear down", Assert.Single(Rows(page)), StringComparison.Ordinal);
		await page.ClickAsync("#computed-invert");
		await page.UntilAsync(() => page.Host.Edited("computed").Computed?.Values.ToArray() is [{ Type: "demo.shipState", Name: "Gear down", Inverted: true }]);

		await page.ClickAsync("#computed-remove");
		Assert.Empty(Rows(page));
	}

	[Fact]
	public async Task WithoutSuchAnExtension_ThereIsNothingToAdd()
	{
		var (page, _) = await OpenAsync(kinds: """{ "type": "demo.fuel", "category": "source", "output": "axis", "centered": false, "properties": [] }""");
		await using var closes = page;
		Assert.True(page.Has("#state-add-button"));
		Assert.False(page.Has("#state-add-custom"));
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
		await page.ClickAsync("#state-add-button");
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
		await page.UntilAsync(() => page.Has("#computed-now") && page.One("#computed-now").Parts == "Now | pressed");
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
		await page.UntilAsync(() => page.One("#computed-now").Parts == "Now | released");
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
		Assert.Contains("may only choose modes and curves", row.Text, StringComparison.Ordinal);
		await page.ClickAsync("#pick-list .pick-row.refused");
		// The question stays.
		Assert.True(page.Has("#picker"));

		// Where only that one is found, nothing is selected, not even what would make a new one.
		await page.FocusAsync("#picker-text");
		await page.TypeAsync("gear");
		Assert.True(page.Has("#pick-list .pick-row.refused"));
		Assert.False(page.Has("#pick-list .pick-row.on"));
		await page.PressAsync("Enter");
		Assert.True(page.Has("#picker"));
		// The arrow keys get there, to read why.
		await page.PressAsync("ArrowDown");
		Assert.True(page.Has("#pick-list .pick-row.refused.on"));
	}

	[Fact]
	public async Task ARouteThatHasItAnyway_SaysWhy_BesideTheInput()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Kinds, WithRoute("gear")).With(Connected));
		await page.ClickAsync("[data-route=press]");
		await page.UntilAsync(() => page.Has(".names > .input-refused"));
		Assert.EndsWith("may only choose modes and curves, so it can't be the input of a route.", page.Text(".input-refused"), StringComparison.Ordinal);
	}
}
