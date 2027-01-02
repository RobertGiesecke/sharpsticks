using System.Text.Json.Nodes;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The rarer settings of zones, of the mouse as an axis, of scrolling and of a mode.</summary>
public sealed class RareSettingsPageTests
{
	private const string Undone = ".toast[data-about=undone]";

	private const string Kinds =
		"""
		{ "type": "globals.aim", "category": "modifier", "properties": [
		  { "name": "any", "value": "axisSource", "required": false, "nullable": true, "default": null }, { "name": "stick", "value": "axisSource", "required": false, "nullable": true, "default": null, "mouseMode": "virtualStick" },
		  { "name": "moved", "value": "axisSource", "required": false, "nullable": true, "default": null, "mouseMode": "delta" }, { "name": "press", "value": "buttonTarget", "required": false, "nullable": true, "default": null } ] }
		""";

	private const string Mouse = """{ "kind": "mouseAxis", "axis": "x", "countsPerUnit": 800 }""";

	private static readonly ProfileDocument _Profile = Change("Rare", more:
		$$"""
		{ "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "pedals", "axis": "slider1" }, "zones": [
		  { "id": "z1", "min": -1, "max": 0, "mode": "pulse", "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } },
		  { "id": "z2", "min": 0, "max": 1, "target": { "kind": "scroll", "direction": "up" } }] },
		{ "kind": "axis", "id": "by-mouse", "layer": "main", "source": {{Mouse}}, "target": { "output": "vjoy", "axis": "ry" } },
		{ "kind": "axisToScroll", "id": "wheel", "layer": "main", "source": { "kind": "axis", "device": "pedals", "axis": "slider2" }, "axis": "vertical" },
		{ "kind": "button", "id": "notch", "layer": "main", "source": { "kind": "button", "device": "left", "button": 5 }, "target": { "kind": "scroll", "direction": "down", "amount": 240, "unit": "highResolution" } },
		{ "kind": "macro", "id": "steps", "layer": "main", "source": { "kind": "button", "device": "left", "button": 6 }, "onPress": [{ "kind": "wait", "durationMs": 300 }, { "kind": "scroll", "direction": "up", "amount": 2 }] },
		{ "kind": "axis", "id": "aim", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "x" }, "target": { "output": "vjoy", "axis": "rx" }, "modifier": { "kind": "custom", "type": "globals.aim", "values": {
		  "any": {{Mouse}}, "stick": {{Mouse}}, "moved": { "kind": "mouseAxis", "axis": "y", "mode": "delta" }, "press": { "kind": "scroll", "direction": "up" } } } }
		""");

	private static async Task<EditorPage> OpenAsync(string route, ProfileDocument? profile = null)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(Kinds, profile ?? _Profile).With(Connected));
		await page.ClickAsync($"main [data-route={route}]");
		return page;
	}

	private static async Task StoredAsync<T>(EditorPage page, string route, Func<T, bool> isRight) where T : RouteDto =>
		await page.UntilAsync(() => isRight((T)page.Host.Edited("rare").Routes!.Value.Single(other => other.Id == route)));

	private static Task ZonesAsync(EditorPage page, Func<ZoneDto, ZoneDto, bool> isRight) => StoredAsync<ZonesRouteDto>(page, "zones", route => isRight(route.Zones[0], route.Zones[1]));
	private static Task MouseAsync(EditorPage page, Func<MouseAxisSourceDto, bool> isRight) => StoredAsync<AxisRouteDto>(page, "by-mouse", route => isRight((MouseAxisSourceDto)route.Source));

	private static async Task PickAsync(EditorPage page, string field, string answer)
	{
		await page.ClickAsync(field);
		await page.FillAsync("#picker-text", answer);
		await page.PressAsync("Enter");
		Assert.False(page.Has("#picker"));
	}

	private static async Task SearchAsync(EditorPage page, string title)
	{
		await page.PressAsync("Ctrl+k");
		await page.ClickAsync("[data-group=Actions]");
		await page.ClickAsync(page.All("#search-list .row").First(row => row.Children.First().RawText == title));
	}

	[Fact]
	public async Task AZoneThatTaps_SaysForHowLong()
	{
		await using var page = await OpenAsync("zones");
		Assert.False(page.Has("#zone-1-tap"));
		Assert.Equal(("", "50"), (page.One("#zone-0-tap").Value, page.One("#zone-0-tap")["placeholder"]));

		await page.EnterAsync("#zone-0-tap", "120");
		await ZonesAsync(page, static (zone, _) => zone.PulseMs == 120);
		await page.EnterAsync("#zone-0-tap", "0");
		Assert.Equal("120", page.One("#zone-0-tap").Value);
		// The usual one counts here then, whatever is set for all zones.
		await page.EnterAsync("#zone-0-tap", "50");
		await ZonesAsync(page, static (zone, _) => zone.PulseMs == 50);
		await page.EnterAsync("#zone-0-tap", "");
		await ZonesAsync(page, static (zone, _) => zone.PulseMs is null);
		await page.PressAsync("Ctrl+z");
		Assert.Equal("50", page.One("#zone-0-tap").Value);
	}

	[Fact]
	public async Task OneToggle_ShowsNameAndEdgeOfAllZones_AndCountsThemWhileClosed()
	{
		await using var page = await OpenAsync("zones");
		Assert.Equal("Advanced", page.Text("#zones-advanced")[2..]);
		Assert.False(page.Has("#zone-0-name"));

		await page.ClickAsync("#zones-advanced");
		Assert.Equal(["Fire 2", "Scroll Up"], [page.One("#zone-0-name")["placeholder"]!, page.One("#zone-1-name")["placeholder"]!]);
		await page.EnterAsync("#zone-0-name", " Boost ");
		await page.ClickAsync("#zone-1-edge");
		await ZonesAsync(page, static (one, two) => one.Name == "Boost" && two.IncludeMax == false);

		await page.ClickAsync("#zones-advanced");
		Assert.Equal("Advanced, 2 changed", page.Text("#zones-advanced")[2..]);
		Assert.Equal("Zone 1, name Boost, Zone 2, includes upper edge off", page.One("#zones-advanced")["title"]);

		await page.ClickAsync("#zones-advanced");
		await page.EnterAsync("#zone-0-name", "");
		await page.ClickAsync("#zone-1-edge");
		await ZonesAsync(page, static (one, two) => one.Name is null && two.IncludeMax is null);
	}

	/// <summary>The library's state has no setting for it, so it keeps the value at its edge.</summary>
	[Fact]
	public async Task AStateOfTheZone_KeepsTheUpperEdge_AndThePageSaysSo()
	{
		await using var page = await OpenAsync("zones");
		await page.ClickAsync("#zone-0-state-add");
		await page.ClickAsync("#zones-advanced");
		Assert.False(page.Has("#zone-0-state-edge"));
		await page.ClickAsync("#zone-0-edge");
		Assert.Equal("The state of this zone still includes it.", page.Text("#zone-0-state-edge"));
	}

	[Fact]
	public async Task UndoAndTheSearch_LeadToAFieldOfAClosedToggle_OnlyForNow()
	{
		await using var page = await OpenAsync("zones");
		await SearchAsync(page, "Edit the name of zone 2");
		Assert.Equal("zone-1-name", page.FocusedId);
		await page.EnterAsync("#zone-1-name", "Up");
		await page.ClickAsync("main [data-route=roll]");
		await page.ClickAsync("main [data-route=zones]");
		Assert.False(page.Has("#zone-1-name"));

		await page.ClickAsync("main [data-route=roll]");
		await page.PressAsync("Ctrl+z");
		await page.ClickAsync(page.All($"{Undone} button").Single(static button => button.Text == "Show"));
		Assert.Equal("zone-1-name", page.FocusedId);
	}

	/// <summary>From where nothing of it can be seen.</summary>
	[Theory]
	[InlineData("zones", "zone-0-tap", "120", null)]
	[InlineData("zones", "zone-1-notches", "2", null)]
	[InlineData("zones", "zone-0-name", "Boost", "zones-advanced")]
	[InlineData("by-mouse", "p-counts", "500", null)]
	[InlineData("by-mouse", "p-gives", "Its movement", "p-advanced")]
	[InlineData("wheel", "p-fine-steps", null, null)]
	[InlineData("notch", "p-notches", "1", null)]
	[InlineData("steps", "macro-press-1-notches", "4", null)]
	public async Task TheNoticeOfUndo_LeadsToTheField(string route, string field, string? value, string? toggle)
	{
		await using var page = await OpenAsync(route);
		if (toggle is not null)
		{
			await page.ClickAsync($"#{toggle}");
		}

		await (value is null ? page.ClickAsync($"#{field}") : page.One($"#{field}").Tag == "select" ? page.ChooseAsync($"#{field}", value) : page.EnterAsync($"#{field}", value));
		if (toggle is not null)
		{
			await page.ClickAsync($"#{toggle}");
		}

		await page.ClickAsync("main [data-route=roll]");
		await page.PressAsync("Ctrl+z");
		await page.ClickAsync(page.All($"{Undone} button").Single(static button => button.Text == "Show"));
		Assert.Equal(field.StartsWith("macro", StringComparison.Ordinal) ? "macro-press" : field, page.FocusedId);
	}

	[Fact]
	public async Task AnInheritedRoute_ShowsThemToRead()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Kinds, _Profile).With(Connected));
		await page.ClickAsync("[data-mode=landing]");
		await page.ClickAsync("main [data-route=zones]");
		await page.ClickAsync("#zones-advanced");
		Assert.True(page.One("#zone-0-name").IsDisabled && page.One("#zone-0-edge").IsDisabled && page.One("#zone-0-tap").IsDisabled && page.One("#zone-1-notches").IsDisabled);

		await page.ClickAsync("main [data-route=by-mouse]");
		await page.ClickAsync("#p-advanced");
		Assert.True(page.One("#p-center").IsDisabled && page.One("#p-counts").IsDisabled && page.One("#p-gives").IsDisabled);
	}

	[Fact]
	public async Task AnAxisOfTheMouse_IsCenteredWithAButton_AndGivesAPositionOrItsMovement()
	{
		await using var page = await OpenAsync("by-mouse");
		Assert.Equal(("None", "800"), (page.Text("#p-center"), page.One("#p-counts").Value));
		await PickAsync(page, "#p-center", "Pinky");
		Assert.Equal("Pinky", page.Text("#p-center"));
		await MouseAsync(page, static mouse => mouse.Recenter is DeviceButtonSourceDto { Button: 11 });
		await page.ClickAsync("#p-center-clear");
		await MouseAsync(page, static mouse => mouse.Recenter is null);
		await page.PressAsync("Ctrl+z");

		await page.EnterAsync("#p-counts", "1000");
		await MouseAsync(page, static mouse => mouse.CountsPerUnit is null);

		Assert.False(page.Has("#p-gives"));
		await page.ClickAsync("#p-advanced");
		await page.ChooseAsync("#p-gives", "Its movement");
		Assert.False(page.Has("#p-center"));
		await MouseAsync(page, static mouse => mouse is { Mode: MouseAxisMode.Delta, Recenter: null });
		await page.ClickAsync("#p-advanced");
		Assert.Equal(("Advanced, 1 changed", "Mouse gives its movement"), (page.Text("#p-advanced")[2..], page.One("#p-advanced")["title"]));

		await page.PressAsync("Ctrl+z");
		Assert.Equal("Pinky", page.Text("#p-center"));
	}

	[Fact]
	public async Task InOwnCode_TheSettingCanSayWhatTheMouseGives()
	{
		await using var page = await OpenAsync("aim");
		await page.UntilAsync(() => page.Has("[data-setting=any]"));
		string Field(string setting, string part) => $"#{CustomText.FieldId($"routes[{_Profile.Routes!.Value.Length - 1}].modifier.values.{setting}")}-{part}";
		Assert.True(page.Has(Field("any", "center")) && page.Has(Field("any", "advanced")));
		Assert.True(page.Has(Field("stick", "center")) && !page.Has(Field("stick", "advanced")));
		Assert.True(page.Has(Field("moved", "counts")) && !page.Has(Field("moved", "center")) && !page.Has(Field("moved", "advanced")));

		await PickAsync(page, Field("any", "center"), "Pinky");
		await page.ClickAsync(Field("any", "advanced"));
		await page.ChooseAsync(Field("any", "gives"), "Its movement");
		Assert.False(page.Has(Field("any", "center")));
		await page.EnterAsync(Field("press", "notches"), "0.5");
		await ValuesAsync(static values => (string?)values["any"]!["mode"] == "delta" && (int?)values["press"]!["amount"] == 60);
		await page.PressAsync("Ctrl+z", "Ctrl+z");
		Assert.Equal("Pinky", page.Text(Field("any", "center")));

		Task ValuesAsync(Func<JsonObject, bool> isRight) => page.UntilAsync(() => JsonNode.Parse(page.Host.Store.ReadDraft("rare", BranchList.MainId) ?? "{}")!["document"]?["routes"]?.AsArray()[^1]!["modifier"]!["values"] is JsonObject values && isRight(values));
	}

	[Fact]
	public async Task AnAxisScrolls_InWholeNotchesOrFineSteps()
	{
		await using var page = await OpenAsync("wheel");
		await page.ClickAsync("#p-fine-steps");
		await StoredAsync<AxisToScrollRouteDto>(page, "wheel", static route => route.Unit == MouseScrollUnit.HighResolution);
		await page.ClickAsync("#p-fine-steps");
		await StoredAsync<AxisToScrollRouteDto>(page, "wheel", static route => route.Unit is null);
	}

	[Fact]
	public async Task HowFarAButtonScrolls_IsOneNumber_AndWhatTheFileHasStays_UntilItChanges()
	{
		await using var page = await OpenAsync("notch");
		Assert.Equal("2", page.One("#p-notches").Value);
		await page.FocusAsync("#p-notches");
		await page.PressAsync("Tab");
		Assert.True(page.One("#undo").IsDisabled);

		foreach (var (typed, amount, unit) in new (string, int?, MouseScrollUnit?)[] { ("0.5", 60, MouseScrollUnit.HighResolution), ("3", 3, null), ("1", null, null), ("0.33", 40, MouseScrollUnit.HighResolution) })
		{
			await page.EnterAsync("#p-notches", typed);
			await StoredAsync<ButtonRouteDto>(page, "notch", route => route.Target is ScrollTargetDto scroll && (scroll.Amount, scroll.Unit) == (amount, unit));
		}
	}

	[Fact]
	public async Task AStepAndAZone_ScrollSoFarToo()
	{
		await using var page = await OpenAsync("steps");
		await page.EnterAsync("#macro-press-1-notches", "4");
		await StoredAsync<MacroRouteDto>(page, "steps", static route => route.OnPress is [WaitDto, ScrollDto { Amount: 4, Unit: null }]);
		await page.PressAsync("Ctrl+z");
		Assert.Equal("2", page.One("#macro-press-1-notches").Value);

		await page.ClickAsync("main [data-route=zones]");
		await page.EnterAsync("#zone-1-notches", "2");
		await ZonesAsync(page, static (_, zone) => zone.Target is ScrollTargetDto { Amount: 2 });
	}

	[Fact]
	public async Task AMode_HidesInheritedRoutesOfTheSameInput_UnlessItIsSwitchedOff()
	{
		await using var page = await EditorPage.OpenAsync(_Profile);
		await page.ClickAsync("[data-mode=landing]");
		Assert.True(page.One("#mode-hide-input").IsChecked);
		Assert.Contains("fire", Hidden());
		await page.ClickAsync("#mode-hide-input");
		await page.UntilAsync(() => ModeTree.Find(page.Host.Edited("rare").Layers!.Value, "landing")!.HideSameSource == false);
		Assert.False(page.One("#mode-hide-input").IsChecked);
		Assert.DoesNotContain("fire", Hidden());
		await page.PressAsync("Ctrl+z");
		Assert.True(page.One("#mode-hide-input").IsChecked);

		// "Trigger" does something else in this mode.
		string[] Hidden() => page.Has("main [data-route=fire]") ? [] : ["fire"];
	}

	[Theory]
	[InlineData("zones", "zones[0].pulseMs", "zone-0-tap")]
	[InlineData("zones", "zones[1].target.amount", "zone-1-notches")]
	[InlineData("zones", "zones[1].target.button", "zone-1-output")]
	[InlineData("by-mouse", "source.countsPerUnit", "p-counts")]
	[InlineData("by-mouse", "source.recenter.device", "p-center")]
	[InlineData("notch", "target.amount", "p-notches")]
	[InlineData("steps", "onPress[1].amount", "macro-press-1-notches")]
	[InlineData("steps", "onPress[1].direction", "macro-press-1-what")]
	[InlineData("aim", "modifier.values.any.countsPerUnit", "custom-routes-22--modifier-values-any-counts")]
	[InlineData("aim", "modifier.values.moved.mode", "custom-routes-22--modifier-values-moved")]
	public void AProblem_LeadsToTheField(string route, string path, string field)
	{
		var index = _Profile.Routes!.Value.ToList().FindIndex(other => other.Id == route);
		var problem = new ProfileProblem { Severity = ProblemSeverity.Error, Code = "test", Path = $"routes[{index}].{path}", Message = "", Ids = [route] };
		Assert.Equal(field, ProblemField.Of(_Profile, problem, "main"));
	}
}