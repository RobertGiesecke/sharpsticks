namespace SharpSticks.Tests.EditorPages;

/// <inheritdoc cref="SearchActionsPageTestBase"/>
public sealed class SearchActionsPageTests : SearchActionsPageTestBase
{
	private const string Seesaw = "tab=inputs&group=device/PEDALS&origin=Z";

	[Theory]
	[InlineData(Seesaw, "#frame aside")]
	[InlineData(Seesaw, "#frame main")]
	[InlineData(Seesaw, "#frame > header")]
	public Task EveryControl_IsAnAction_ThatDoesTheSame(string place, string within) => EveryControlIsAnActionAsync(place, within);

	[Fact]
	public async Task ASwitch_IsCalledAfterWhatItDoesNow()
	{
		await using var page = await OpenAsync(Seesaw);
		foreach (var title in (string[])["Invert input axis", "Stop inverting input axis"])
		{
			await SearchAsync(page);
			await page.FillAsync("#search-text", "invert input");
			Assert.Equal(title, TitleOf(page.All("#search-list .row")[0]));
			await page.PressAsync("Enter");
		}
	}

	[Fact]
	public async Task WithoutAText_WhatIsHereComesFirst()
	{
		await using var page = await OpenAsync(Seesaw);

		await page.PressAsync("Ctrl+k");

		Assert.Contains("Seesaw", page.Text("#search-here"), StringComparison.Ordinal);
		Assert.Equal("search-here", page.One("#search-list").All(".search-head, .row").First().Id);
	}
}

/// <summary>The same for routes.</summary>
public sealed class SearchRouteActionsPageTests : SearchActionsPageTestBase
{
	[Theory]
	[InlineData("route=yaw")]
	[InlineData("mode=landing&route=roll")]
	public Task EveryControl_IsAnAction_ThatDoesTheSame(string place) => EveryControlIsAnActionAsync(place, "#frame aside");
}

/// <summary>The same for a macro, a device and a mode.</summary>
public sealed class SearchOtherActionsPageTests : SearchActionsPageTestBase
{
	[Theory]
	[InlineData("route=weapon-group", "#frame aside")]
	[InlineData("tab=devices&device=device/left", "#frame aside")]
	[InlineData("mode=landing", "#frame nav")]
	public Task EveryControl_IsAnAction_ThatDoesTheSame(string place, string within) => EveryControlIsAnActionAsync(place, within);
}