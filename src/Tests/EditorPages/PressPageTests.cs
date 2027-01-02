using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>"When" beside an input: tapped, held longer, pressed twice and so on, and what a longer press does.</summary>
public sealed class PressPageTests
{
	private static async Task<EditorPage> OpenAsync(string route = "fire", string parts = "", string more = "")
	{
		var page = await EditorPage.OpenAsync(new EditorHost(Change("press", parts, more)).With(Connected));
		if (route.Length > 0)
		{
			await page.ClickAsync($"main [data-route={route}]");
		}

		return page;
	}

	private static ButtonSourceDto Source(EditorPage page, string route = "fire") =>
		((ButtonRouteDto)page.Host.Edited("press").Routes!.Value.Single(one => one.Id == route)).Source;

	private static Task IsAsync(EditorPage page, PressHow? how, double? ms = null, double? pulse = null) => page.UntilAsync(() =>
		how is null ? Source(page) is DeviceButtonSourceDto : Source(page) is PressSourceDto press && (press.How, press.Ms, press.PulseMs) == (how.Value, ms, pulse) && press.Source is DeviceButtonSourceDto { Button: 1 });

	private static string Row(EditorPage page, string route = "fire") => page.Text($"main [data-route={route}]");

	[Fact]
	public async Task EachWay_IsInTheList_AndInTheRow()
	{
		await using var page = await OpenAsync();
		Assert.Equal(["held down", "tapped", "held longer", "pressed twice", "pressed once", "switched by each press", "switched by a tap, or while held", "pressed while …"], page.One("#p-when").All("option").Select(static option => option.Text));
		Assert.False(page.Has("#p-when-ms"));

		await page.ChooseAsync("#p-when", "held longer");
		await IsAsync(page, PressHow.HeldFor);
		Assert.Contains("Trigger, held longer", Row(page), StringComparison.Ordinal);
		Assert.False(page.Has("#p-when-pulse"));
		await page.ChooseAsync("#p-when", "switched by each press");
		await IsAsync(page, PressHow.Toggled);
		Assert.False(page.Has("#p-when-ms"));
		await page.ChooseAsync("#p-when", "held down");
		await IsAsync(page, null);
		Assert.DoesNotContain("Trigger,", Row(page), StringComparison.Ordinal);
	}

	/// <summary>The usual time is there in gray, and isn't stored. The time stays with another way that has one.</summary>
	[Fact]
	public async Task ATime_IsOnlyStoredIfSomebodyTypesIt()
	{
		await using var page = await OpenAsync();
		await page.ChooseAsync("#p-when", "tapped");
		await IsAsync(page, PressHow.Tapped);
		Assert.Equal(("", "300"), (page.One("#p-when-ms").Value, page.One("#p-when-ms")["placeholder"]));
		Assert.Equal(("", "50"), (page.One("#p-when-pulse").Value, page.One("#p-when-pulse")["placeholder"]));

		await page.EnterAsync("#p-when-ms", "250");
		await page.EnterAsync("#p-when-pulse", "80");
		await IsAsync(page, PressHow.Tapped, 250, 80);
		await page.ChooseAsync("#p-when", "held longer");
		await IsAsync(page, PressHow.HeldFor, 250);
		await page.EnterAsync("#p-when-ms", "");
		await IsAsync(page, PressHow.HeldFor);
	}

	[Fact]
	public async Task AnotherInput_KeepsTheWay()
	{
		await using var page = await OpenAsync();
		await page.ChooseAsync("#p-when", "pressed twice");
		await page.ClickAsync("#origin-in");
		await page.FillAsync("#picker-text", "pinky");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Source(page) is PressSourceDto { How: PressHow.PressedTwice, Source: DeviceButtonSourceDto { Button: 11 } });
	}

	[Fact]
	public async Task ALongerPress_IsOneStepForUndo()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#add-longer");
		Assert.Equal("What does a longer press do?", page.Question());
		await page.FillAsync("#picker-text", "Landing gear");
		await page.PressAsync("Enter");
		await IsAsync(page, PressHow.Tapped);

		var routes = page.Host.Edited("press").Routes!.Value;
		var at = routes.IndexOf(routes.Single(static route => route.Id == "fire"));
		var longer = Assert.IsType<ButtonRouteDto>(routes[at + 1]);
		Assert.True(longer is { Source: PressSourceDto { How: PressHow.HeldFor, Ms: null, Source: DeviceButtonSourceDto { Device: "right", Button: 1 } }, Target: OutputButtonTargetDto { Button: 80 } });
		Assert.Equal(longer.Id, page.All("#routes-scroll .rt-row.on").Single()["data-route"]);
		// The new one is what was asked for, so there isn't a third, and nothing that only says so.
		Assert.False(page.Has("#add-longer"));

		await page.ClickAsync("main [data-route=fire]");
		Assert.False(page.Has("#add-longer"));
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => page.Host.Edited("press").Routes!.Value.Length == routes.Length - 1);
		await IsAsync(page, null);
		await page.UntilAsync(() => page.Has("#add-longer"));
	}

	/// <summary>Which of the two places is seen depends on the room. The name is never a part of what can be cut.</summary>
	[Fact]
	public async Task TheWay_CanStandBelowTheName_InEveryList()
	{
		await using var page = await OpenAsync();
		await page.ChooseAsync("#p-when", "held longer");
		await IsAsync(page, PressHow.HeldFor);
		AssertTwoPlaces(page, "main [data-route=fire]", "Trigger", ", held longer", "held longer");
		Assert.Single(page.All("main .way-line"));

		// The same from its output, in the list and in what uses it.
		var target = Assert.IsType<OutputButtonTargetDto>(((ButtonRouteDto)page.Host.Edited("press").Routes!.Value.Single(static route => route.Id == "fire")).Target);
		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-device='vJoy 1']");
		var row = $"main [data-control='Button {target.Button}']";
		await page.ClickAsync(row);
		AssertTwoPlaces(page, row, "Trigger", ", held longer", "held longer");
		var use = page.One("#control-uses [data-use=fire]");
		Assert.EndsWith("Trigger, held longerheld longer", use.Text, StringComparison.Ordinal);
		Assert.Equal("held longer", use.One(".way-below").Text);
	}

	[Theory]
	[InlineData("", "Trigger", ", tapped", "tapped")]
	[InlineData("""
		"inverted": true,
		""", "Trigger", ", tapped, inverted", "tapped, inverted")]
	[InlineData("""
		"name": "Shot",
		""", "Shot", "Trigger, tapped", "Trigger, tapped")]
	public async Task TheWayOfAState_CanStandBelowItsName(string more, string name, string behind, string below)
	{
		await using var page = await OpenAsync("", $$"""
			"computed": { "shot": { "type": "buttonState", {{more}} "settings": { "how": "held", "button": { "kind": "press", "how": "tapped", "source": { "kind": "button", "device": "right", "button": 1 } } } } }
			""");
		await page.ClickAsync("#tab-states");
		AssertTwoPlaces(page, "main .row.ctl", name, behind, below);
	}

	/// <summary>In the list of states and where one of them is the input of a route.</summary>
	[Theory]
	[InlineData("held", "inverted")]
	[InlineData("toggle", "switched by each press, inverted")]
	public async Task AnInvertedButton_SaysSoBehindItsName(string how, string way)
	{
		await using var page = await OpenAsync("", $$"""
			"computed": { "up": { "type": "buttonState", "inverted": true, "settings": { "how": "{{how}}", "button": { "kind": "button", "device": "right", "button": 1 } } } }
			""", """
			{ "kind": "button", "id": "up", "layer": "main", "source": { "kind": "computed", "source": "up" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 40 } }
			""");
		AssertTwoPlaces(page, "main [data-route=up]", "Trigger", $", {way}", way);
		await page.ClickAsync("#tab-states");
		AssertTwoPlaces(page, "main .row.ctl", "Trigger", $", {way}", way);
	}

	private static void AssertTwoPlaces(EditorPage page, string row, string name, string behind, string below)
	{
		Assert.Contains($"{name}{behind}", page.Text(row), StringComparison.Ordinal);
		Assert.Equal((behind.Trim(), below), (page.Text($"{row} .way-in"), page.Text($"{row} .way-below")));
		// The card under the pointer and the link are those of the button, without its way.
		Assert.Contains(page.All($"{row} .link, {row} .carded"), named => named.Text == name);
	}

	[Fact]
	public async Task PressedWhile_AsksWhat_AndChangesNothingWithoutAnAnswer()
	{
		await using var page = await OpenAsync();
		await page.ChooseAsync("#p-when", "pressed while …");
		Assert.Equal("What has to be true when it is pressed?", page.Question());
		await page.PressAsync("Escape");
		Assert.IsType<DeviceButtonSourceDto>(Source(page));

		await page.ChooseAsync("#p-when", "pressed while …");
		await page.FillAsync("#picker-text", "pinky");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Source(page) is PressSourceDto { How: PressHow.PressedWhile, While: DeviceButtonSourceDto { Button: 11 } });
		Assert.Contains("Trigger, pressed while Pinky", Row(page), StringComparison.Ordinal);

		await page.ChooseAsync("#p-when-while-is", "is false");
		await page.UntilAsync(() => Source(page) is PressSourceDto { While: NotSourceDto { Source: DeviceButtonSourceDto { Button: 11 } } });
		Assert.Contains("Trigger, pressed while not Pinky", Row(page), StringComparison.Ordinal);

		await page.ClickAsync("#p-when-while");
		await page.FillAsync("#picker-text", "landing");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Source(page) is PressSourceDto { While: LayerSourceDto });
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Source(page) is PressSourceDto { While: NotSourceDto });
	}

	[Fact]
	public async Task PressedWhile_TakesATypedExpression_AndOpensIt()
	{
		await using var page = await OpenAsync();
		await page.ChooseAsync("#p-when", "pressed while …");
		await page.FillAsync("#picker-text", "Pinky and not Thumb");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Source(page) is PressSourceDto { While: ExpressionSourceDto });
		Assert.Contains("Trigger, pressed while Pinky and not Thumb", Row(page), StringComparison.Ordinal);
		Assert.Equal("true", page.One("#p-when-while")["aria-expanded"]);
		await page.ClickAsync("#p-when-while");
		Assert.Equal("false", page.One("#p-when-while")["aria-expanded"]);
	}

	[Fact]
	public async Task TheButtonOfAMode_HasItToo()
	{
		await using var page = await OpenAsync("");
		await page.ClickAsync("[data-mode=landing]");
		await page.ChooseAsync(page.All("select").Single(static select => select.Id?.StartsWith("mode-when-", StringComparison.Ordinal) == true), "pressed twice");
		await page.UntilAsync(() => page.Host.Edited("press").LayerControls!.Value.Any(static control => control.Source is PressSourceDto { How: PressHow.PressedTwice, Source: DeviceButtonSourceDto { Button: 11 } }));
	}

	[Theory]
	[InlineData("tempo", "held longer")]
	[InlineData("double tap", "pressed twice")]
	[InlineData("smart toggle", "switched by a tap")]
	public async Task TheSearch_KnowsWhatOthersCallIt(string typed, string expected)
	{
		await using var page = await OpenAsync();
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync(typed);
		Assert.Contains(page.All("#search-list .row"), row => row.Text.Contains(expected, StringComparison.Ordinal));
	}
}
