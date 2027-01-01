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

	// What one can do with the left stick, which only code knows, and with every device of the maker.
	private const string PartedKinds =
		"""
		{ "type": "maker.grip", "category": "source", "output": "button", "package": "Maker.Sticks", "label": "Maker grip", "description": "What the grip says.", "offersForDevice": true,
		  "properties": [{ "name": "device", "value": "inputDevice", "vendor": 1, "required": true }, { "name": "part", "value": "text", "required": true }] },
		{ "type": "maker.shift", "category": "output", "package": "Maker.Sticks", "label": "Maker shift", "description": "Switches the device.",
		  "properties": [{ "name": "device", "value": "inputDevice", "vendor": 1, "required": true }] },
		{ "type": "maker.lamp", "category": "valueOutput", "package": "Maker.Sticks", "label": "Maker lamp", "description": "One of its lamps.",
		  "properties": [{ "name": "device", "value": "inputDevice", "vendor": 1, "required": true }], "shown": { "name": "value", "value": "bool", "required": true } }
		""";

	private static async Task<(EditorPage Page, LiveRun Run)> OpenPartedAsync(string computed = "")
	{
		var host = new EditorHost(PartedKinds, string.Empty, [Maker(computed)], """, "forDevices": { "maker.grip": { "Left": [{ "name": "Dial", "values": { "part": "dial" } }, { "name": "Fold", "group": "Hinge", "values": { "part": "fold" } }], "Pedals": "No answer from the pedals." } }""").With(ConnectedMaker);
		var run = new LiveRun(host) { IsWatch = true, Offers = [("maker.grip", "Maker.Sticks", [On, Off])], OfferedDevices = ["left"] };
		return (await EditorPage.OpenAsync(host), run);
	}

	private static string[] Controls(EditorPage page) => [..page.All("main .row.ctl").Select(static row => row["data-control"]!)];
	private static string[] Headings(EditorPage page) => [..page.All(".ctl-head").Select(static head => head.One("span").Text)];

	/// <summary>With the pedals of <see cref="Maker"/>.</summary>
	private static DeviceList ConnectedMaker => Connected with
	{
		Devices = [..Connected.Devices!.Value.Select(static device => device.ProductName == "Pedals" ? device with { ProductGuid = InputAbstractions.ProductGuidEncoder.Encode(1, 7) } : device)],
	};

	private static ProfileDocument Maker(string computed)
	{
		var profile = Change("Maker", $$"""
			"layers": [{ "id": "main" }], "computed": { {{computed}} }, "routes": [ {{AxisRoute("plain", "left", "x", "x")}} ]
			""");
		var pedals = profile.Devices!["pedals"];
		var identity = pedals.Identities!["windows"] with { ProductGuid = InputAbstractions.ProductGuidEncoder.Encode(1, 7) };
		return profile with { Devices = profile.Devices.SetItem("pedals", pedals with { Identities = pedals.Identities.SetItem("windows", identity) }) };
	}

	private static async Task<(EditorPage Page, LiveRun Run)> OpenMakerAsync(string computed = "", bool isWatch = true)
	{
		var profile = Maker(computed);
		var host = new EditorHost(MakerKinds, profile) { IsRunning = !isWatch }.With(ConnectedMaker);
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

		// First what isn't tied to one device.
		Assert.Equal(["/type/maker.light", "/type/maker.state", "left/Shift 1", "left/Zoom", "pedals/Shift 1", "pedals/Zoom"], Controls(page));
		Assert.Equal(["In general", "Left stick", "Pedals"], Headings(page));
		await page.UntilAsync(() => page.All("main .row.ctl").ElementAt(3).Text.Contains("yes", StringComparison.Ordinal));
		var rows = page.All("main .row.ctl").Select(static row => row.Text).ToArray();
		Assert.Contains("no", rows[2], StringComparison.Ordinal);
		Assert.Contains("–", rows[5], StringComparison.Ordinal);

		// What the profile has of the pedals isn't that of the stick.
		await page.ClickAsync(page.All("main .row.ctl").ElementAt(5));
		Assert.Contains("In this profile as", page.Text(".reported-one"), StringComparison.Ordinal);
		await page.ClickAsync(page.All("main .row.ctl").ElementAt(3));
		await page.ClickAsync("#reported-add");
		await page.UntilAsync(() => page.Text(".reported-one").Contains("In this profile as", StringComparison.Ordinal));
		await page.UntilAsync(() => page.Host.Edited("maker").Computed!.Values.Any(static source => source.Settings["device"]!.ToString() == "left" && source.Settings["function"]!.ToString() == "zoom"));
	}

	[Fact]
	public async Task TheTabOfADevice_HasItsStates_UnderTheNameOfTheExtension()
	{
		var (page, run) = await OpenMakerAsync(""" "one": { "name": "Closer", "type": "maker.state", "package": "Maker.Sticks", "settings": { "device": "left", "function": "zoom" } } """);
		await using var closes = page;
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Right stick']");
		Assert.False(page.Has(".ctl-head"));
		await page.ClickAsync("[data-device='Left stick']");

		await page.UntilAsync(() => run.Asked is [.., { Extensions: ["Maker.Sticks"] }]);
		Assert.Equal(["Maker"], Headings(page));
		Assert.Equal(["MAKER.STICKS/Shift 1", "MAKER.STICKS/Zoom"], Controls(page)[^2..]);
		await page.UntilAsync(() => page.All("main .row.ctl").Last().Text.Contains("yes", StringComparison.Ordinal));
		Assert.Contains("Closer", page.All("main .row.ctl").Last().Text, StringComparison.Ordinal);

		// It is here, so it isn't under "Computed" as well. With the states it is always.
		await page.ClickAsync("[data-device=Computed]");
		Assert.Empty(Controls(page));
		await page.ClickAsync("#tab-states");
		Assert.Single(Controls(page));

		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Left stick']");
		await page.ClickAsync(page.All("main .row.ctl").ElementAt(page.All("main .row.ctl").Count() - 2));
		await page.ClickAsync("#reported-add");
		await page.UntilAsync(() => page.Host.Edited("maker").Computed?.Count == 2);
		await page.PassAsync(2000);
		await page.ReloadAsync();
		await page.UntilAsync(() => page.Has("main .row.ctl.on") && page.One("main .row.ctl.on")["data-control"] == "MAKER.STICKS/Shift 1");
	}

	[Fact]
	public async Task WhatTheCodeSaysOfADevice_IsOnItsTab_AndAFailureInTheHeading()
	{
		var (page, run) = await OpenPartedAsync();
		await using var closes = page;
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Left stick']");
		await page.UntilAsync(() => Headings(page) is ["Maker", "Hinge"]);
		Assert.Equal(["MAKER.STICKS/Dial", "MAKER.STICKS/Hinge/Fold"], Controls(page)[^2..]);
		await page.UntilAsync(() => page.All("main .row.ctl").ElementAt(Controls(page).Length - 2).Text.Contains("yes", StringComparison.Ordinal));
		Assert.NotEmpty(run.Asked);

		await page.ClickAsync("[data-device=Pedals]");
		Assert.Equal(["Maker"], Headings(page));
		Assert.Equal("Error in the extension: No answer from the pedals.", page.Text(".ctl-head .bad"));

		await page.ClickAsync("[data-device=Maker]");
		Assert.Equal(["In general", "Left stick", "Left stick, Hinge", "Pedals"], Headings(page));
		Assert.Equal(["/type/maker.grip", "/type/maker.lamp", "/type/maker.shift", "left/Dial", "left/type/maker.lamp", "left/type/maker.shift", "left/Hinge/Fold", "pedals/type/maker.lamp", "pedals/type/maker.shift"], Controls(page));
		Assert.Contains("No answer from the pedals.", page.All(".ctl-head").Last().Text, StringComparison.Ordinal);
	}

	private const string Used = """ "one": { "name": "Toe brake", "type": "maker.grip", "package": "Maker.Sticks", "settings": { "device": "pedals", "part": "toe" } }, "two": { "type": "maker.grip", "package": "Maker.Sticks", "settings": { "device": "left", "part": "fold" } } """;

	/// <summary>The profile still has it, and may use it, although the extension can't say what there is.</summary>
	[Fact]
	public async Task WhatTheProfileHas_StaysAfterAFailure()
	{
		var (page, _) = await OpenPartedAsync(Used);
		await using var closes = page;
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Pedals]");
		// The heading is there before the answer, because the profile has one.
		await page.UntilAsync(() => page.Has(".ctl-head .bad"));
		Assert.Equal(["Maker"], Headings(page));
		Assert.Contains("Error in the extension", page.Text(".ctl-head .bad"), StringComparison.Ordinal);
		var row = page.All("main .row.ctl").Last();
		Assert.Contains("Toe brake", row.Text, StringComparison.Ordinal);
		Assert.Contains("–", row.Text, StringComparison.Ordinal);
		Assert.Contains("Added, not used", row.Text, StringComparison.Ordinal);
		await page.ClickAsync(row);
		Assert.Contains("In this profile as Toe brake", page.Text(".reported-one"), StringComparison.Ordinal);
		Assert.Contains("Maker", page.Text("#reported-details .computed-type"), StringComparison.Ordinal);
		Assert.DoesNotContain("Maker.Sticks", page.Text("#reported-details"), StringComparison.Ordinal);

		// It isn't once more under "Computed", and neither is the other one.
		await page.ClickAsync("[data-device=Computed]");
		Assert.Empty(Controls(page));
		await page.ClickAsync("[data-device=Maker]");
		Assert.Single(Controls(page), static control => control == "pedals/profile/ONE");
	}

	/// <summary>Without the program nobody knows what there is, which isn't the same as nothing.</summary>
	[Theory]
	[InlineData("failed", "The extensions aren’t running, so ")]
	[InlineData("building", "The extensions are being built, so ")]
	public async Task WhileTheProgramIsNotThere_TheHeadingsSayWhy(string state, string why)
	{
		var host = new EditorHost(PartedKinds, string.Empty, [Maker(Used)], state: state).With(ConnectedMaker);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Pedals]");
		await page.UntilAsync(() => page.Has(".ctl-head-why") && page.Text(".ctl-head-why") == $"{why}only what this profile uses is listed.");
		Assert.Contains("Toe brake", page.All("main .row.ctl").Last().Text, StringComparison.Ordinal);
		Assert.False(page.Has(".ctl-head .bad"));

		await page.ClickAsync("[data-device=Maker]");
		Assert.Equal(["In general", "Left stick", "Pedals"], Headings(page));
		Assert.Equal(2, page.All(".ctl-head-why").Count(head => head.Text == $"{why}only the states that this profile uses are listed."));

		await page.ClickAsync("[data-device='Right stick']");
		Assert.False(page.Has(".ctl-head"));
	}

	/// <summary>A use stands with the device. What the extension can do in general isn't used by anything.</summary>
	[Fact]
	public async Task InGeneral_CountsNowhere()
	{
		var (page, _) = await OpenPartedAsync(Used);
		await using var closes = page;
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Maker]");
		await page.UntilAsync(() => Controls(page).Length == 10);
		Assert.EndsWith("7", page.Text("[data-scope=All]"), StringComparison.Ordinal);
		Assert.All(page.All("main .row.ctl").Take(3), static row => Assert.DoesNotContain("used", row.Text, StringComparison.OrdinalIgnoreCase));
		await page.ClickAsync("[data-scope=Profile]");
		Assert.DoesNotContain("In general", Headings(page));
	}

	[Fact]
	public async Task OnThePage_ADeviceThatIsNotConnected_SaysSo()
	{
		var host = new EditorHost(PartedKinds, string.Empty, [Maker("")], """, "forDevices": { "maker.grip": { "Left": [], "Pedals": [] } }""").With(Connected with { Devices = Connected.Devices!.Value.RemoveAll(static device => device.ProductName == "Pedals") });
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Maker]");
		await page.UntilAsync(() => page.Has(".ctl-head-why"));
		Assert.Equal("PedalsNot connected.", page.All(".ctl-head").Single(static head => head.Text.Contains("Not connected", StringComparison.Ordinal)).Text);
	}

	[Fact]
	public async Task AnOutputOfADevice_IsAddedFromThePage()
	{
		var (page, _) = await OpenPartedAsync();
		await using var closes = page;
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Maker]");
		await page.UntilAsync(() => Controls(page).Length == 9);

		// One for a device: the device is known.
		await page.ClickAsync("main .row.ctl[data-control='pedals/type/maker.lamp']");
		Assert.Equal("One of its lamps.", page.Text("#offered-about"));
		await page.ClickAsync("#offered-details button.b");
		await page.UntilAsync(() => page.Host.Edited("maker").ValueOutputs is [{ } output] && output.Values["device"]!.ToString() == "pedals");
		Assert.True(page.One("#tab-outputs").HasClass("on"));

		// One in general: that asks for which.
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Maker]");
		Assert.Contains("Added", page.One("main .row.ctl[data-control='pedals/type/maker.lamp']").Text, StringComparison.Ordinal);
		await page.ClickAsync("main .row.ctl[data-control='/type/maker.lamp']");
		await page.ClickAsync("#offered-details button.b");
		Assert.Equal("Maker lamp: for which device?", page.Question());
		await page.AnswerAsync("left");
		await page.UntilAsync(() => page.Host.Edited("maker").ValueOutputs?.Length == 2);

		// One that a button sets becomes a route, which still needs the button.
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Maker]");
		await page.ClickAsync("main .row.ctl[data-control='left/type/maker.shift']");
		await page.ClickAsync("#offered-details button.b");
		await page.AnswerAsync("trigger");
		await page.UntilAsync(() => page.Host.Edited("maker").Routes?.Length == 2);
	}

	[Fact]
	public async Task InAPicker_TheStatesOfADevice_StandWithTheDevice_AndSayWhatIsNow()
	{
		var (page, run) = await OpenMakerAsync(""" "one": { "name": "Closer", "type": "maker.state", "package": "Maker.Sticks", "settings": { "device": "left", "function": "zoom" } } """);
		await using var closes = page;
		await page.PressAsync("Insert");
		await page.FillAsync("#picker-text", "maker");
		var rows = page.All("#pick-list .pick-row").Select(static row => row.Text).ToArray();
		Assert.Single(rows, static row => row.Contains("Closer", StringComparison.Ordinal) && row.Contains("Left stick, Maker", StringComparison.Ordinal));
		Assert.Single(rows, static row => row.Contains("Shift 1", StringComparison.Ordinal) && row.Contains("Left stick, Maker", StringComparison.Ordinal));
		await page.UntilAsync(() => run.Asked is [.., { Extensions: ["Maker.Sticks"] }]);
		Assert.All(rows[..2], static row => Assert.Contains("State", row, StringComparison.Ordinal));
		await page.PressAsync("Escape");
		await page.UntilAsync(() => run.Asked[^1].Extensions.IsEmpty);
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

		await page.UntilAsync(() => page.All(".ctl-head").ElementAt(2).Text.Contains(says, StringComparison.Ordinal));
		Assert.DoesNotContain("No values", page.All(".ctl-head").ElementAt(1).Text, StringComparison.Ordinal);
		Assert.DoesNotContain("no values", page.All(".ctl-head").ElementAt(1).Text, StringComparison.Ordinal);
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
