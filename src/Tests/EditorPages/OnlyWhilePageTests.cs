using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A curve that applies only while a button is held, and the hardware beside the names of a route.</summary>
public sealed class OnlyWhilePageTests
{
	private static readonly ProfileDocument _Profile = Change("While", more: AxisRoute("while", "pedals", "slider1", "ry", more:
		""", "modifier": { "kind": "whenPressed", "buttons": [ { "kind": "button", "device": "left", "button": 2 } ], "pressed": { "kind": "curve", "exponent": 2 } }"""));

	private static async Task<EditorPage> OpenAsync(string route)
	{
		var page = await EditorPage.OpenAsync(_Profile);
		await page.ClickAsync($"main [data-route={route}]");
		return page;
	}

	[Fact]
	public async Task TheList_AndTheDetails_CallItTheSame()
	{
		await using var page = await OpenAsync("while");

		Assert.Equal("Only while Gimbal button", page.Text("main [data-route=while] .rt-shape"));
		Assert.Contains("Only while Gimbal button", page.Text("#curve-select"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheValueOfAnotherAxis_HasItsName_AlsoAsASharedOneAndInTheSearch()
	{
		const string value = """{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1" } }""";
		await using var page = await EditorPage.OpenAsync(Change("Value", $$""" "curves": { "stick": { "kind": "curve", "name": "Stick" }, "precision": { "kind": "curve", "name": "Precision" }, "other": {{value}} } """,
			AxisRoute("own", "pedals", "slider1", "ry", more: $$""", "modifier": {{value}} """) + "," + AxisRoute("shared", "pedals", "slider2", "rx", more: """, "modifier": { "kind": "ref", "curve": "other" } """)));

		Assert.Equal("Value of Brake lever", page.Text("main [data-route=own] .rt-shape"));
		Assert.Equal("Value of Brake lever", page.Text("main [data-route=shared] .rt-shape"));
		await page.ClickAsync("main [data-route=own]");
		Assert.Contains("Value of Brake lever", page.Text("#curve-select"), StringComparison.Ordinal);

		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("Value of Brake");
		Assert.Contains(page.All("#search-list .row"), static row => row.Text.Contains("Value of Brake lever", StringComparison.Ordinal) && row.Text.Contains("value of another axis", StringComparison.Ordinal));
	}

	[Fact]
	public async Task ItsTwoSides_AreTabs()
	{
		await using var page = await OpenAsync("while");

		Assert.Equal(["While held", "While not held"], page.All("#stage-tabs button").Select(static tab => tab.Text));
		Assert.True(page.One("#stage-tab-else").HasClass("on"));
		Assert.Equal("1", page.One("#p-exponent-else").Value);
		Assert.Equal("While not held", page.Text("#stage-pick-else label"));

		await page.ClickAsync("#stage-tab-held");
		Assert.True(page.One("#stage-tab-held").HasClass("on"));
		Assert.Equal("2", page.One("#p-exponent-held").Value);

		await page.ClickAsync("#stage-remove");
		Assert.False(page.Has("#stage-tabs"));
	}

	[Theory]
	[InlineData("yaw", "Right stick, | Z")]
	[InlineData("fire", "Right stick, | Button 1")]
	public async Task TheDevice_IsAPartOfItsOwn_ToBeLeftOut(string route, string parts)
	{
		await using var page = await OpenAsync(route);
		Assert.Equal(parts, page.One("#origin-in").Parts);
	}
}