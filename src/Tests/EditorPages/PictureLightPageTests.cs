using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Lights on the picture of a device: a zone has one alone or besides its button, in its color of now, and leads to its rules.</summary>
public sealed class PictureLightPageTests
{
	private static readonly PictureLight Three = new("contoso.light", "Contoso.Stick", """{"light":3}""");
	private static readonly PictureLight Five = Three with { Settings = """{"light":5}""" };

	private static PictureZone Zone(string id, double x, PictureLight? light, int? button = null) => new() { Id = id, X = x, Y = 0.4, Width = 0.06, Height = 0.06, Light = light, Button = button };

	private static ProfileDocument Profile(params ImmutableArray<PictureZone> zones) => ValueOutputPageTests.Gear() is var gear ? gear with
	{
		Devices = gear.Devices!.SetItem("left", DevicePictures.With(gear.Devices!["left"], [new() { Id = "p1", File = new string('a', 64) + ".webp", Name = "Front", Width = 800, Height = 600, Zones = zones }])),
	} : throw new InvalidOperationException();

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(ProfileDocument profile, bool isRunning = false, string? kinds = null)
	{
		var host = new EditorHost(kinds ?? ValueOutputPageTests.Kinds, profile) { IsRunning = isRunning }.With(EditorProfiles.Connected);
		var run = new LiveRun(host);
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Left stick"));
		return (page, run);
	}

	private static PictureZone Stored(EditorPage page, string id) => DevicePictures.Of(page.Host.Edited("lights").Devices!["left"]).Single().Zones.Single(zone => zone.Id == id);
	private static string Label(EditorPage page, string zone) => string.Join(" | ", page.All($"[data-zone={zone}] .pz-label :is(.pz-name, .pz-use)").Select(static part => part.Text));

	[Fact]
	public async Task ALight_HasItsNameAndRules_AndLeadsToTheOutput()
	{
		var (page, _) = await OpenAsync(Profile(Zone("z1", 0.2, Three), Zone("z2", 0.6, Three, 2)));
		await using var _1 = page;

		Assert.Equal("Stick light 3 | Left trigger + 1 more", Label(page, "z1"));
		Assert.EndsWith("Stick light 3 | Left trigger + 1 more", Label(page, "z2"), StringComparison.Ordinal);
		Assert.Equal(2, page.All("[data-zone=z2] .pz-name").Count);
		Assert.False(page.One("[data-zone=z1]").HasClass("free"));

		Assert.Equal("Left trigger\nmode Gimbals", page.One("[data-zone=z2] .pz-light .pz-out")["title"]);
		await page.ClickAsync("[data-zone=z2] .pz-light");
		Assert.True(page.One("#tab-outputs").HasClass("on"));
		Assert.True(page.Has("#value-rules"));
		Assert.True(page.One("[data-zone=z1]").HasClass("cur"));
	}

	[Fact]
	public async Task WithARoute_LeavesOutWhatDoesNothing()
	{
		var (page, _) = await OpenAsync(Profile(Zone("z1", 0.2, Five), Zone("z2", 0.6, Three, 30)));
		await using var _1 = page;
		Assert.Equal("Stick light 5 | Not in this profile", Label(page, "z1"));
		Assert.Contains("No route", Label(page, "z2"), StringComparison.Ordinal);

		await page.ClickAsync("#pic-edit");
		await page.ChooseAsync("#labels-shown", "With a route");

		Assert.Equal("Stick light 3 | Left trigger + 1 more", Label(page, "z2"));
		Assert.False(page.Has("[data-zone=z1] .pz-label.shown"));
	}

	[Fact]
	public async Task TheRing_HasTheColorOfTheRuleThatCounts()
	{
		var (page, run) = await OpenAsync(Profile(Zone("z1", 0.2, Three)), isRunning: true);
		await using var _1 = page;
		await page.UntilAsync(() => run.Asked.Count > 0 && run.Asked[^1].Controls);
		run.Press("left", 1, false);
		Assert.False(page.Has(".pz-ring"));

		run.Enter("gimbals");
		await page.UntilAsync(() => page.Has(".pz-ring") && page.One(".pz-ring")["data-color"] == "#00FF00");
		Assert.Equal("Stick light 3 | mode Gimbals", Label(page, "z1"));

		run.Press("left", 1);
		await page.UntilAsync(() => page.One(".pz-ring")["data-color"] == "#FF8000");
		Assert.Equal("Stick light 3 | Left trigger", Label(page, "z1"));

		run.Press("left", 1, false);
		run.Enter("main");
		await page.UntilAsync(() => !page.Has(".pz-ring"));
		Assert.Equal("Stick light 3 | Left trigger + 1 more", Label(page, "z1"));
	}

	[Fact]
	public async Task WhileNoRuleHolds_TheLabelSaysOtherwise_IfItShowsSomethingThen()
	{
		const string usual = "\"default\": 1, \"min\": 1, \"max\": 5 }] },\n";
		var kinds = ValueOutputPageTests.Kinds.ReplaceLineEndings("\n");
		Assert.Contains(usual, kinds, StringComparison.Ordinal);
		kinds = kinds.Replace(usual, """
			"default": 1, "min": 1, "max": 5 },
			{ "name": "rest", "value": "parts", "required": false, "shownWithoutRule": true, "default": { "red": "half", "green": "off" }, "preview": "color", "parts": [
			  { "name": "red", "value": "enum", "required": false, "default": "off", "options": ["off", "half", "full"] },
			  { "name": "green", "value": "enum", "required": false, "default": "off", "options": ["off", "half", "full"] }] }] },

			""", StringComparison.Ordinal);
		var (page, run) = await OpenAsync(Profile(Zone("z1", 0.2, Three)), isRunning: true, kinds);
		await using var _1 = page;
		await page.UntilAsync(() => run.Asked.Count > 0 && run.Asked[^1].Controls);

		run.Enter("gimbals");
		await page.UntilAsync(() => Label(page, "z1") == "Stick light 3 | mode Gimbals");
		run.Press("left", 1, false);
		run.Enter("main");
		await page.UntilAsync(() => Label(page, "z1") == "Stick light 3 | Otherwise");
	}

	[Fact]
	public async Task ALightIsChosenLikeAControl_AndTheControlStays()
	{
		var (page, _) = await OpenAsync(Profile(Zone("z1", 0.2, null, 2)));
		await using var _1 = page;
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.ClickAsync("#zone-assign");
		await page.ClickAsync(page.All("#pick-list .pick-row").Single(static row => row.Text.StartsWith("Stick light 3", StringComparison.Ordinal)));
		await page.UntilAsync(() => Stored(page, "z1").Light is not null);
		Assert.Equal((Three, 2), (Stored(page, "z1").Light, Stored(page, "z1").Button));

		await page.ClickAsync("#zone-light-remove");
		await page.UntilAsync(() => Stored(page, "z1").Light is null);
		Assert.Equal(2, Stored(page, "z1").Button);
	}

	[Fact]
	public async Task ALightThatTheProfileDoesNotHave_IsTakenByItsNumber_AndAdded()
	{
		var (page, _) = await OpenAsync(Profile(Zone("z1", 0.2, null)));
		await using var _1 = page;
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.ClickAsync("#zone-assign");
		await page.ClickAsync(page.All("#pick-list .pick-row").Single(static row => row.Text.StartsWith("Stick light number…", StringComparison.Ordinal)));
		await page.FillAsync("#picker-text", "9");
		Assert.False(page.Has("#pick-list .pick-row"));
		await page.FillAsync("#picker-text", "5");
		await page.ClickAsync("#pick-list .pick-row");
		await page.UntilAsync(() => Stored(page, "z1").Light is not null);
		Assert.Equal(Five, Stored(page, "z1").Light);
		Assert.Single(page.Host.Edited("lights").ValueOutputs!.Value);

		await page.ClickAsync("#zone-light-add");
		await page.UntilAsync(() => page.Host.Edited("lights").ValueOutputs!.Value.Length == 2);
		Assert.Equal("""{"light":5,"stick":"left"}""", PictureLight.TextOf(page.Host.Edited("lights").ValueOutputs!.Value[1].Values));
		Assert.True(page.Has("#value-rules"));
		Assert.False(page.Has("#zone-light-add"));
		Assert.Equal("Stick light 5 | No rule", Label(page, "z1"));
	}

	[Fact]
	public async Task TheStatesTab_HasThePictureToo()
	{
		var (page, _) = await OpenAsync(Profile(Zone("z1", 0.2, Three)));
		await using var _1 = page;

		await page.ClickAsync("#tab-states");

		Assert.True(page.Has("#pictures [data-zone=z1]"));
	}

	[Fact]
	public async Task AStateOfAButton_MarksTheZoneOfTheButton()
	{
		var computed = EditorProfiles.Change("x", """ "computed": { "gear": { "name": "Gear down", "type": "buttonState", "settings": { "button": { "kind": "button", "device": "left", "button": 6 }, "how": "held" } } } """).Computed;
		var (page, _) = await OpenAsync(Profile(Zone("z1", 0.2, Three), Zone("z2", 0.6, null, 6)) with { Computed = computed });
		await using var _1 = page;
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		await page.ClickAsync("#tab-states");
		Assert.False(page.Has("#pictures [data-zone=z2]"));

		await page.ClickAsync(page.All("#controls .row.ctl").Single(static row => row.Text.Contains("Gear down", StringComparison.Ordinal)));

		Assert.True(page.One("#pictures [data-zone=z2]").HasClass("cur"));
		Assert.False(page.One("#pictures [data-zone=z1]").HasClass("cur"));
	}
}
