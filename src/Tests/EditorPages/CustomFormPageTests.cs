using System.Text.Json.Nodes;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>
/// The form for the settings of own code: in a route, in a step and in a computed input. For numbers see <see cref="CustomNumbersPageTests"/>.
/// The code isn't built here, so what is edited waits as a draft.
/// </summary>
public sealed class CustomFormPageTests
{
	private const string Help = "The second paragraph.";

	private const string Kinds =
		$$"""
		{ "type": "globals.mouseAssist", "category": "modifier", "description": "Adds the mouse to a stick.\n\n{{Help}}", "properties": [
		  { "name": "mouseDelta", "value": "axisSource", "required": true, "accepts": ["mouseAxis"], "mouseMode": "delta", "description": "The mouse axis." },
		  { "name": "limit", "value": "ratio", "required": false, "default": 1, "min": 0, "max": 1, "description": "How far the mouse alone can push the axis." },
		  { "name": "stickCurve", "value": "modifier", "required": false, "nullable": true, "default": null },
		  { "name": "reset", "value": "buttonSource", "required": false, "nullable": true, "default": null } ] },
		{ "type": "contoso.smooth", "category": "modifier", "package": "Contoso.Smooth", "label": "Smooth", "properties": [{ "name": "time", "value": "duration", "required": false, "default": 20, "min": 0 }] },
		{ "type": "globals.chord", "category": "macroAction", "description": "Presses or releases several buttons in the same frame.\n\n{{Help}}", "properties": [
		  { "name": "buttons", "value": "buttonTarget", "required": true, "list": true, "accepts": ["outputButton"] }, { "name": "release", "value": "bool", "required": false, "default": false } ] },
		{ "type": "globals.sayKey", "category": "macroAction", "properties": [{ "name": "key", "value": "key", "required": true }] },
		{ "type": "globals.pull", "category": "source", "output": "axis", "centered": false, "description": "Half of a stick.\n\n{{Help}}", "properties": [{ "name": "limit", "value": "ratio", "required": false, "default": 1, "min": 0, "max": 1 }] },
		{ "type": "test.everything", "category": "modifier", "properties": [
		  { "name": "flag", "value": "bool", "required": false, "default": false }, { "name": "text", "value": "text", "required": false, "default": "" },
		  { "name": "choice", "value": "enum", "required": false, "default": "always", "options": ["always", "moving"] }, { "name": "key", "value": "key", "required": false, "nullable": true, "default": null },
		  { "name": "mouseButton", "value": "mouseButton", "required": false, "nullable": true, "default": null }, { "name": "stick", "value": "inputDevice", "required": false, "nullable": true, "default": null },
		  { "name": "output", "value": "outputDevice", "required": false, "nullable": true, "default": null }, { "name": "mode", "value": "layer", "required": false, "nullable": true, "default": null },
		  { "name": "press", "value": "buttonTarget", "required": false, "nullable": true, "default": null }, { "name": "step", "value": "macroAction", "required": false, "nullable": true, "default": null },
		  { "name": "need", "value": "buttonSource", "required": true }, { "name": "ratios", "value": "ratio", "required": false, "list": true, "default": [], "min": 0, "max": 1 },
		  { "name": "whole", "value": "integer", "required": false, "integer": true, "default": 0 }, { "name": "future", "value": "fromANewerLibrary", "required": false } ] }
		""";

	private static readonly ProfileDocument _Profile = Change("Form",
		$$"""
		"layers": [{ "id": "main" }, { "id": "aim", "name": "Aim", "onActivated": [{ "kind": "custom", "type": "globals.chord", "values": { "buttons": [] } }] }], "layerControls": [],
		"computed": { "cs-1": { "name": "Pull", "type": "globals.pull", "settings": {} } },
		"routes": [
		  {{AxisRoute("plain", "left", "x", "x")}},
		  {{AxisRoute("all", "left", "y", "y", more: """, "modifier": { "kind": "custom", "type": "test.everything", "values": { "need": { "kind": "button", "device": "left", "button": 2 } } }""")}},
		  { "kind": "macro", "id": "macro", "layer": "main", "source": { "kind": "button", "device": "left", "button": 5 }, "onPress": [
		    { "kind": "press", "output": "vjoy", "button": 3 }, { "kind": "wait", "durationMs": 20 }, { "kind": "release", "output": "vjoy", "button": 3 },
		    { "kind": "custom", "type": "globals.chord", "values": { "buttons": [{ "kind": "outputButton", "output": "vjoy", "button": 1 }] } }] },
		  { "kind": "axis", "id": "computed", "layer": "main", "source": { "kind": "computed", "source": "cs-1" }, "target": { "output": "vjoy", "axis": "z" } }
		]
		""");

	private static async Task<EditorPage> OpenAsync(string route, ProfileDocument? profile = null)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(Kinds, profile ?? _Profile).With(Connected));
		await page.ClickAsync("main [data-route=plain]");
		await page.UntilAsync(() => page.All("#curve-select option").Any(static option => option.Text.StartsWith("Mouse assist", StringComparison.Ordinal)));
		await page.ClickAsync($"main [data-route={route}]");
		return page;
	}

	private static string Field(string setting, int route = 1) => $"#custom-routes-{route}--modifier-values-{setting}";
	private static string Setting(string setting) => $"aside [data-setting={setting}]";
	private static string[] Problems(EditorPage page, string setting) => [..page.One(Setting(setting)).All(".custom-problem").Select(static problem => problem.Text)];
	private static string ToFix(EditorPage page) => page.Has("#to-fix") ? page.Text("#to-fix") : "";
	private static string[] Offered(EditorPage page) => [..page.All("#pick-list .pick-row").Select(static row => row.One(".nm").Text)];

	private static async Task PickAsync(EditorPage page, string field, params string[] answers)
	{
		await page.ClickAsync(field);
		await page.AnswerAsync(answers);
	}

	private static async Task ValuesAsync(EditorPage page, int route, Func<JsonObject, bool> isRight) =>
		await page.UntilAsync(() => page.Host.Store.ReadDraft("form", BranchList.MainId) is { } draft && JsonNode.Parse(draft)!["document"]!["routes"]![route]!["modifier"]?["values"] is JsonObject values && isRight(values));

	private static Task IsRightAsync(EditorPage page) => page.UntilAsync(() => ToFix(page) == "");

	[Fact]
	public async Task AModifier_IsChosenWithWhereItComesFrom_AndAsksForWhatItNeeds()
	{
		await using var page = await OpenAsync("plain");
		string[] options = [..page.All("#curve-select option").Select(static option => option.Text)];
		Assert.Contains("Smooth, Contoso.Smooth", options);
		Assert.DoesNotContain(options, static option => option.Contains("Chord", StringComparison.Ordinal));

		await page.ChooseAsync("#curve-select", "Mouse assist, your own code");
		Assert.False(page.Has("#graph"));
		Assert.True(page.Has("#custom-graph"));
		await page.UntilAsync(() => ToFix(page) == "1 to fix");
		Assert.Equal(["This needs a value."], Problems(page, "mouseDelta"));
		Assert.False(page.Has("#custom-path"));
		// The problem leads to the field, also from another route.
		await page.ClickAsync("main [data-route=all]");
		await page.ClickAsync("#to-fix");
		await page.ClickAsync(".row.problem");
		Assert.Equal(Field("mouseDelta", 0)[1..], page.FocusedId);

		await page.ClickAsync(Field("mouseDelta", 0));
		Assert.NotEmpty(Offered(page));
		Assert.DoesNotContain("Brake lever", Offered(page));
		await page.AnswerAsync("X");
		await IsRightAsync(page);
		await page.UntilAsync(() => page.Has("#custom-path"));
		await ValuesAsync(page, 0, static values => values is { Count: 1 } && (string?)values["mouseDelta"]!["mode"] == "delta");

		await page.ChooseAsync("#curve-select", "Linear");
		Assert.True(page.Has("#graph"));
	}

	[Fact]
	public async Task AValueThatIsWrong_Stays_WithItsMessage_AndTheUsualOneLeavesTheFile()
	{
		await using var page = await OpenAsync("plain");
		await page.ChooseAsync("#curve-select", "Mouse assist, your own code");
		await PickAsync(page, Field("mouseDelta", 0), "X");
		await IsRightAsync(page);
		var limit = Field("limit", 0);

		await page.EnterAsync(limit, "50");
		await page.EnterAsync(limit, "150");
		await page.UntilAsync(() => Problems(page, "limit").Length == 1);
		Assert.Equal(("150", "true"), (page.One(limit).Value, page.One(limit)["aria-invalid"]));
		await page.ClickAsync("#undo");
		await IsRightAsync(page);
		Assert.Equal("50", page.One(limit).Value);

		await page.FocusAsync(limit);
		await page.PressAsync("ArrowUp");
		await page.PressAsync("ArrowUp");
		await page.PressAsync("Tab");
		Assert.Equal("52", page.One(limit).Value);
		await page.ClickAsync("#undo");
		Assert.Equal("50", page.One(limit).Value);
		await page.EnterAsync(limit, "100");
		Assert.Equal(("", "100"), (page.One(limit).Value, page.One(limit)["placeholder"]));

		await page.EnterAsync($"{Field("mouseDelta", 0)}-counts", "800");
		await PickAsync(page, Field("reset", 0), "Left trigger");
		Assert.Equal("Left trigger", page.Text(Field("reset", 0)));
		await ValuesAsync(page, 0, static values => !values.ContainsKey("limit") && (int?)values["mouseDelta"]!["countsPerUnit"] == 800 && (int?)values["reset"]?["button"] == 1);
	}

	[Fact]
	public async Task ASettingCanBeAModifier_WithItsOwnForm()
	{
		await using var page = await OpenAsync("plain");
		await page.ChooseAsync("#curve-select", "Mouse assist, your own code");
		await PickAsync(page, Field("mouseDelta", 0), "X");
		var curve = Field("stickCurve", 0);

		await page.ClickAsync(curve);
		Assert.Contains("Smooth", Offered(page));
		await page.AnswerAsync("Own curve");
		await page.EnterAsync($"{curve}-exponent", "2");
		Assert.Equal("2", page.One($"{curve}-exponent").Value);
		await PickAsync(page, curve, "Smooth");
		Assert.True(page.Has($"{Setting("stickCurve")} .custom-inner [data-setting=time]"));

		await page.EnterAsync($"{curve}-values-time", "-5");
		await page.UntilAsync(() => Problems(page, "stickCurve").Length == 1);
		await page.ClickAsync("#undo");
		await IsRightAsync(page);
		await page.ClickAsync($"{Setting("stickCurve")} .custom-pick > .q");
		Assert.Equal("None", page.Text(curve));
	}

	[Fact]
	public async Task EveryKindOfValue_IsSaved()
	{
		await using var page = await OpenAsync("all");
		Assert.Equal(14, page.All("aside .custom-setting").Count);

		await page.EnterAsync(Field("text"), "hello");
		await page.EnterAsync(Field("future"), """{"a": 1}""");
		await page.ClickAsync(Field("flag"));
		await page.ChooseAsync(Field("choice"), Option(Field("choice"), "moving"));
		await page.ChooseAsync(Field("mouseButton"), Option(Field("mouseButton"), "right"));
		await page.ChooseAsync(Field("stick"), "Left stick");
		await page.ChooseAsync(Field("output"), "vJoy 1");
		await page.ChooseAsync(Field("mode"), "Aim");
		await PickAsync(page, Field("key"), "F5");
		await PickAsync(page, Field("press"), "Fire");
		await PickAsync(page, Field("step"), "Fire");
		Assert.Equal("Press", page.One($"{Setting("step")} select").Value);
		await page.ChooseAsync($"{Setting("step")} select", "Release");
		await PickAsync(page, Field("need"), "Left trigger");

		await page.ClickAsync($"{Setting("ratios")} .custom-add");
		await page.ClickAsync($"{Setting("ratios")} .custom-add");
		await page.EnterAsync($"{Field("ratios")}-1-", "400");
		await page.UntilAsync(() => Problems(page, "ratios").Length == 1 && page.All($"{Setting("ratios")} .custom-entry")[1].Find(".custom-problem") is not null);
		await page.ClickAsync(page.All($"{Setting("ratios")} .custom-entry > .q")[1]);
		await page.EnterAsync(Field("whole"), "1.5");
		await page.UntilAsync(() => Problems(page, "whole").Length == 1);
		await page.EnterAsync(Field("whole"), "7");
		await IsRightAsync(page);

		await ValuesAsync(page, 1, static values => JsonNode.DeepEquals(Sorted(values), Sorted(JsonNode.Parse(
			"""
			{ "text": "hello", "future": { "a": 1 }, "flag": true, "choice": "moving", "mouseButton": "right", "stick": "left", "output": "vjoy", "mode": "aim", "key": "F5", "whole": 7, "ratios": [0],
			  "press": { "kind": "outputButton", "output": "vjoy", "button": 1 }, "step": { "kind": "release", "output": "vjoy", "button": 1 }, "need": { "kind": "button", "device": "left", "button": 1 } }
			""")!.AsObject())));

		string Option(string list, string value) => page.All($"{list} option").Single(option => option["value"] == value).Text;
		static JsonObject Sorted(JsonObject values) => new(values.OrderBy(static value => value.Key, StringComparer.Ordinal).Select(static value => KeyValuePair.Create(value.Key, value.Value?.DeepClone())));
	}

	[Fact]
	public async Task WhatOnlyTheCodeRefuses_IsSaidAtItsField()
	{
		await using var page = await OpenAsync("all");

		page.Host.SetBuild(more: """, "refused": { "path": "routes[1].modifier.values.text", "message": "'test.everything' refuses this: too long" }""");
		await page.UntilAsync(() => Problems(page, "text") is [var problem] && problem.Contains("too long", StringComparison.Ordinal));

		page.Host.SetBuild();
		await page.UntilAsync(() => Problems(page, "text").Length == 0);
	}

	[Fact]
	public async Task AStep_IsSaidInWords_AndItsFormFollowsItWhenItMoves()
	{
		const string what = "#macro-press-1-what";
		const string values = "#custom-routes-2--onPress-3--values-";
		await using var page = await OpenAsync("macro");
		Assert.Contains("Buttons: Fire", page.Text(what), StringComparison.Ordinal);

		await page.ClickAsync(what);
		Assert.True(page.Has("#custom-step"));
		await page.ClickAsync($"{values}release");
		Assert.Contains("Release: on", page.Text(what), StringComparison.Ordinal);
		await PickAsync(page, $"{values}buttons", "Landing gear");
		Assert.Contains("Landing gear", page.Text(what), StringComparison.Ordinal);

		await page.FocusAsync("#macro-press-1-grip");
		await page.PressAsync("Alt+ArrowUp");
		Assert.True(page.Has("#custom-routes-2--onPress-0--values-release"));
		await page.PressAsync("Ctrl+d");
		Assert.Equal(3, page.All("#macro-press .pick-step").Count);
		await page.ClickAsync("#macro-press-0 [aria-label='Remove step']");
		Assert.Equal(2, page.All("#macro-press .pick-step").Count);
	}

	[Fact]
	public async Task AStepWithOneSetting_HasItInItsRow()
	{
		await using var page = await OpenAsync("macro");

		await page.ClickAsync("#macro-press-add");
		Assert.Equal(["Custom actions", "New, from extensions"], page.All("#pick-list .pick-head").Select(static head => head.Text).Where(static head => head.Contains("ustom", StringComparison.Ordinal) || head.Contains("extensions", StringComparison.Ordinal)));
		Assert.DoesNotContain("Mouse assist", Offered(page));
		await page.AnswerAsync("Say key");
		var last = page.All("#macro-press .pick-step").Last();
		await page.ClickAsync(last.One(".custom-row button"));
		await page.AnswerAsync("F5");
		Assert.Contains("F5", page.All("#macro-press .pick-step").Last().Text, StringComparison.Ordinal);

		await page.UntilAsync(() => page.Host.Store.ReadDraft("form", BranchList.MainId)?.Contains("globals.sayKey", StringComparison.Ordinal) == true);
	}

	[Fact]
	public async Task TheStepOfAMode_ShowsItsFormInTheDetails()
	{
		await using var page = await OpenAsync("plain");
		await page.ClickAsync("[data-mode=aim]");
		await page.ClickAsync(".mode-step .mode-text");
		Assert.True(page.Has("aside #custom-step"));

		await PickAsync(page, "#custom-layers-1--onActivated-0--values-buttons", "Fire");
		Assert.Contains("Fire", page.Text(".mode-step .mode-text"), StringComparison.Ordinal);
		await page.UntilAsync(() => ToFix(page) == "");
		await page.ClickAsync("#custom-step-close");
		Assert.False(page.Has("#custom-step"));
	}

	[Fact]
	public async Task ATypeThatIsNotThere_KeepsItsSettings_AndSaysSoInItsRow()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Kinds, Change("Gone",
			$$"""
			"layers": [{ "id": "main" }], "layerControls": [], "routes": [
			  {{AxisRoute("gone", "left", "x", "x", more: """, "modifier": { "kind": "custom", "type": "other.gone", "values": { "keep": 3 } }""")}},
			  { "kind": "macro", "id": "macro", "layer": "main", "source": { "kind": "button", "device": "left", "button": 5 }, "onPress": [{ "kind": "custom", "type": "other.step", "values": { "a": 1 } }] }
			]
			""")) { IsRunning = true }.With(Connected));
		await page.UntilAsync(() => ToFix(page) == "2 to fix");

		Assert.Contains("missing", page.Text("main [data-route=gone]"), StringComparison.Ordinal);
		Assert.True(page.Has("main [data-route=macro] .rt-note.bad"));
		await page.ClickAsync("main [data-route=gone]");
		Assert.Equal("This needs other.gone. Its settings are kept.", page.Text("[data-needs='other.gone']"));
		await page.ClickAsync("main [data-route=macro]");
		Assert.Contains("needs other.step", page.Text("#macro-press"), StringComparison.Ordinal);
		await page.ClickAsync("main [data-route=gone]");
		await page.EnterAsync("#nmOut", "Renamed");
		await page.UntilAsync(() => page.Has("#apply"));
		Assert.True(page.One("#apply").IsDisabled);

		// It may be there when the code is built, and until then the app decides.
		page.Host.SetBuild("building");
		await IsRightAsync(page);
		Assert.False(page.One("#apply").IsDisabled);
	}

	/// <summary>With its paragraphs apart, above the form. And a tooltip has no full stop where there is no help.</summary>
	[Fact]
	public async Task TheHelpOfAType_IsAboveItsForm()
	{
		await using var page = await OpenAsync("plain");
		await page.ChooseAsync("#curve-select", "Mouse assist, your own code");
		Check("aside", "Adds the mouse to a stick.");
		Assert.Equal(["Mouse delta. The mouse axis.", "Limit. How far the mouse alone can push the axis.", "Stick curve", "Reset"], page.All("aside .custom-setting > label").Select(static label => label["title"]!));

		await page.ClickAsync("main [data-route=macro]");
		await page.ClickAsync("#macro-press-1-what");
		Check("#custom-step", "Presses or releases several buttons in the same frame.");

		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Computed]");
		await page.ClickAsync("main [data-control=CS-1]");
		Check("#computed-details", "Half of a stick.");

		void Check(string scope, string first) => Assert.Contains(page.All($"{scope} p.note"), note => note.RawText.EndsWith($"{first}\n\n{Help}", StringComparison.Ordinal));
	}
}