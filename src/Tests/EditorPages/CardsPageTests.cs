using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The cards of buttons, fields and rows. Those of links are in <see cref="LinksPageTests"/>.</summary>
public sealed class CardsPageTests
{
	private static readonly ProfileDocument _Cards = Change("Cards", more:
		"""
		{ "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "pedals", "axis": "slider1" }, "zones": [
		  { "id": "z1", "min": 0.1, "max": 0.4, "target": { "kind": "outputButton", "output": "vjoy", "button": 79 } },
		  { "id": "z2", "min": 0.5, "max": 0.9, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }] }
		""");

	private static async Task<EditorPage> OpenAsync(string? route = null)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(_Cards).With(Connected));
		if (route is not null)
		{
			await page.ClickAsync($"main [data-route={route}]");
		}

		return page;
	}

	private static async Task HasCardAsync(EditorPage page, string selector, string start, params string[] parts)
	{
		var card = await page.CardAsync(selector);
		Assert.StartsWith(start, card, StringComparison.Ordinal);
		Assert.All(parts, part => Assert.Contains(part, card, StringComparison.Ordinal));
	}

	[Theory]
	[InlineData(".pick-zone-out button", "Center view")]
	[InlineData("#origin-in", "Left toe")]
	public async Task AButtonThatOpensAPicker_HasACard_WhichClosesForThePicker(string button, string name)
	{
		await using var page = await OpenAsync("zones");
		await HasCardAsync(page, button, name);

		await page.ClickAsync(button);
		Assert.True(page.Has("#picker"));
		Assert.Empty(page.Card);

		await page.PressAsync("Escape");
		await page.PassAsync(900);
		Assert.False(page.Has("#picker"));
		Assert.Empty(page.Card);
	}

	[Fact]
	public async Task TheNameField_HasACardForThePointer_ButNotForTheFocus()
	{
		await using var page = await OpenAsync("yaw");
		await HasCardAsync(page, "#nmIn", "Twist");
		await page.AwayAsync();

		await page.FocusAsync("#nmIn");
		await page.PassAsync(1200);

		Assert.Empty(page.Card);
	}

	[Fact]
	public async Task Typing_ClosesTheCardOfTheField()
	{
		await using var page = await OpenAsync("yaw");
		await page.FocusAsync("#nmIn");
		await HasCardAsync(page, "#nmIn", "Twist");

		await page.PressAsync("x");
		await page.PassAsync(900);

		Assert.Empty(page.Card);
	}

	[Fact]
	public async Task AModifier_HasACardInItsSelectAndInARow_WithEverythingThatUsesIt()
	{
		await using var page = await OpenAsync("yaw");

		await HasCardAsync(page, "#curve-select", "Stick");
		await HasCardAsync(page, "main [data-route=roll] .rt-shape a", "Stick");
		var uses = page.All("#control-card-uses .q").Select(static use => use.Text).ToArray();
		Assert.Contains(uses, static use => use.Contains("Yaw", StringComparison.Ordinal));
		Assert.Contains(uses, static use => use.Contains("Roll", StringComparison.Ordinal));

		await page.ClickAsync("[data-card=rename]");
		await page.UntilAsync(() => page.FocusedId?.StartsWith("shared-name", StringComparison.Ordinal) == true);
		Assert.Equal("Stick", page.One(":focus").Value);
		Assert.True(page.IsSelected(":focus"));
	}

	[Fact]
	public async Task AMode_HasACardInTheTreeAndInItsRoutes_AndSoHasItsButton()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("[data-mode=landing]");

		await HasCardAsync(page, ".mode-row[data-mode=landing] .carded", "Landing", "Mode", "Parent", "routes of its own");
		await HasCardAsync(page, "main .rt-note .carded", "Main");
		await HasCardAsync(page, "#mode-button-0", "Pinky");
	}

	[Fact]
	public async Task AStepOfAMacro_HasTheCardOfItsTarget()
	{
		await using var page = await OpenAsync("weapon-group");

		await HasCardAsync(page, "#macro-press .go", "Button 72", "vJoy 1");
	}

	[Fact]
	public async Task ADevice_HasACardInItsListAndOnItsButtonInInputs()
	{
		await using var page = await OpenAsync();

		await page.ClickAsync("#tab-devices");
		await HasCardAsync(page, "#devices-list [data-device='device/right'] .carded", "Right stick", "Input device");

		await page.ClickAsync("#tab-inputs");
		await HasCardAsync(page, ".ctl-devices [data-device='Right stick']", "Right stick");
		await HasCardAsync(page, ".ctl-devices [data-device=Mouse]", "Mouse", "Of this PC");
		await HasCardAsync(page, ".ctl-devices [data-device=Keyboard]", "Keyboard", "Of this PC");
	}

	[Fact]
	public async Task ALineOfTheHistory_HasTheCardOfWhatItLeadsTo()
	{
		await using var page = await OpenAsync("yaw");
		await page.PassAsync(2000);
		await page.ClickAsync("#tab-inputs");
		await page.PassAsync(2000);
		await page.ClickAsync("#tab-devices");
		await page.ClickAsync("#history-open");

		Assert.NotEmpty(await page.CardAsync("#history-list .carded"));
	}
}
