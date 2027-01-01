using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Zones of an axis that press nothing, or nothing yet.</summary>
public sealed class ZonesPageTests
{
	private const string StillDrives = "Brake lever still drives “Zoom” from Main. The first output here replaces that.";

	// The brake lever drives Zoom in Main.
	private static readonly ProfileDocument _Zones = Change("Zones", more:
		"""
		{ "kind": "zones", "id": "zones", "layer": "gimbals", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" }, "zones": [
		  { "id": "z1", "min": 0, "max": 0.2 }, { "id": "z2", "min": 0.3, "max": 0.5 }, { "id": "z3", "min": 0.8, "max": 1 }] }
		""");

	private static async Task<EditorPage> OpenAsync(ProfileDocument profile, string mode = "gimbals", string route = "zones")
	{
		var page = await EditorPage.OpenAsync(profile);
		await page.ClickAsync($"[data-mode={mode}]");
		await page.ClickAsync($"main [data-route={route}]");
		return page;
	}

	private static async Task AnswerAsync(EditorPage page, string answer)
	{
		await page.FillAsync("#picker-text", answer);
		await page.PressAsync("Enter");
		Assert.False(page.Has("#picker"));
	}

	private static string[] Order(EditorPage page) => [..page.All("#routes-scroll .rt-row[data-route]").Select(static row => row["data-route"]!)];
	private static string Row(EditorPage page, string route) => page.One($"#routes-scroll [data-route={route}]").Parts;

	[Fact]
	public async Task TheInheritedRoute_GoesOnUntilTheFirstOutput()
	{
		await using var page = await OpenAsync(_Zones);

		Assert.Contains("| 3 zones, no output yet |", Row(page, "zones"), StringComparison.Ordinal);
		Assert.Contains("| from Main", Row(page, "zoom"), StringComparison.Ordinal);
		Assert.DoesNotContain("overrides", Row(page, "zones"), StringComparison.Ordinal);
		Assert.Equal(StillDrives, page.Text("#still-drives"));
		Assert.False(page.Has("#to-fix"));

		await page.ClickAsync("#zone-1-output");
		Assert.Equal("Replaces “Zoom” from Main in this mode.", page.Text("#picker-note"));
		await AnswerAsync(page, "Fire 2");

		Assert.False(page.Has("#still-drives"));
		Assert.False(page.Has("#routes-scroll .rt-row[data-route=zoom]"));
		Assert.Contains("| Fire 2 |", Row(page, "zones"), StringComparison.Ordinal);
		Assert.Contains("overrides", Row(page, "zones"), StringComparison.Ordinal);
		Assert.Contains("replaced from Main", page.Text("#routes-scroll"), StringComparison.Ordinal);
		await page.ClickAsync("#zone-0-output");
		Assert.False(page.Has("#picker-note"));
		await page.PressAsync("Escape");

		await page.ClickAsync("#undo");
		Assert.Equal(StillDrives, page.Text("#still-drives"));
		Assert.Contains("| from Main", Row(page, "zoom"), StringComparison.Ordinal);

		await page.ClickAsync("#still-drives-go");
		Assert.EndsWith("#profile=zones&route=zoom", page.Address, StringComparison.Ordinal);
		Assert.Equal("Zoom", page.One("#nmOut").Value);
	}

	/// <summary>It stands below the route that it will replace, and then where that one was.</summary>
	[Fact]
	public async Task TheFirstOutput_LetsTheRouteStayWhereItIs()
	{
		await using var page = await OpenAsync(_Zones);
		var order = Order(page);
		var place = Array.IndexOf(order, "zoom");
		Assert.Equal("zones", order[place + 1]);
		Assert.NotEqual(order.Length - 2, place);

		await page.ClickAsync("#zone-0-output");
		await AnswerAsync(page, "Fire 2");
		Assert.Equal(order.Where(static route => route != "zoom"), Order(page));

		// Also in a mode that inherits both.
		await page.ClickAsync("#undo");
		await page.ClickAsync("[data-mode=gimbals-fine]");
		Assert.Equal("zones", Order(page)[Array.IndexOf(Order(page), "zoom") + 1]);
	}

	[Fact]
	public async Task ALinkedZone_MakesRoomOnlyIfThereIsNoOther()
	{
		await using var page = await OpenAsync(Change("Full", more:
			"""
			{ "kind": "zones", "id": "zones", "layer": "gimbals", "source": { "kind": "axis", "device": "left", "axis": "slider1" }, "zones": [
			  { "id": "z1", "min": -1, "max": 0.6 }, { "id": "z2", "min": 0.6, "max": 1 }] }
			"""));
		string To(int zone) => page.One($"#zone-{zone}-to").Value;
		await page.ClickAsync("#zone-0-state-add");
		await page.EnterAsync("#zone-0-state-name", "Brake pulled");
		await page.EnterAsync("#zones-count", "3");
		Assert.Equal(("0.6", "0.8"), (To(0), To(1)));
		Assert.True(page.Has("#zone-0-state-name"));

		await page.ClickAsync("#undo");
		await page.ClickAsync("#zone-1-state-add");
		await page.EnterAsync("#zones-count", "3");
		Assert.Equal(("-0.2", "1"), (To(0), To(1)));
		Assert.True(page.Has("#zone-0-state-add"));
		Assert.Contains("This zone made room and no longer follows the state “Brake pulled”.", page.Text(".toast-text"), StringComparison.Ordinal);
		await page.ClickAsync("#undo");
		Assert.Equal(("0.6", "Brake pulled"), (To(0), page.One("#zone-0-state-name").Value));
	}

	[Fact]
	public async Task AZone_IsAddedAtOnce_AndGetsAndLosesItsOutput()
	{
		await using var page = await OpenAsync(_Zones);
		string[] Edges() => [..Enumerable.Range(0, page.All(".zone").Count).Select(index => $"{page.One($"#zone-{index}-from").Value} to {page.One($"#zone-{index}-to").Value}")];

		await page.EnterAsync("#zones-count", "4");
		Assert.False(page.Has("#picker"));
		Assert.Equal(["0 to 0.2", "0.3 to 0.5", "0.8 to 1", "0.5 to 0.8"], Edges());
		await page.EnterAsync("#zones-count", "5");
		Assert.Equal("0.2 to 0.3", Edges()[4]);
		// Now all of it is taken.
		await page.EnterAsync("#zones-count", "6");
		Assert.Equal(["0.5 to 0.65", "0.65 to 0.8"], [Edges()[3], Edges()[5]]);
		await page.ClickAsync("#undo");
		Assert.Equal(["0 to 0.2", "0.3 to 0.5", "0.8 to 1", "0.5 to 0.8", "0.2 to 0.3"], Edges());

		Assert.Equal("No output", page.Text("#zone-3-output"));
		Assert.True(page.One("#zone-3-how").IsDisabled);
		Assert.Equal("Only for a zone with an output.", page.One("#zone-3-how")["title"]);
		await page.ClickAsync("#zone-3-output");
		Assert.DoesNotContain(page.All("#pick-list .pick-row"), static row => row.Text.Contains("No output", StringComparison.Ordinal));
		await AnswerAsync(page, "Fire 2");
		Assert.Equal("Fire 2", page.Text("#zone-3-output"));
		Assert.False(page.One("#zone-3-how").IsDisabled);

		await page.ClickAsync("#zone-3-output");
		Assert.StartsWith("No output", page.Text("#pick-row-0"), StringComparison.Ordinal);
		// Enter alone takes no output away.
		Assert.Equal("false", page.One("#pick-row-0")["aria-selected"]);
		await page.ClickAsync("#pick-row-0");
		Assert.Equal("No output", page.Text("#zone-3-output"));
		Assert.Equal(StillDrives, page.Text("#still-drives"));
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task Zones_CanBeStartedWithoutAnOutput()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("#route-add");
		await page.FillAsync("#picker-text", "Left toe");
		await page.PressAsync("Enter");
		Assert.Equal("Zones, without an output yet", page.Text("#pick-row-0 .nm"));
		// Whoever types a name and presses Enter means an output, and so does Enter alone.
		Assert.Equal("false", page.One("#pick-row-0")["aria-selected"]);
		await page.FillAsync("#picker-text", "zo");
		Assert.Equal("Zoom", page.One("#pick-list .pick-row[aria-selected=true] .nm").Text);
		await AnswerAsync(page, "zones");

		Assert.Equal(("0.5", "1", "No output"), (page.One("#zone-0-from").Value, page.One("#zone-0-to").Value, page.Text("#zone-0-output")));
		Assert.Contains("| 1 zone, no output yet |", page.One("#routes-scroll .rt-row.on").Parts, StringComparison.Ordinal);
		Assert.False(page.Has("#to-fix"));
		await page.ClickAsync("#undo");
		Assert.DoesNotContain("no output yet", page.Text("#routes-scroll"), StringComparison.Ordinal);

		// A button has no zones.
		await page.ClickAsync("#route-add");
		await page.FillAsync("#picker-text", "Pinky");
		await page.PressAsync("Enter");
		Assert.DoesNotContain(page.All("#pick-list .pick-row"), static row => row.Text.Contains("Zones", StringComparison.Ordinal));
	}

	[Fact]
	public async Task AZoneThatIsOnlyAState_DoesSomething()
	{
		await using var page = await OpenAsync(_Zones);
		string[] Fills() => [..page.All("#zone-strip rect[fill-opacity]").Select(static zone => zone["fill"]!)];
		Assert.Contains("| 3 zones, no output yet |", Row(page, "zones"), StringComparison.Ordinal);
		await page.ClickAsync("#zone-1-state-add");
		Assert.Contains("| 3 zones, 1 as a state |", Row(page, "zones"), StringComparison.Ordinal);
		await page.ClickAsync("#zone-2-state-add");
		Assert.Contains("| 3 zones, 2 as states |", Row(page, "zones"), StringComparison.Ordinal);
		Assert.Equal(["none", "var(--ac)", "var(--ac)"], Fills());
		Assert.False(page.Has("#to-fix"));
		// It still sends nothing, so the inherited route goes on.
		Assert.Equal(StillDrives, page.Text("#still-drives"));
	}

	[Fact]
	public async Task ASingleZone_LosesItsOutputBesideItsName()
	{
		await using var page = await OpenAsync(Change("Single", more:
			"""
			{ "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "pedals", "axis": "slider2" }, "zones": [
			  { "id": "z1", "min": 0.5, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } }] }
			"""), "main");
		Assert.Equal("Fire 2", page.One("#nmOut").Value);

		await page.ClickAsync("#origin-out");
		await page.FillAsync("#picker-text", "no output");
		await page.PressAsync("Enter");

		Assert.Equal(("No output", true), (page.One("#nmOut").Value, page.One("#nmOut").IsDisabled));
		Assert.Equal("Choose an output", page.Text("#origin-out"));
		Assert.Contains("| 1 zone, no output yet |", Row(page, "zones"), StringComparison.Ordinal);

		await page.ClickAsync("#origin-out");
		await AnswerAsync(page, "Fire 2");
		Assert.Equal("Fire 2", page.One("#nmOut").Value);
	}

	/// <summary>The running profile has no such route, so its axis says where it is.</summary>
	[Fact]
	public async Task TheStrip_ShowsWhereTheAxisIs_AndWhatDoesNothingAsAnOutline()
	{
		var host = new EditorHost(_Zones);
		var live = new LiveInputs(host.Store);
		host.Services = host.Services with { Telemetry = live };
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("[data-mode=gimbals]");
		await page.ClickAsync("main [data-route=zones]");
		await page.UntilAsync(() => live.GivesControls);
		string[] Colors() => [..page.All("#zone-strip rect[fill-opacity]").Select(static zone => $"{zone["fill"]} {zone["stroke"]}")];
		// Nothing is reported yet, so the input is where the slider would have it: at the low end.
		Assert.Equal(["none var(--live)", "none var(--ac)", "none var(--ac)"], Colors());

		live.Move("left", SharpSticks.InputAbstractions.Axis.Slider1, 0.8);
		await page.PassAsync(100);

		// 0.9 of its travel, in the last zone.
		Assert.Equal(["none var(--ac)", "none var(--ac)", "none var(--live)"], Colors());
		Assert.False(page.Has("#zone-strip .zone-input"));
	}

	[Fact]
	public async Task SeveralInheritedRoutes_AreCounted_AndNoneIsNoLine()
	{
		var two = _Zones with { Routes = _Zones.Routes!.Value.Add(((AxisRouteDto)_Zones.Routes.Value.First(static route => route.Id == "zoom")) with { Id = "brake", Target = new() { Output = "vjoy", Axis = SharpSticks.InputAbstractions.Axis.Slider2 } }) };
		await using (var page = await OpenAsync(two))
		{
			Assert.Equal("Brake lever still drives 2 routes from Main. The first output here replaces them.", page.Text("#still-drives"));
			await page.ClickAsync("#zone-0-output");
			Assert.Equal("Replaces 2 routes from Main in this mode.", page.Text("#picker-note"));
		}

		await using (var page = await OpenAsync(_Zones with { Routes = _Zones.Routes!.Value.RemoveAll(static route => route.Id == "zoom") }))
		{
			Assert.False(page.Has("#still-drives"));
			await page.ClickAsync("#zone-0-output");
			Assert.False(page.Has("#picker-note"));
		}
	}
}
