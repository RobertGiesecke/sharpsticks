using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Values that are chosen from a grid, whose tiles only the code of the extension knows.</summary>
public sealed class ChoiceGridPageTests
{
	private const string Kinds =
		"""
		{ "type": "contoso.hue", "category": "valueOutput", "package": "Contoso.Stick", "label": "Lamp",
		  "shown": { "name": "value", "value": "parts", "required": true, "preview": "color",
		    "grid": { "across": ["hue"], "down": ["saturation"], "shows": true },
		    "parts": [
		      { "name": "hue", "value": "integer", "integer": true, "required": false, "default": 0, "min": 0, "max": 65535, "ranged": true },
		      { "name": "saturation", "value": "integer", "integer": true, "required": false, "default": 0, "min": 0, "max": 65535, "ranged": true },
		      { "name": "value", "value": "integer", "integer": true, "required": false, "default": 65535, "choices": [0, 20000, 40000, 65535] },
		      { "name": "blinks", "value": "bool", "required": false, "default": false }] },
		  "properties": [] },
		{ "type": "contoso.button", "category": "source", "output": "button", "package": "Contoso.Stick", "label": "Panel button", "preview": "text",
		  "grid": { "across": ["position"], "down": ["side"], "shows": true },
		  "properties": [
		    { "name": "side", "value": "enum", "required": false, "default": "left", "options": ["left", "right"] },
		    { "name": "position", "value": "enum", "required": false, "default": "top", "options": ["top", "middle", "bottom"] }] }
		""";

	private const string Plot = ".cg-plot";

	private static ProfileDocument Lamp(string value) => Change("Lamp",
		$$""" "packages": [{ "id": "Contoso.Stick", "version": "1.0.0" }], "valueOutputs": [{ "id": "lamp", "type": "contoso.hue", "package": "Contoso.Stick", "values": {}, "rules": [{ "id": "one", "when": { "kind": "mode", "layer": "main" }, "value": {{value}} }] }] """);

	private static JsonNode Value(EditorPage page) => page.Host.Edited("lamp").ValueOutputs!.Value[0].Rules!.Value[0].Value!;

	private static async Task<(EditorPage Page, List<JsonNode> Asked)> OpenAsync(string value, Func<JsonNode, Func<string>, string?>? instead = null)
	{
		var host = new EditorHost(Kinds, Lamp(value)).With(Connected);
		_ = new LiveRun(host);
		var asked = new List<JsonNode>();
		host.Instead = (request, ask) =>
		{
			if (request["type"]!.ToString() != "preview.get")
			{
				return ask();
			}

			asked.Add(request["question"]!.DeepClone());
			return instead is null ? ask() : instead(request, ask);
		};
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-outputs");
		await page.UntilAsync(() => page.Has("[data-device=Extensions]"));
		await page.ClickAsync("[data-device=Extensions]");
		await page.ClickAsync(page.All("#controls .row.ctl")[0]);
		return (page, asked);
	}

	private static int Tiles(JsonNode question) => (question["across"]?.AsArray().Count ?? 0) * (question["down"]?.AsArray().Count ?? 0);

	[Fact]
	public async Task AFineGrid_IsRoughFirst_AndThenWhole_AndAClickKeepsWhatItDoesntName()
	{
		var (page, asked) = await OpenAsync("""{ "hue": 0, "saturation": 65535, "value": 65535, "blinks": true }""");
		await using var _1 = page;
		// The color on the button: a single value.
		await page.UntilAsync(() => page.Text("#value-rules .swatch-pick .nm") == "#FF0000");
		await page.ClickAsync("#value-rules .swatch-pick");

		await page.UntilAsync(() => asked.Exists(static question => Tiles(question) == 320 * 256));
		Assert.Contains(asked, static question => Tiles(question) == 64 * 64);
		await page.UntilAsync(() => page.Has(".cg-colors"));
		Assert.Equal("0,255", page.One(Plot)["data-chosen"]);

		var id = $"#{page.One(Plot)["id"]}";
		await page.PointerAsync(id, "down", 0.0, x: 319.0);
		await page.PointerAsync(id, "move", 255.0, x: 160.0);
		await page.PointerAsync(id, "up", 255.0, x: 160.0);
		await page.UntilAsync(() => Value(page)["hue"]!.GetValue<int>() is > 32000 and < 33500);
		Assert.Equal(("65535", "65535", "true"), (Value(page)["saturation"]!.ToJsonString(), Value(page)["value"]!.ToJsonString(), Value(page)["blinks"]!.ToJsonString()));

		// The whole drag is one step.
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Value(page)["hue"]!.GetValue<int>() == 0);
	}

	/// <summary>A tile gives all selected zones its color. What has a field of its own below the grid stays as each has it.</summary>
	[Fact]
	public async Task ATile_ColorsAllSelectedZones()
	{
		static string Zone(double from, double to, string value) => FormattableString.Invariant($$"""{ "from": {{from}}, "to": {{to}}, "value": {{value}} }""");
		var host = new EditorHost(Kinds, Change("Lamp",
			$$""" "packages": [{ "id": "Contoso.Stick", "version": "1.0.0" }], "valueOutputs": [{ "id": "lamp", "type": "contoso.hue", "package": "Contoso.Stick", "values": {}, "rules": [{ "id": "one", "along": { "kind": "axis", "device": "left", "axis": "slider1" }, "zones": [{{Zone(-1, 0, """{ "hue": 0, "saturation": 65535, "blinks": true }""")}}, {{Zone(0, 0.5, """{ "hue": 30000, "saturation": 100 }""")}}, {{Zone(0.5, 1, """{ "hue": 9, "saturation": 9 }""")}}] }] }] """)).With(Connected);
		_ = new LiveRun(host);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-device=Extensions]");
		await page.ClickAsync(page.All("#controls .row.ctl")[0]);
		await page.ClickAsync("#rule-0-ends");
		await page.FocusAsync("#rule-0-along-bar");
		await page.PressAsync("Home");
		await page.PressAsync("Shift+ArrowRight");
		await page.UntilAsync(() => page.Has("#rule-0-along-range"));
		if (!page.Has(Plot))
		{
			await page.ClickAsync("#rule-0-along .along-end .swatch-pick");
		}

		var id = $"#{page.One(Plot)["id"]}";
		await page.PointerAsync(id, "down", 0.0, x: 319.0);
		await page.PointerAsync(id, "up", 0.0, x: 319.0);
		ImmutableArray<OutputZoneDto> zones = [];
		await page.UntilAsync(() => (zones = host.Edited("lamp").ValueOutputs!.Value[0].Rules!.Value[0].Zones!.Value)[0].Value["hue"]!.GetValue<int>() > 60000);
		Assert.Equal((zones[0].Value["hue"]!.ToJsonString(), zones[0].Value["saturation"]!.ToJsonString()), (zones[1].Value["hue"]!.ToJsonString(), zones[1].Value["saturation"]!.ToJsonString()));
		Assert.Equal(("true", null, "9"), (zones[0].Value["blinks"]?.ToJsonString(), zones[1].Value["blinks"]?.ToJsonString(), zones[2].Value["hue"]!.ToJsonString()));

		await page.ClickAsync("#undo");
		await page.UntilAsync(() => host.Edited("lamp").ValueOutputs!.Value[0].Rules!.Value[0].Zones!.Value is [var first, var second, _] && first.Value["hue"]!.ToJsonString() == "0" && second.Value["hue"]!.ToJsonString() == "30000");
	}

	[Fact]
	public async Task TheArrows_ReachEveryValue_AndTheRestHasItsOwnFields()
	{
		var (page, asked) = await OpenAsync("""{ "hue": 100, "saturation": 5, "value": 65535 }""");
		await using var _1 = page;
		await page.ClickAsync("#value-rules .swatch-pick");
		await page.FocusAsync($"#{page.One(Plot)["id"]}");
		await page.PressAsync("ArrowRight");
		await page.PressAsync("Shift+ArrowRight");
		await page.PressAsync("Shift+ArrowUp");
		await page.UntilAsync(() => Value(page)["hue"]!.ToJsonString() == "111" && Value(page)["saturation"]!.ToJsonString() == "0");

		await page.UntilAsync(() => asked.Exists(static question => Tiles(question) == 320 * 256));
		var before = asked.Count(static question => Tiles(question) > 0);
		await page.ChooseAsync("[data-part=value] select", "20000");
		await page.UntilAsync(() => Value(page)["value"]!.ToJsonString() == "20000");
		// Other tiles, because the grid doesn't name this setting.
		await page.UntilAsync(() => asked.Count(static question => Tiles(question) > 0) >= before + 2);
		Assert.True(page.Has("[data-part=hue] input[type=range]"));
	}

	[Fact]
	public async Task TilesWhoseCodeThrows_AreCounted_AndTheFirstErrorIsThere()
	{
		var (page, _) = await OpenAsync("""{ "hue": 0, "saturation": 0, "value": 0 }""", static (request, _) =>
			$$"""{ "type": "reply", "id": {{request["id"]!.ToJsonString()}}, "answer": { "colors": "{{Convert.ToBase64String(new byte[Math.Max(Tiles(request["question"]!), 1) * 4])}}", "failed": 3, "error": "Too bright." } }""");
		await using var _1 = page;
		await page.ClickAsync("#value-rules .swatch-pick");

		await page.UntilAsync(() => page.Has(".cg-failed"));
		Assert.Equal(("3 colors couldn’t be calculated", "Too bright."), (page.Text(".cg-failed"), page.One(".cg-failed")["title"]));
	}

	[Fact]
	public async Task WithoutTheProgram_OnlyTheFieldsAreThere()
	{
		var (page, _) = await OpenAsync("""{ "hue": 0, "saturation": 0, "value": 0 }""", static (request, _) =>
			$$"""{ "type": "error", "id": {{request["id"]!.ToJsonString()}}, "code": "custom.unavailable", "message": "There is no program." }""");
		await using var _1 = page;
		await page.ClickAsync("#value-rules .swatch-pick");

		await page.UntilAsync(() => !page.Has(Plot));
		Assert.Equal(4, page.All(".palette .part").Count);
		Assert.Equal("No grid: there is no program.", page.Text(".cg-none"));
		// No color either, because nobody has worked it out.
		Assert.DoesNotContain("#", page.Text("#value-rules .swatch-pick .nm"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task ANewRule_StartsWithTheDefaults_AndElseWithTheLowest()
	{
		var (page, _) = await OpenAsync("""{ "hue": 5, "saturation": 5, "value": 20000 }""");
		await using var _1 = page;
		await page.ClickAsync("#rule-add");
		await page.ClickAsync(page.All("#pick-list .pick-row").First(static row => row.One(".nm").Text == "Landing"));

		await page.UntilAsync(() => page.Host.Edited("lamp").ValueOutputs!.Value[0].Rules is [_, var added] && added.Value!.ToJsonString() == """{"hue":0,"saturation":0,"value":65535,"blinks":false}""");
	}

	/// <summary>A type can have a grid for its own settings. What is the default anyway isn't stored.</summary>
	[Fact]
	public async Task TheSettingsOfAType_CanHaveAGridWithTexts()
	{
		var host = new EditorHost(Kinds, Change("Lamp",
			""" "packages": [{ "id": "Contoso.Stick", "version": "1.0.0" }], "computed": { "panel": { "type": "contoso.button", "package": "Contoso.Stick", "settings": { "position": "bottom" } } } """)).With(Connected);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.UntilAsync(() => page.Has("[data-device=Computed]"));
		await page.ClickAsync("[data-device=Computed]");
		await page.ClickAsync(page.All("#controls .row.ctl")[0]);
		await page.UntilAsync(() => page.Has(Plot) && page.All(".cg-text").Select(static text => text.Text).SequenceEqual(["LT", "LM", "LB", "RT", "RM", "RB"]));
		Assert.Equal("2,0", page.One(Plot)["data-chosen"]);

		await page.FocusAsync($"#{page.One(Plot)["id"]}");
		await page.PressAsync("ArrowDown");
		await page.PressAsync("ArrowLeft");
		await page.PressAsync("ArrowLeft");

		await page.UntilAsync(() => page.Host.Edited("lamp").Computed!["panel"].Settings!.ToJsonString() == """{"side":"right"}""");
	}
}
