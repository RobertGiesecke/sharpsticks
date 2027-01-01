using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The list of everything that an extension reports, with the values of now, whether or not the profile uses it.</summary>
public sealed class ReportedPageTests
{
	private const string Kinds =
		"""
		{ "type": "demo.server", "category": "connection", "package": "Demo.Game", "label": "Demo Game", "properties": [{ "name": "port", "value": "integer", "required": false, "default": 1 }] },
		{ "type": "demo.state", "category": "source", "output": "button", "package": "Demo.Game", "label": "Demo Game state", "choosesOnly": true,
		  "properties": [{ "name": "field", "value": "text", "required": true }, { "name": "connection", "value": "connection", "connection": "demo.server", "required": false }, { "name": "hold", "value": "integer", "required": false, "default": 0, "advanced": true }],
		  "entries": [
		    { "name": "Gear: down", "group": "Flight", "subject": "Gear", "valueName": "down", "description": "Locked.", "values": { "field": "down" } },
		    { "name": "Gear: going down", "group": "Flight", "subject": "Gear", "valueName": "going down", "values": { "field": "moving" } },
		    { "name": "Gear: down or going down", "group": "Flight", "subject": "Gear", "valueName": "down or going down", "combination": true, "values": { "field": "both" } },
		    { "name": "Landed", "group": "Flight", "description": "On a pad.", "values": { "field": "landed" } },
		    { "name": "In a seat", "group": "You", "values": { "field": "seat" } }] },
		{ "type": "demo.value", "category": "source", "output": "axis", "centered": false, "package": "Demo.Game", "label": "Demo Game value", "properties": [{ "name": "field", "value": "text", "required": true }],
		  "entries": [{ "name": "Altitude", "group": "Flight", "unit": "m", "values": { "field": "altitude" } }] },
		{ "type": "demo.stick", "category": "source", "output": "button", "package": "Demo.Stick", "label": "Stick state", "properties": [{ "name": "device", "value": "inputDevice", "required": true }],
		  "entries": [{ "name": "Shift", "values": {} }] }
		""";

	private const OfferedState On = OfferedState.On, Off = OfferedState.Off, None = OfferedState.NoData;
	private const string List = "[data-device='Demo Game']";

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(string computed = "", string controls = "", bool isWatch = true, bool hasOffers = true)
	{
		var profile = Change("Reported", $$"""
			"layers": [{ "id": "main" }, { "id": "landing", "name": "Landing" }], "layerControls": [{{controls}}], "computed": { {{computed}} }, "routes": [ {{AxisRoute("plain", "left", "x", "x")}} ]
			""");
		var host = new EditorHost(Kinds, profile).With(Connected);
		var run = new LiveRun(host) { IsWatch = isWatch, ComputedAxes = ["altitude"], OfferedNumber = 12_345.0 };
		if (hasOffers)
		{
			Set(run, On, Off, On, Off, None);
		}

		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(List);
		await page.UntilAsync(() => run.Asked is [.., { Extensions: ["Demo.Game"] }]);
		return (page, run);
	}

	private static void Set(LiveRun run, params OfferedState[] states)
	{
		run.Offers = [("demo.state", "Demo.Game", states), ("demo.value", "Demo.Game", [states.All(static state => state == None) ? None : OfferedState.Number])];
		run.SendOffers();
	}

	private static string Row(EditorPage page, string name) => page.All("main .row.ctl").Single(row => row["data-control"]!.EndsWith($"/{name}", StringComparison.Ordinal)).Text;
	private static Task PickAsync(EditorPage page, string name) => page.ClickAsync(page.All("main .row.ctl").Single(row => row["data-control"]!.EndsWith($"/{name}", StringComparison.Ordinal)));

	[Fact]
	public async Task EachThing_IsOneRow_WithWhatItIsNow()
	{
		var (page, run) = await OpenAsync();
		await using var closes = page;
		await page.UntilAsync(() => Row(page, "Gear").Contains("down", StringComparison.Ordinal));
		Assert.Equal(["Flight/Gear", "Flight/Landed", "Flight/Altitude", "You/In a seat"], page.All("main .row.ctl").Select(static row => row["data-control"]));
		Assert.Equal(["Flight", "You"], page.All(".ctl-head").Select(static head => head.One("span").Text));
		Assert.DoesNotContain("or going", Row(page, "Gear"), StringComparison.Ordinal);
		Assert.Contains("no", Row(page, "Landed"), StringComparison.Ordinal);
		Assert.Contains("12.3 km", Row(page, "Altitude"), StringComparison.Ordinal);
		Assert.Contains("–", Row(page, "In a seat"), StringComparison.Ordinal);
		// Only this group has none, so its heading says it.
		Assert.Contains("isn’t running", page.All(".ctl-head")[1].Text, StringComparison.Ordinal);
		Assert.False(page.Has("#reported-none"));

		Set(run, Off, On, On, On, None);
		await page.UntilAsync(() => Row(page, "Gear").Contains("going down", StringComparison.Ordinal) && Row(page, "Landed").Contains("yes", StringComparison.Ordinal));
		Set(run, Off, Off, Off, On, None);
		await page.UntilAsync(() => Row(page, "Gear").Contains("something else", StringComparison.Ordinal));

		// Nobody is asked any more when the list is closed.
		await page.ClickAsync("#tab-routes");
		await page.UntilAsync(() => run.Asked[^1].Extensions.IsEmpty);
	}

	[Fact]
	public async Task AfterAReload_TheListIsStillThere_AndIsAskedForAgain()
	{
		var (page, run) = await OpenAsync();
		await using var closes = page;
		await PickAsync(page, "Gear");
		// The place gets into the address a moment later.
		await page.PassAsync(2000);
		var before = run.Asked.Count;

		await page.ReloadAsync();

		await page.UntilAsync(() => page.Has(List) && page.All("main .row.ctl").Count() == 4);
		await page.UntilAsync(() => run.Asked.Skip(before).Any(static asked => asked.Extensions is ["Demo.Game"]));
		Assert.Contains("Gear", page.One("aside").Text, StringComparison.Ordinal);
		run.SendOffers();
		await page.UntilAsync(() => Row(page, "Altitude").Contains("12.3 km", StringComparison.Ordinal));
	}

	// The left stick and the pedals are from this maker, the right one isn't.
	private const string MakerKinds =
		"""
		{ "type": "maker.state", "category": "source", "output": "button", "package": "Maker.Sticks", "label": "Maker state",
		  "properties": [{ "name": "device", "value": "inputDevice", "vendor": 1, "required": true }, { "name": "function", "value": "enum", "options": ["shift1", "zoom"], "offersEach": true, "required": true }] },
		{ "type": "maker.light", "category": "valueOutput", "package": "Maker.Sticks", "label": "Maker light", "properties": [], "shown": { "name": "value", "value": "bool", "required": true } }
		""";

	private static async Task<(EditorPage Page, LiveRun Run)> OpenMakerAsync(string computed = "", bool isWatch = true)
	{
		var profile = Change("Maker", $$"""
			"layers": [{ "id": "main" }], "computed": { {{computed}} }, "routes": [ {{AxisRoute("plain", "left", "x", "x")}} ]
			""");
		var pedals = profile.Devices!["pedals"];
		var identity = pedals.Identities!["windows"] with { ProductGuid = InputAbstractions.ProductGuidEncoder.Encode(1, 7) };
		profile = profile with { Devices = profile.Devices.SetItem("pedals", pedals with { Identities = pedals.Identities.SetItem("windows", identity) }) };
		var host = new EditorHost(MakerKinds, profile) { IsRunning = !isWatch }.With(Connected);
		var run = new LiveRun(host) { IsWatch = isWatch, Offers = [("maker.state", "Maker.Sticks", [Off, On]), ("maker.state", "Maker.Sticks", [None, None])], OfferedDevices = ["left", "pedals"] };
		return (await EditorPage.OpenAsync(host), run);
	}

	[Fact]
	public async Task AnExtensionThatNamesAMaker_HasAHeadingForEachOfItsDevices()
	{
		var (page, run) = await OpenMakerAsync(""" "one": { "type": "maker.state", "package": "Maker.Sticks", "settings": { "device": "pedals", "function": "zoom" } } """);
		await using var closes = page;
		Assert.DoesNotContain(run.Asked, static asked => !asked.Extensions.IsEmpty);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Maker']");
		await page.UntilAsync(() => run.Asked is [.., { Extensions: ["Maker.Sticks"] }]);

		Assert.Equal(["left/Shift 1", "left/Zoom", "pedals/Shift 1", "pedals/Zoom"], page.All("main .row.ctl").Select(static row => row["data-control"]));
		Assert.Equal(2, page.All(".ctl-head").Count());
		await page.UntilAsync(() => page.All("main .row.ctl").ElementAt(1).Text.Contains("yes", StringComparison.Ordinal));
		var rows = page.All("main .row.ctl").Select(static row => row.Text).ToArray();
		Assert.Contains("no", rows[0], StringComparison.Ordinal);
		Assert.Contains("–", rows[3], StringComparison.Ordinal);

		// What the profile has of the pedals isn't that of the stick.
		await page.ClickAsync(page.All("main .row.ctl").ElementAt(3));
		Assert.Contains("In this profile as", page.Text(".reported-one"), StringComparison.Ordinal);
		await page.ClickAsync(page.All("main .row.ctl").ElementAt(1));
		await page.ClickAsync("#reported-add");
		await page.UntilAsync(() => page.Text(".reported-one").Contains("In this profile as", StringComparison.Ordinal));
		await page.UntilAsync(() => page.Host.Edited("maker").Computed!.Values.Any(static source => source.Settings["device"]!.ToString() == "left" && source.Settings["function"]!.ToString() == "zoom"));
	}

	/// <summary>Without that, it looks as if the device had nothing to say.</summary>
	[Theory]
	[InlineData(true, "The app sends no values for these.")]
	[InlineData(false, "No values from the running profile.")]
	public async Task ADeviceWithoutAList_SaysSoInItsHeading(bool isWatch, string says)
	{
		var (page, run) = await OpenMakerAsync(isWatch: isWatch);
		await using var closes = page;
		run.Offers = [run.Offers[0]];
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Maker']");

		await page.UntilAsync(() => page.All(".ctl-head").ElementAt(1).Text.Contains(says, StringComparison.Ordinal));
		Assert.DoesNotContain("No values", page.All(".ctl-head").First().Text, StringComparison.Ordinal);
		Assert.DoesNotContain("no values", page.All(".ctl-head").First().Text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ANewState_NamesTheDevice_AndItsListHasOnlyThoseOfTheMaker()
	{
		var (page, _) = await OpenMakerAsync();
		await using var closes = page;
		await page.ClickAsync("#tab-states");
		await page.ClickAsync("#state-add");
		await page.FillAsync("#picker-text", "maker…");
		await page.PressAsync("Enter");
		Assert.Equal("Which state of Maker?", page.Question());
		// Below the list, so that it is in view however long that is.
		Assert.StartsWith("Show everything Maker reports now", page.Text(".pick-last"), StringComparison.Ordinal);
		await page.PressAsync("Escape");
		await page.FillAsync("#picker-text", "zoom");
		Assert.Equal(2, page.All("#pick-list .pick-row").Count(static row => row.One(".nm").Text == "Zoom" && row.Text.Contains("Maker", StringComparison.Ordinal)));
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Host.Edited("maker").Computed?.Count == 1);
		Assert.Equal(["left", "pedals"], page.All("select[id$=-settings-device] option").Select(static option => option["value"]).Where(static value => value is "left" or "right" or "pedals"));
		Assert.Contains("Left stick, Maker state", page.One("main .row.ctl").Text, StringComparison.Ordinal);
		Assert.Contains("Not used", page.One("main .row.ctl").Text, StringComparison.Ordinal);
	}

	/// <summary>One that needs a device isn't asked just because somebody looks.</summary>
	[Fact]
	public async Task AnExtensionThatNeedsADevice_HasNoList()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		Assert.DoesNotContain(page.All(".ctl-devices .b"), static tab => tab.Text.Contains("Stick state", StringComparison.Ordinal));
	}

	[Fact]
	public async Task AValue_IsAdded_AndThenLeadsToTheInput()
	{
		var (page, _) = await OpenAsync(controls: """{ "kind": "hold", "id": "h", "source": { "kind": "computed", "source": "gear" }, "layer": "landing" }""",
			// With another advanced setting it is still that state.
			computed: """ "gear": { "name": "Gear is down", "type": "demo.state", "package": "Demo.Game", "settings": { "field": "down", "hold": 5 } } """);
		await using var closes = page;
		Assert.Contains("mode Landing", Row(page, "Gear"), StringComparison.Ordinal);
		Assert.Contains("Not used", Row(page, "Landed"), StringComparison.Ordinal);

		await PickAsync(page, "Gear");
		Assert.Equal(["down", "going down", "down or going down"], page.All(".reported-value").Select(static value => value["data-value"]));
		Assert.Contains("Gear is down", page.All(".reported-value")[0].Text, StringComparison.Ordinal);
		Assert.Contains("mode Landing", page.All(".reported-value")[0].Text, StringComparison.Ordinal);

		await page.ClickAsync(page.All(".reported-value button").First());
		await page.UntilAsync(() => page.Host.Edited("reported").Computed?.Values.Any(static source => source is { Name: "Gear: going down", Package: "Demo.Game" }) == true);
		Assert.Contains("Not used yet", page.All(".reported-value")[1].Text, StringComparison.Ordinal);
		Assert.Single(page.All(".reported-value button"));

		// With only one entry there is nothing to choose from, so there is no list of one.
		await PickAsync(page, "Landed");
		Assert.StartsWith("Not in this profile", page.Text(".reported-one"), StringComparison.Ordinal);
		await page.ClickAsync("#reported-add");
		await page.UntilAsync(() => page.Text(".reported-one").Contains("In this profile as Landed, not used yet", StringComparison.Ordinal));
		Assert.Contains("Added, not used", Row(page, "Landed"), StringComparison.Ordinal);
		Assert.False(page.Has(".reported-value"));
		await page.ClickAsync("[data-scope=Profile]");
		Assert.Equal(["Flight/Gear"], page.All("main .row.ctl").Select(static row => row["data-control"]));
	}

	/// <summary>It has its details there, and not once more among the computed inputs.</summary>
	[Fact]
	public async Task AStateThatIsThere_LeadsToTheStates()
	{
		var (page, _) = await OpenAsync(computed: """ "gear": { "name": "Gear is down", "type": "demo.state", "package": "Demo.Game", "settings": { "field": "down" } } """);
		await using var closes = page;
		await PickAsync(page, "Gear");
		await page.ClickAsync(page.All(".reported-value a").First(static link => link.Text == "Gear is down"));
		Assert.True(page.One("#tab-states").HasClass("on"));
		await page.UntilAsync(() => page.Has("main .row.ctl.on"));
		Assert.Contains("Extension", page.One("main .row.ctl.on").Text, StringComparison.Ordinal);
		await page.PassAsync(2000);
		await page.ReloadAsync();
		await page.UntilAsync(() => page.One("#tab-states").HasClass("on") && page.Has("main .row.ctl.on"));

		// The other list has it too, and calls it the same.
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Computed]");
		Assert.Contains("State", page.One("main .row.ctl").Text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task WithoutTheGame_OneLineSaysWhy()
	{
		var (page, run) = await OpenAsync();
		await using var closes = page;
		Set(run, None, None, None, None, None);
		await page.UntilAsync(() => page.Has("#reported-none"));
		Assert.Equal("The game isn’t running.", page.Text("#reported-none > span"));
		Assert.True(page.One("#reported-none").HasClass("plain"));
		Assert.All(page.All(".ctl-head"), static head => Assert.DoesNotContain("running", head.Text, StringComparison.Ordinal));

		run.WhyNoOffer = ("The passphrase is wrong.", true);
		run.SendOffers();
		await page.UntilAsync(() => page.Text("#reported-none").Contains("passphrase", StringComparison.Ordinal));
		Assert.False(page.One("#reported-none").HasClass("plain"));

		await page.ClickAsync("#reported-connection");
		await page.UntilAsync(() => page.Has("#pf-extensions"));
	}

	[Fact]
	public async Task Follow_GoesToTheStateThatChanged()
	{
		var (page, run) = await OpenAsync();
		await using var closes = page;
		await page.UntilAsync(() => Row(page, "Gear").Contains("down", StringComparison.Ordinal));
		await page.ClickAsync("#controls-follow");
		run.OfferedNumber = 500.0;
		Set(run, On, Off, On, On, None);
		await page.UntilAsync(() => page.Has("#reported-details"));
		Assert.Equal("Flight/Landed", page.One("#reported-details")["data-control"]);

		// The stick goes on moving meanwhile, and that must not take the list away.
		run.Move("left", InputAbstractions.Axis.X, 0.9);
		Set(run, Off, On, On, On, None);
		await page.UntilAsync(() => page.One("#reported-details")["data-control"] == "Flight/Gear");
	}

	[Fact]
	public async Task TheFilterAndTheSearch_FindValuesToo()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await page.FocusAsync("#controls");
		await page.TypeAsync("going");

		Assert.Equal(["Flight/Gear"], page.All("main .row.ctl").Select(static row => row["data-control"]));

		await page.ClickAsync("#tab-states");
		await page.ClickAsync("#state-add");
		await page.AnswerAsync("demo game…", "show everything");
		Assert.Equal(4, page.All("main .row.ctl").Count());
	}

	/// <summary>Whoever types the name of an extension wants its list, and not the first thing that is called like that.</summary>
	[Theory]
	[InlineData("demo", "Show all of Demo Game")]
	[InlineData("demo game", "Show all of Demo Game")]
	[InlineData("dem", "Demo Game")]
	[InlineData("", "Demo Game")]
	public void TheNameOfAnExtension_FindsItsListFirst(string query, string first)
	{
		ProfileEditor.SearchItem[] items =
		[
			new(ProfileEditor.SearchGroup.Extensions, "Demo Game", "connection"), new(ProfileEditor.SearchGroup.Actions, "Show all of Demo Game", string.Empty) { About = "Demo Game" },
		];
		Assert.Equal(first, ProfileEditor.SearchItems.Find(items, ProfileEditor.SearchGroup.All, query)[0].Item.Title);
	}

	[Theory]
	[InlineData(0.4, "m/s", "0 m/s")]
	[InlineData(-0.4, "m/s", "0 m/s")]
	[InlineData(9_999.0, "m", "9999 m")]
	[InlineData(12_345.0, "m", "12.3 km")]
	[InlineData(2.25, "G", "2.3 G")]
	[InlineData(7.0, "°", "7 °")]
	[InlineData(7.126, null, "7.13")]
	public void Numbers_AreReadAtAGlance(double number, string? unit, string expected) => Assert.Equal(expected, ProfileEditor.ReportedThings.Text(number, unit));
}
