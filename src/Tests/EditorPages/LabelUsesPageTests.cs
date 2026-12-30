using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A label of a picture says everything that a control does in the profile, also without a route.</summary>
public sealed class LabelUsesPageTests
{
	private const string Kinds =
		"""
		{ "type": "contoso.light", "category": "valueOutput", "package": "Contoso.Stick", "label": "Stick light",
		  "shown": { "name": "value", "value": "integer", "required": true, "min": 0, "max": 9 },
		  "properties": [{ "name": "stick", "value": "inputDevice", "required": true }, { "name": "light", "value": "integer", "required": false, "default": 1 }] }
		""";

	[Theory]
	[InlineData("With a route", "inputs")]
	[InlineData("With a route", "routes")]
	[InlineData("All", "inputs")]
	[InlineData("With a route", "outputs")]
	public async Task AButtonOfALightOrAState_HasALabel_WithoutAnyRoute(string shown, string tab)
	{
		ImmutableArray<PictureZone> zones = [Zone("light", 0.1, 5), Zone("state", 0.4, 6), Zone("nothing", 0.7, 7)];
		var left = DevicePictures.With(Flight.Devices!["left"], [new() { Id = "p1", File = new string('a', 64) + ".webp", Name = "Front", Width = 800, Height = 600, Zones = zones }]);
		var profile = Change("Lights", """
			"routes": [], "layers": [{ "id": "main" }], "layerControls": [],
			"packages": [{ "id": "Contoso.Stick", "version": "1.0.0" }],
			"computed": { "gear": { "name": "Gear down", "type": "buttonState", "settings": { "button": { "kind": "button", "device": "left", "button": 6 }, "how": "held" } } },
			"valueOutputs": [{ "id": "lamp", "name": "Gear lamp", "type": "contoso.light", "package": "Contoso.Stick", "values": { "stick": "left", "light": 3 },
				"rules": [{ "id": "on", "when": { "kind": "input", "source": { "kind": "button", "device": "left", "button": 5 } }, "value": 9 }] }]
			""");
		var host = new EditorHost(Kinds, profile with { Devices = profile.Devices!.SetItem("left", left) }).With(Connected);
		_ = new LiveRun(host) { IsWatch = true };
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync($"#tab-{tab}");
		await page.ClickAsync("[data-pic-device='Left stick']");
		await page.ClickAsync("#pic-edit");
		await page.ChooseAsync("#labels-shown", shown);
		await page.ClickAsync("#pic-edit");

		var labels = page.All(".pz-label.shown").Select(static label => label.Text).ToArray();
		Assert.Contains(labels, static label => label.Contains("Gear lamp", StringComparison.Ordinal));
		Assert.Contains(labels, static label => label.Contains("Gear down", StringComparison.Ordinal));
	}

	private static PictureZone Zone(string id, double x, int button) => new() { Id = id, X = x, Y = 0.4, Width = 0.08, Height = 0.08, Button = button };
}
