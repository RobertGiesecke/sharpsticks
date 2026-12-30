using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The edges of a zone, typed: the strip follows each letter, and leaving the field is one step.</summary>
public sealed class ZoneNumbersPageTests
{
	private const string From = "#zone-0-from";
	private const string To = "#zone-0-to";

	private static async Task<EditorPage> OpenAsync()
	{
		var page = await EditorPage.OpenAsync(Change("Zones", more:
			"""{ "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "x" }, "zones": [{ "id": "low", "min": -0.5, "max": 0.5, "target": { "kind": "outputButton", "output": "vjoy", "button": 20 } }] }"""));
		await page.ClickAsync("main [data-route=zones]");
		return page;
	}

	private static string Strip(EditorPage page) => string.Join(' ', page.One("#zone-strip").All("path").Select(static path => path["d"]));
	private static ZoneDto Stored(EditorPage page) => page.Host.Stored("zones").Routes!.Value.OfType<ZonesRouteDto>().Single().Zones[0];

	[Theory]
	[InlineData(From, "-0.25", -0.25)]
	[InlineData(From, ".305", 0.305)]
	[InlineData(To, "0.80", 0.8)]
	public async Task TheStrip_FollowsWhatIsTyped_AndItIsOneStep(string field, string text, double value)
	{
		await using var page = await OpenAsync();
		var (before, start) = (Strip(page), page.One(field).Value);

		await page.FillAsync(field, text);
		Assert.NotEqual(before, Strip(page));
		Assert.Equal((text, field[1..]), (page.One(field).Value, page.FocusedId));
		await page.PressAsync("Tab");

		await page.UntilAsync(() => (field == From ? Stored(page).Min : Stored(page).Max) == value);
		await page.ClickAsync("#undo");
		Assert.Equal((before, start, true), (Strip(page), page.One(field).Value, page.One("#undo").IsDisabled));
	}

	[Fact]
	public async Task WhatIsNoEdge_IsNotTaken()
	{
		await using var page = await OpenAsync();
		await page.EnterAsync(From, "");
		Assert.Equal("-0.5", page.One(From).Value);
		Assert.True(page.One("#undo").IsDisabled);

		// Too far is as far as it goes.
		await page.EnterAsync(To, "5");
		Assert.Equal("1", page.One(To).Value);
	}
}