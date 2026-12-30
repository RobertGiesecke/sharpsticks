using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Outputs of extensions in the page: choosing one, its settings at each place that has one, and the list of all outputs.</summary>
public sealed class ExtensionOutputPageTests
{
	private const string Kinds =
		"""
		{ "type": "contoso.shift", "category": "output", "package": "Contoso.Stick", "label": "Stick shift", "description": "Switches a shift of the stick on.", "properties": [
		  { "name": "stick", "value": "inputDevice", "required": true },
		  { "name": "state", "value": "enum", "required": false, "default": "shift1", "options": ["shift1", "shift2", "detents"] },
		  { "name": "slow", "value": "bool", "required": false, "default": false, "advanced": true } ] },
		{ "type": "globals.lamp", "category": "output", "properties": [{ "name": "path", "value": "text", "required": false, "default": "" }] },
		{ "type": "globals.sayKey", "category": "macroAction", "properties": [{ "name": "key", "value": "key", "required": true }] }
		""";

	private const string Packages = """ "packages": [{ "id": "Contoso.Stick", "version": "1.0.0" }] """;

	private static string Shift(string state, string kind = "custom") =>
		$$"""{ "kind": "{{kind}}", "type": "contoso.shift", "package": "Contoso.Stick", "values": { "stick": "left", "state": "{{state}}" } }""";

	private static ProfileDocument Profile() => Change("Shifts",
		$$"""
		{{Packages}}, "layers": [{ "id": "main" }, { "id": "aim", "name": "Aim", "onActivated": [{{Shift("shift2", "pressCustom")}}], "onDeactivated": [{{Shift("shift2", "releaseCustom")}}] }], "layerControls": [],
		"routes": [
		  { "kind": "button", "id": "plain", "layer": "main", "source": { "kind": "button", "device": "left", "button": 1 }, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } },
		  { "kind": "button", "id": "shift", "layer": "main", "source": { "kind": "button", "device": "left", "button": 2 }, "target": {{Shift("shift1")}} },
		  { "kind": "macro", "id": "macro", "layer": "main", "source": { "kind": "button", "device": "left", "button": 5 }, "onPress": [{{Shift("detents", "pressCustom")}}, { "kind": "wait", "durationMs": 20 }, {{Shift("detents", "releaseCustom")}}] },
		  { "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "pedals", "axis": "slider1" }, "zones": [{ "id": "z1", "min": 0.5, "max": 1, "target": {{Shift("shift1")}} }] }
		]
		""");

	private static async Task<EditorPage> OpenAsync(string route)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(Kinds, Profile()).With(Connected));
		await page.UntilAsync(() => page.Text("main [data-route=shift]").Contains("Stick shift", StringComparison.Ordinal));
		await page.ClickAsync($"main [data-route={route}]");
		return page;
	}

	private static string ToFix(EditorPage page) => page.Has("#to-fix") ? page.Text("#to-fix") : "";
	private static ProfileDocument Edited(EditorPage page) => page.Host.Edited("shifts");
	private static T Route<T>(EditorPage page, string id) where T : RouteDto => (T)Edited(page).Routes!.Value.Single(route => route.Id == id);
	private static string? Setting(ButtonTargetDto? target, string name) => (target as CustomButtonTargetDto)?.Values[name]?.ToString();

	/// <summary>With the settings of a route, and with the output itself in the list of all.</summary>
	[Fact]
	public async Task WhatKeepsItFromWorking_IsSaidAtBothPlaces()
	{
		var host = new EditorHost(Kinds, Profile()).With(Connected);
		var run = new LiveRun(host);
		run.Say();
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=shift]");
		Assert.False(page.Has(".live-problem"));
		run.Say((SetupPartKind.Output, """contoso.shift contoso.stick {"state":"shift1","stick":"left"}""", "The stick isn’t there."));
		await page.UntilAsync(() => page.Has(".output-settings .live-problem"));
		Assert.Equal("The stick isn’t there.", page.Text(".live-problem"));

		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync(page.All("main .row.ctl").First(static row => row.Text.Contains("Shift 1", StringComparison.Ordinal)));
		Assert.Equal("The stick isn’t there.", page.Text("#control-uses .live-problem"));
		await page.ClickAsync(page.All("main .row.ctl").First(static row => row.Text.Contains("Shift 2", StringComparison.Ordinal)));
		Assert.False(page.Has(".live-problem"));
	}

	[Fact]
	public async Task ARoute_GetsOne_AndAsksForWhatItNeeds()
	{
		await using var page = await OpenAsync("plain");
		await page.ClickAsync("#origin-out");
		Assert.Contains("New, from extensions", page.All("#pick-list .pick-head").Select(static head => head.Text));
		// Steps are no outputs.
		Assert.DoesNotContain("Say key", page.All("#pick-list .pick-row .nm").Select(static name => name.Text));
		// Those in use are offered too, with their settings.
		Assert.Contains("Stick shift: Left stick, Shift 1", page.All("#pick-list .pick-row .nm").Select(static name => name.Text));
		await page.ClickAsync(page.All("#pick-list .pick-row").Single(static row => row.One(".nm").Text == "Stick shift"));
		Assert.Equal("Stick shift", page.Text("#origin-out"));
		Assert.Contains("Switches a shift of the stick on.", page.Text("aside .output-settings"), StringComparison.Ordinal);
		await page.UntilAsync(() => ToFix(page) == "1 to fix");
		await page.ClickAsync("main [data-route=macro]");
		await page.ClickAsync("#to-fix");
		Assert.Contains("Stick shift needs a value for Stick.", page.Text(".row.problem"), StringComparison.Ordinal);
		await page.ClickAsync(".row.problem");
		Assert.Equal("custom-routes-0--target-values-stick", page.FocusedId);

		await page.ChooseAsync("#custom-routes-0--target-values-stick", "Left stick");
		await page.UntilAsync(() => ToFix(page) == "");
		var choice = page.All("#custom-routes-0--target-values-state option").Single(static option => option["value"] == "shift2").Text;
		await page.ChooseAsync("#custom-routes-0--target-values-state", choice);
		Assert.Contains("Left stick, Shift 2", page.Text("main [data-route=plain]"), StringComparison.Ordinal);
		await page.UntilAsync(() => Setting(Route<ButtonRouteDto>(page, "plain").Target, "state") == "shift2");

		await page.ClickAsync("#undo");
		Assert.DoesNotContain("Shift 2", page.Text("main [data-route=plain]"), StringComparison.Ordinal);
	}

	/// <summary>The page shows the route before the app has told it about the types.</summary>
	[Fact]
	public async Task ItsName_ComesWithTheTypes_AlsoWhereItIsShownAlready()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Kinds, Profile()).With(Connected));
		await page.ClickAsync("main [data-route=shift]");

		await page.UntilAsync(() => page.Text("#origin-out") == "Stick shift: Left stick, Shift 1");

		var card = await page.CardAsync("#origin-out");
		Assert.Contains("From | Contoso.Stick", card, StringComparison.Ordinal);
		Assert.Contains("Switches a shift of the stick on.", card, StringComparison.Ordinal);
		Assert.DoesNotContain("{", card, StringComparison.Ordinal);
	}

	[Fact]
	public async Task AZone_HasItsSettingsBelowItsOutput()
	{
		await using var page = await OpenAsync("zones");
		const string state = "#custom-routes-3--zones-0--target-values-state";

		await page.ChooseAsync(state, page.All($"{state} option").Single(static option => option["value"] == "detents").Text);

		Assert.Contains("Detents", page.Text("#zone-0-output"), StringComparison.Ordinal);
		await page.UntilAsync(() => Setting(Route<ZonesRouteDto>(page, "zones").Zones[0].Target, "state") == "detents");
	}

	/// <summary>A tap presses and releases the same output. Settings of only one of the two would leave the other one pressed.</summary>
	[Fact]
	public async Task ATapInAMacro_IsOneStep_AndItsSettingsAreThoseOfBoth()
	{
		await using var page = await OpenAsync("macro");
		Assert.Single(page.All("#macro-press .pick-step"));
		Assert.False(page.Has("#custom-step"));

		await page.ClickAsync("#macro-press-0-settings");
		var state = $"#{page.All("#custom-step select").Single(static list => list["id"]!.EndsWith("-state", StringComparison.Ordinal))["id"]}";
		await page.ChooseAsync(state, page.All($"{state} option").Single(static option => option["value"] == "shift2").Text);
		Assert.Contains("Shift 2", page.Text("#macro-press"), StringComparison.Ordinal);
		await page.UntilAsync(() => Route<MacroRouteDto>(page, "macro").OnPress is [PressCustomDto press, WaitDto, ReleaseCustomDto release]
			&& press.Target.Equals(release.Target) && Setting(press.Target, "state") == "shift2");

		await page.ClickAsync("#macro-press-0-settings");
		Assert.False(page.Has("#custom-step"));
	}

	[Fact]
	public async Task AStepOfAMode_CanPressOne()
	{
		await using var page = await OpenAsync("plain");
		await page.ClickAsync("[data-mode=aim]");
		Assert.Contains("Left stick, Shift 2", page.Text(".mode-step .mode-text"), StringComparison.Ordinal);

		await page.ClickAsync(".mode-step .step-settings");
		Assert.True(page.Has("aside #custom-step"));
	}

	[Fact]
	public async Task TheListOfOutputs_HasThoseInUse_AndTheOthersToo()
	{
		await using var page = await OpenAsync("plain");
		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-device=Extensions]");
		string[] rows = [..page.All("#controls .row.ctl").Select(static row => row.Parts)];

		Assert.Equal(
		[
			"Stick shift | Left stick, Detents | ← | Left stick · | Button 5",
			"Stick shift | Left stick, Shift 1 | ← | Gimbal button | , | Left toe",
			// Only the steps of another mode use it.
			"Stick shift | Left stick, Shift 2 | ← | Aim",
			"Lamp | New, with its own settings",
			"Stick shift | New, with its own settings",
		], rows);
		// The types to make a new one of are no outputs.
		Assert.Equal("All 3", page.Text("[data-scope=All]"));
	}

	[Fact]
	public async Task OneWhosePackageIsGone_KeepsItsSettings_AndSaysSo()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost("""{ "type": "globals.lamp", "category": "output", "properties": [] }""", Profile()) { IsRunning = true }.With(Connected));
		await page.UntilAsync(() => ToFix(page) != "");

		await page.ClickAsync("main [data-route=shift]");
		Assert.Contains("contoso.shift", page.Text("aside .output-settings"), StringComparison.Ordinal);
		Assert.Contains("Its settings are kept.", page.Text("aside .output-settings"), StringComparison.Ordinal);
		Assert.Equal("shift1", Setting(Route<ButtonRouteDto>(page, "shift").Target, "state"));
	}
}
