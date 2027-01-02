using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The group "Next free" of the lists where an output is chosen.</summary>
public sealed class NextFreePageTests
{
	private const string Vjoy = """ "vjoy": { "deviceId": 1, "name": "vJoy 1", "axes": ["x", "y", "z", "rx", "ry", "rz", "slider1", "slider2"], "buttonCount": 128, "buttonNames": { "12": "Flares" } } """;

	private static string Button(string id, int from, int to, string output = "vjoy") =>
		$$"""{ "kind": "button", "id": "{{id}}", "layer": "main", "source": { "kind": "button", "device": "left", "button": {{from}} }, "target": { "kind": "outputButton", "output": "{{output}}", "button": {{to}} } }""";

	private static ProfileDocument Profile(string outputs, string more) => Change("free", $$"""  "outputs": { {{outputs}} } """, more);

	private static async Task<string[]> AskAsync(EditorPage page, string input)
	{
		await page.ClickAsync("#route-add");
		await page.FillAsync("#picker-text", input);
		await page.PressAsync("Enter");
		return Group(page);
	}

	/// <summary>The lines of the group, the one that Enter takes with a star.</summary>
	private static string[] Group(EditorPage page) =>
	[
		..page.All("#pick-list .pick-row")
			.Where(static row => row.Text.Contains("free one", StringComparison.Ordinal) || row.Text.Contains("No free", StringComparison.Ordinal) || row.Text.Contains("you used", StringComparison.Ordinal))
			.Select(static row => $"{(row["aria-selected"] == "true" ? "*" : null)}{row.Find(".nm")!.Text}: {row.Find(".d.nm.small")!.Text}"),
	];

	private static Task IsRoutedAsync(EditorPage page, int from, int to) => page.UntilAsync(() => page.Host.Edited("free").Routes!.Value[^1] is ButtonRouteDto { Source: DeviceButtonSourceDto source, Target: OutputButtonTargetDto { Output: "vjoy" } target }
		&& source.Button == from && target.Button == to);

	[Fact]
	public async Task ANewRoute_IsInsert_TheButton_AndEnter()
	{
		await using var page = await EditorPage.OpenAsync(Profile(Vjoy, Button("last", 1, 11)));

		// Button 12 has a name, so it is meant for something.
		Assert.Equal(["*Button 13: vJoy 1, after Button 11, the last one you used", "Button 3: vJoy 1, the lowest free one"], await AskAsync(page, "Button 21"));
		await page.PressAsync("Enter");
		Assert.False(page.Has("#picker"));
		await IsRoutedAsync(page, 21, 13);

		Assert.Equal("*Button 14: vJoy 1, after Button 13, the last one you used", (await AskAsync(page, "Button 22"))[0]);
		await page.PressAsync("ArrowDown");
		await page.PressAsync("Enter");
		await IsRoutedAsync(page, 22, 3);

		// What was chosen last counts, wherever its number is. The same one is only there once.
		Assert.Equal(["*Button 4: vJoy 1, after Button 3, the last one you used"], await AskAsync(page, "Button 23"));
		await page.PressAsync("Escape");

		// After undo nothing uses button 3 any more.
		await page.ClickAsync("#undo");
		Assert.Equal(["*Button 14: vJoy 1, after Button 13, the last one you used", "Button 3: vJoy 1, the lowest free one"], await AskAsync(page, "Button 23"));
	}

	[Fact]
	public async Task AnotherDevice_HasItsLowestFreeOne_AndOneThatIsFullSaysSo()
	{
		await using var page = await EditorPage.OpenAsync(Profile($$"""{{Vjoy}}, "second": { "deviceId": 2, "name": "vJoy 2", "axes": ["x"], "buttonCount": 2 }""", Button("last", 1, 11)));
		Assert.Equal(["*Button 13: vJoy 1, after Button 11, the last one you used", "Button 3: vJoy 1, the lowest free one", "Button 1: vJoy 2, the lowest free one"], await AskAsync(page, "Button 21"));
		await page.PressAsync("Escape");

		await using var full = await EditorPage.OpenAsync(Profile($$"""{{Vjoy}}, "second": { "deviceId": 2, "name": "vJoy 2", "axes": ["x"], "buttonCount": 2 }""",
			$"{Button("one", 1, 1, "second")}, {Button("two", 2, 2, "second")}"));
		Assert.Equal(["*Button 3: vJoy 1, the lowest free one", "No free button left on vJoy 2: everything is used or has a name"], await AskAsync(full, "Button 21"));
	}

	[Fact]
	public async Task AnAxis_GetsTheNextAxis_InTheOrderOfTheDevice_AndButtonsForWhoTypes()
	{
		await using var page = await EditorPage.OpenAsync(Profile(Vjoy, "") is var all ? all with { Routes = [..all.Routes!.Value.Where(static route => route.Layer == LayerDto.MainId)] } : all);

		// The last one is "seesaw", to slider 1.
		Assert.Equal(["*Slider 2: vJoy 1, after Slider 1, the last one you used", "RX: vJoy 1, the lowest free one"], (await AskAsync(page, "left x")).Select(static line => line.Replace("Rx", "RX", StringComparison.Ordinal)));
		await page.FillAsync("#picker-text", "button 3");
		Assert.Equal("Button 3", page.One("#pick-list .pick-row[aria-selected=true] .nm").Text);
		Assert.Single(page.All("#pick-list .pick-row"), static row => row.Find(".nm")!.Text == "Button 3");

		await page.FillAsync("#picker-text", "");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Host.Edited("free").Routes!.Value[^1] is AxisRouteDto { Target.Axis: Axis.Slider2 });
	}

	[Fact]
	public async Task WithoutAFreeAxis_EnterStillMeansAnAxis()
	{
		await using var page = await EditorPage.OpenAsync(Profile($$"""  "another": { "deviceId": 2, "name": "vJoy 2", "axes": [], "buttonCount": 2 }, {{Vjoy}}""", Button("one", 1, 1, "another")));
		Assert.Equal(["No free axis left on vJoy 1: everything is used or has a name"], await AskAsync(page, "left x"));
		await page.PressAsync("Enter");

		// Two axes of vJoy 1 are only used in other modes.
		await page.UntilAsync(() => page.Host.Edited("free").Routes!.Value[^1] is AxisRouteDto { Target.Axis: Axis.Rx });
	}

	[Fact]
	public async Task WhoTypesAName_GetsTheSameGroup_ForWhereItShouldGo()
	{
		await using var page = await EditorPage.OpenAsync(Profile(Vjoy, Button("last", 1, 20)));
		await AskAsync(page, "Button 21");
		await page.FillAsync("#picker-text", "Chaff");
		await page.PressAsync("Enter");
		Assert.Contains("Where should “Chaff” go?", page.One("#picker-text")["placeholder"] + page.One("#picker")["aria-label"], StringComparison.Ordinal);
		Assert.Equal(["*Button 21: vJoy 1, after Button 20, the last one you used", "Button 3: vJoy 1, the lowest free one"], Group(page));
		await page.PressAsync("Enter");
		await IsRoutedAsync(page, 21, 21);
		Assert.Equal("Chaff", page.Host.Edited("free").Outputs!["vjoy"].ButtonNames!["21"]);
	}

	[Fact]
	public async Task AStepOfAMacro_HasItToo()
	{
		await using var page = await EditorPage.OpenAsync(Profile(Vjoy, Button("last", 1, 11)));
		await page.ClickAsync("main [data-route=weapon-group]");
		await page.ClickAsync(page.All("aside button").First(static button => button.Text.StartsWith("Add step", StringComparison.Ordinal)));
		Assert.Equal(["*Button 13: vJoy 1, after Button 11, the last one you used", "Button 3: vJoy 1, the lowest free one"], Group(page));
	}
}
