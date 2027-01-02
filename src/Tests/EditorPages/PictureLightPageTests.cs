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

	/// <summary>The kinds with a light that only a device of this maker has.</summary>
	private static string Made(int vendor) => ValueOutputPageTests.Kinds.Replace("""{ "name": "stick", "value": "inputDevice", "required": true }""", $$"""{ "name": "stick", "value": "inputDevice", "required": true, "vendor": {{vendor}} }""", StringComparison.Ordinal);

	private static async Task<EditorPage> OpenZoneAsync(ProfileDocument profile, string zone, string? kinds = null)
	{
		var (page, _) = await OpenAsync(profile, kinds: kinds);
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync($"[data-zone={zone}]");
		return page;
	}

	private static string[] Rows(EditorPage page) => [..page.All("#pick-list .pick-row").Select(static row => row.Parts)];

	[Fact]
	public async Task AZone_HasAButtonForItsLight_ThatKnowsTheNextNumber()
	{
		await using var page = await OpenZoneAsync(Profile(Zone("z1", 0.2, null, 2), Zone("z2", 0.4, null, 11), Zone("z3", 0.6, null, 20)), "z1");
		Assert.Equal("Add Stick light…", page.Text("#zone-light-set"));
		Assert.Contains("Add Stick light…", await page.MenuAsync("[data-zone=z1]"));

		await page.ClickAsync("#zone-light-set");
		// The first one of the device, and below it the one that the profile has.
		Assert.Equal("1", page.One("#picker-text")["value"]);
		Assert.Equal(2, Rows(page).Length);
		Assert.StartsWith("Stick light 1", Rows(page)[0], StringComparison.Ordinal);
		Assert.StartsWith("Stick light 3", Rows(page)[1], StringComparison.Ordinal);
		Assert.Equal("1 to 4 for the grip.", page.Text("#picker-note"));
		await page.FillAsync("#picker-text", "7");
		Assert.Equal("Type a number from 1 to 5.", page.Text("#picker-none"));
		await page.FillAsync("#picker-text", "4");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Stored(page, "z1").Light is not null);
		Assert.Equal((Three with { Settings = """{"light":4}""" }, 2), (Stored(page, "z1").Light, Stored(page, "z1").Button));
		Assert.Equal("Change Stick light 4…", page.Text("#zone-light-set"));
		Assert.True(page.Has("#zone-light-remove"));

		await page.ClickAsync("[data-zone=z2]");
		await page.ClickAsync("#zone-light-set");
		Assert.Equal("5", page.One("#picker-text")["value"]);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Stored(page, "z2").Light is not null);
		Assert.Equal((Five, 11), (Stored(page, "z2").Light, Stored(page, "z2").Button));

		// After the highest, the lowest one that is left.
		await page.ClickAsync("[data-zone=z3]");
		await page.ClickAsync("#zone-light-set");
		Assert.Equal("1", page.One("#picker-text")["value"]);
		await page.ClickAsync(page.All("#pick-list .pick-row").Single(static row => row.Text.StartsWith("Stick light 3", StringComparison.Ordinal)));
		await page.UntilAsync(() => Stored(page, "z3").Light is not null);
		Assert.Equal((Three, 20), (Stored(page, "z3").Light, Stored(page, "z3").Button));
	}

	[Fact]
	public async Task TheLightOfAZone_IsChanged_FromItsOwnNumber()
	{
		await using var page = await OpenZoneAsync(Profile(Zone("z1", 0.2, Three, 2)), "z1");

		await page.ClickAsync("#zone-light-set");
		Assert.Equal("3", page.One("#picker-text")["value"]);
		await page.FillAsync("#picker-text", "5");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => Stored(page, "z1").Light == Five);
		Assert.Equal(2, Stored(page, "z1").Button);
	}

	[Theory]
	[InlineData(1, true)]
	[InlineData(77, false)]
	public async Task OnlyADeviceOfTheMaker_HasTheButtonForALight(int vendor, bool isThere)
	{
		await using var page = await OpenZoneAsync(Profile(Zone("z1", 0.2, null, 2)), "z1", Made(vendor));

		Assert.Equal(isThere, page.Has("#zone-light-set"));
	}

	[Fact]
	public async Task AddOutput_HasTheLightsOfThePictures_ThatTheProfileDoesNotHave()
	{
		var (page, _) = await OpenAsync(Profile(Zone("z1", 0.2, Three, 1), Zone("z2", 0.4, Five, 2), Zone("z3", 0.6, Three with { Settings = """{"light":4}""" })), kinds: Made(1));
		await using var _1 = page;
		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-device=Extensions]");
		await page.ClickAsync("#output-add");
		var rows = Rows(page);
		Assert.Contains("Stick light 5 | at Gimbal button", rows);
		Assert.Contains("Stick light 4 | on Front", rows);
		Assert.DoesNotContain(rows, static row => row.StartsWith("Stick light 3", StringComparison.Ordinal));
		Assert.Contains("Stick light… | another one", rows);
		Assert.DoesNotContain(rows, static row => row.Contains("A light of the stick.", StringComparison.Ordinal));
		Assert.True(Array.IndexOf(rows, "Stick light 5 | at Gimbal button") < Array.IndexOf(rows, "Stick light… | another one"));

		await page.FillAsync("#picker-text", "gimbal");
		Assert.StartsWith("Stick light 5", page.Text("#pick-list .pick-row"));
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Host.Edited("lights").ValueOutputs!.Value.Length == 2);
		Assert.Equal("""{"light":5,"stick":"left"}""", PictureLight.TextOf(page.Host.Edited("lights").ValueOutputs!.Value[1].Values));
		Assert.True(page.Has("#value-rules"));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ALightThatTheProfileDoesNotHave_IsAddedFromItsLabel(bool byKeyboard)
	{
		var (page, _) = await OpenAsync(Profile(Zone("z1", 0.2, Five, 2)));
		await using var _1 = page;
		const string light = "[data-zone=z1] .pz-light";
		Assert.Equal("Add to profile", page.Text($"{light} .pz-add"));
		if (byKeyboard)
		{
			await page.FocusAsync(light);
			await page.PressAsync("Enter");
		}
		else
		{
			await page.ClickAsync(light);
		}

		await page.UntilAsync(() => page.Host.Edited("lights").ValueOutputs!.Value.Length == 2);
		Assert.True(page.Has("#value-rules"));
		Assert.True(page.One("#tab-outputs").HasClass("on"));
		Assert.False(page.Has($"{light} .pz-add"));
	}

	/// <summary>Whatever is under the pointer says what it is itself: the button's lines the button, those of the light the light.</summary>
	[Theory]
	[InlineData(3)]
	[InlineData(5)]
	public async Task TheLinesOfALabel_HaveTheirOwnCards(int number)
	{
		var (page, _) = await OpenAsync(Profile(Zone("z1", 0.2, number == 3 ? Three : Five, 2), Zone("z2", 0.6, number == 3 ? Three : Five)));
		await using var _1 = page;
		const string label = "[data-zone=z1] .pz-label";
		foreach (var line in (string[])[".pz-own .pz-name", ".pz-own .pz-out"])
		{
			var card = await page.CardAsync($"{label} {line}");
			Assert.StartsWith("Gimbal button", card, StringComparison.Ordinal);
			Assert.EndsWith($"Light | Stick light {number}{(number == 3 ? "" : ", not in this profile")}", card, StringComparison.Ordinal);
			await page.AwayAsync();
		}

		foreach (var line in (string[])[".pz-light .pz-name", ".pz-light .pz-out"])
		{
			var card = await page.CardAsync($"{label} {line}");
			Assert.StartsWith($"Stick light {number}", card, StringComparison.Ordinal);
			Assert.Contains("Device | Left stick", card, StringComparison.Ordinal);
			// The title says which one it is.
			Assert.DoesNotContain("Output | ", card, StringComparison.Ordinal);
			Assert.Contains("At | Gimbal button, Front", card, StringComparison.Ordinal);
			Assert.Contains(number == 3 ? "Rules" : "Not in this profile.", page.Text("#control-card"), StringComparison.Ordinal);
			await page.AwayAsync();
		}

		// From one to the other without leaving the zone.
		await page.CardAsync($"{label} .pz-light .pz-name");
		Assert.StartsWith("Gimbal button", await page.CardAsync($"{label} .pz-own .pz-name"), StringComparison.Ordinal);
		await page.AwayAsync();

		Assert.StartsWith("Gimbal button", await page.CardAsync("[data-zone=z1]"), StringComparison.Ordinal);
		await page.AwayAsync();
		Assert.StartsWith("Stick light", await page.CardAsync("[data-zone=z2]"), StringComparison.Ordinal);
		if (number == 5)
		{
			await page.ClickAsync("#control-card [data-card=add]");
			await page.UntilAsync(() => page.Host.Edited("lights").ValueOutputs!.Value.Length == 2);
			Assert.True(page.Has("#value-rules"));
			Assert.False(page.Has("#control-card"));
		}
	}

	[Fact]
	public async Task TheCardOfALight_HasItsColorOfNow()
	{
		var (page, run) = await OpenAsync(Profile(Zone("z1", 0.2, Three)), isRunning: true);
		await using var _1 = page;
		await page.UntilAsync(() => run.Asked.Count > 0 && run.Asked[^1].Controls);
		run.Press("left", 1, false);
		run.Enter("gimbals");
		await page.UntilAsync(() => page.Has(".pz-ring"));

		await page.CardAsync("[data-zone=z1] .pz-light .pz-name");

		await page.UntilAsync(() => page.Has("#control-card .card-swatch"));
		Assert.Equal("#00FF00", page.One("#control-card .card-swatch")["data-color"]);
		Assert.Equal("Green full", page.Text("#control-card [data-line=Now]").Trim());
		run.Press("left", 1);
		await page.UntilAsync(() => page.One("#control-card .card-swatch")["data-color"] == "#FF8000");
		run.Press("left", 1, false);
		run.Enter("main");
		await page.UntilAsync(() => page.Text("#control-card [data-line=Now]").Trim() == "No rule counts, so the device decides");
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
