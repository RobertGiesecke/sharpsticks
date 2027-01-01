using System.Text.Json;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What an extension offers, read at once by a mode, a rule or an expression, without a state for it.</summary>
public sealed class DirectPageTests
{
	private const string Kinds =
		"""
		{ "type": "demo.state", "category": "source", "output": "button", "package": "Demo.Game", "label": "Demo Game state", "choosesOnly": true,
		  "properties": [{ "name": "field", "value": "text", "required": true }, { "name": "hold", "value": "integer", "required": false, "default": 0, "advanced": true }],
		  "entries": [
		    { "name": "Landed", "group": "Flight", "description": "On a pad.", "values": { "field": "landed" } },
		    { "name": "Decoupled", "group": "Flight", "values": { "field": "decoupled" } }] },
		{ "type": "demo.value", "category": "source", "output": "axis", "centered": false, "package": "Demo.Game", "label": "Demo Game value", "properties": [{ "name": "field", "value": "text", "required": true }],
		  "entries": [{ "name": "Shields", "group": "Flight", "values": { "field": "shields" } }] },
		{ "type": "demo.stick", "category": "source", "output": "button", "package": "Demo.Stick", "label": "Demo Stick state", "properties": [{ "name": "device", "value": "inputDevice", "vendor": 1, "required": true }],
		  "entries": [{ "name": "Shift", "values": {} }] },
		{ "type": "demo.light", "category": "valueOutput", "package": "Demo.Stick", "label": "Demo Stick light", "properties": [{ "name": "color", "value": "string", "required": false }] }
		""";

	private const string Landed = """{ "kind": "extension", "type": "demo.state", "package": "Demo.Game", "settings": { "field": "landed" } }""";
	private const string State = """ "down": { "name": "On the ground", "type": "demo.state", "package": "Demo.Game", "settings": { "field": "landed" } } """;
	private const string Field = "#mode-condition-formula";

	private static string Hold(string source, string layer = "landing") => $$"""{ "kind": "hold", "id": "h-{{layer}}", "source": {{source}}, "layer": "{{layer}}" }""";

	private static ProfileDocument Profile(string controls = "", string computed = "") => Change("Direct", $$"""
		"layers": [{ "id": "main" }, { "id": "landing", "name": "Landing" }, { "id": "other", "name": "Other" }], "layerControls": [{{controls}}], "computed": { {{computed}} }, "routes": [ {{AxisRoute("plain", "left", "x", "x")}} ]
		""");

	private static async Task<EditorPage> OpenAsync(string controls = "", string computed = "", string kinds = Kinds)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(kinds, Profile(controls, computed)).With(Connected));
		await page.ClickAsync("[data-mode=landing]");
		return page;
	}

	private static CustomKinds Types()
	{
		using var json = JsonDocument.Parse($"[{Kinds}]");
		return CustomKinds.ReadSchemas(json.RootElement);
	}

	private static string When(EditorPage page)
	{
		// The page has its own.
		CustomNames.UseFor(new() { Kinds = Types() });
		var profile = page.Host.Edited("direct");
		return string.Join(", ", ModeTree.Controls(profile, "landing").Select(control => ExpressionText.Describe(profile, control.Source)));
	}

	private static string Written(EditorPage page) => ProfileJson.Write(page.Host.Edited("direct"));

	[Fact]
	public async Task AMode_ReadsIt_WithoutAState()
	{
		var page = await OpenAsync();
		await using var closes = page;
		await page.ClickAsync("#mode-button-0");
		// There can be a hundred of these, so nobody sees them unasked.
		Assert.DoesNotContain(page.All("#picker .pick-row .nm"), static name => name.Text == "Landed");
		await page.AnswerAsync("Landed");
		await page.UntilAsync(() => When(page) == "Demo Game.Landed");
		Assert.Contains("\"kind\": \"extension\"", Written(page), StringComparison.Ordinal);
		Assert.DoesNotContain("\"computed\": {", Written(page), StringComparison.Ordinal);
		Assert.Contains("Landed", page.Text("#mode-button-0"), StringComparison.Ordinal);

		// Now it is an input of the profile, and the list opens with it.
		await page.ClickAsync("#mode-button-0");
		Assert.Equal("Landed", page.One("#picker .pick-row[aria-selected=true] .nm").Text);
		await page.PressAsync("Escape");

		await page.ClickAsync("#tab-states");
		Assert.DoesNotContain(page.All("main .row.ctl"), static row => row.Text.Contains("Landed", StringComparison.Ordinal));
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Demo Game']");
		await page.ClickAsync(page.All("main .row.ctl").Single(static row => row["data-control"] == "Flight/Landed"));
		Assert.Contains("Read by mode Landing", page.Text("[data-read=direct]"), StringComparison.Ordinal);

		// A state of it can still be made, and then the lists show only that one.
		await page.ClickAsync("#reported-add");
		await page.UntilAsync(() => page.Host.Edited("direct").Computed!.Count == 2);
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("#mode-button-0");
		await page.FillAsync("#picker-text", "landed");
		Assert.Single(page.All("#picker #pick-list .pick-row"), static row => row.One(".nm").Text == "Landed");
	}

	/// <summary>It can be written as the lists show it, also before anything in the profile reads it.</summary>
	[Fact]
	public async Task AFormula_NamesItByItsExtension()
	{
		var page = await OpenAsync();
		await using var closes = page;
		await page.ClickAsync("#mode-button-0");
		await page.FillAsync("#picker-text", "[demo game.decoupled] and [Brake lever] < 0.5 and not [trigger]");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => When(page) == "Demo Game.Decoupled and Brake lever < 0.5 and not Trigger");
		await page.UntilAsync(() => page.Has(Field));

		// What nothing reads any more is gone from the profile, and it can come back.
		await page.FillAsync(Field, "[Trigger] and [Demo Game.Landed]");
		await page.UntilAsync(() => When(page) == "Trigger and Demo Game.Landed");
		Assert.Single(page.Host.Edited("direct").Computed!);
		await page.FillAsync(Field, "[Trigger]");
		await page.UntilAsync(() => When(page) == "Trigger");
		Assert.Null(page.Host.Edited("direct").Computed);
		await page.FillAsync(Field, "[Trigger] or [Left stick, Demo Stick.Shift]");
		await page.UntilAsync(() => When(page) == "Trigger or Left stick, Demo Stick.Shift" || When(page) == "Trigger or [Left stick, Demo Stick.Shift]");
	}

	[Fact]
	public async Task WhatTheFormulaLooksUp_IsPutInAtItsPlace()
	{
		var page = await OpenAsync();
		await using var closes = page;
		await page.ClickAsync("#mode-button-0");
		await page.FillAsync("#picker-text", "custom");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has(Field));
		await page.FocusAsync(Field);
		await page.TypeAsync("deco");
		await page.UntilAsync(() => page.All(".offer .nm").Any(static offer => offer.Text == "Decoupled"));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => When(page) == "Demo Game.Decoupled");
		Assert.Equal("[Demo Game.Decoupled]", page.One(Field).Value.Replace('\u00a0', ' ').Trim());
	}

	[Fact]
	public async Task AState_CanGoAway_IfOnlyConditionsReadIt()
	{
		var page = await OpenAsync(Hold("""{ "kind": "computed", "source": "down" }"""), State);
		await using var closes = page;
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Computed]");
		await page.ClickAsync(page.All("main .row.ctl").Single(static row => row.Text.Contains("On the ground", StringComparison.Ordinal)));
		Assert.False(page.Has("#computed-direct-why"));
		await page.ClickAsync("#computed-direct");
		await page.UntilAsync(() => When(page) == "Demo Game.Landed");
		Assert.DoesNotContain("On the ground", Written(page), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AState_ThatNothingUses_SaysWhyItStays()
	{
		var page = await OpenAsync(computed: State);
		await using var closes = page;
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Computed]");
		await page.ClickAsync(page.All("main .row.ctl").Single(static row => row.Text.Contains("On the ground", StringComparison.Ordinal)));
		Assert.Equal("Nothing uses it yet.", page.Text("#computed-direct-why"));
		Assert.NotNull(page.One("#computed-direct")["disabled"]);
	}

	/// <summary>Then only the file says what it is.</summary>
	[Fact]
	public async Task WithoutItsExtension_ItSaysItsTypeAndSettings()
	{
		var page = await OpenAsync(Hold(Landed), kinds: """{ "type": "demo.other", "category": "source", "output": "button", "label": "Other", "properties": [] }""");
		await using var closes = page;
		Assert.Contains("landed", page.Text("#mode-button-0"), StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("direct:", page.Text("main"), StringComparison.Ordinal);
		await page.PressAsync("F8");
		Assert.DoesNotContain("direct:", page.Text("main"), StringComparison.Ordinal);
	}

	[Fact]
	public void AListOfChanges_CallsItByItsName()
	{
		CustomNames.OfPage types = new() { Kinds = Types() };
		CustomNames.UseFor(types);
		var (before, after) = (Profile(Hold("""{ "kind": "button", "device": "right", "button": 1 }""")), Profile(Hold(Landed)));
		var change = Assert.Single(ProfileDiff.Compare(before, after));
		Assert.Equal(("Trigger", "Landed"), (Short(before, change.Before), Short(after, change.After)));

		string Short(ProfileDocument document, string? json) => ChangeText.Value(document, change.Path, json, kinds: types.Kinds).Split(" · ")[^1];
	}
}
