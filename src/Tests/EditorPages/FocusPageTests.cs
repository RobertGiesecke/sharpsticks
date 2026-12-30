using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Where the keyboard is after the page has opened, and after a profile was chosen.</summary>
public sealed class FocusPageTests
{
	[Theory]
	[InlineData("routes", "routes-list")]
	[InlineData("inputs", "controls")]
	[InlineData("outputs", "controls")]
	[InlineData("devices", "devices-list")]
	[InlineData("profile", "pf-versions")]
	public async Task AProfileThatIsChosen_HasTheKeyboardInItsList(string tab, string list)
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight, Change("Scroll")).With(Connected));
		Assert.Equal("routes-list", page.FocusedId);
		await page.ClickAsync($"#tab-{tab}");

		// The last one is open already.
		foreach (var name in new[] { "Scroll", "Flight", "Flight" })
		{
			await page.ClickAsync("#profile");
			await page.FillAsync("#picker-input", name);
			await page.PressAsync("Enter");
			await page.UntilAsync(() => page.Text("#profile") == name && !page.Has("#profile-picker") && page.FocusedId == list, $"{name}: {page.FocusedId}");
		}
	}

	[Fact]
	public async Task ChoosingTheOpenProfile_KeepsItsChanges_AndEscapeGoesBackToTheButton()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight, Change("Scroll")));
		await page.ClickAsync("main [data-route=roll]");
		await page.EnterAsync("#p-scale", "0.5");

		await page.ClickAsync("#profile");
		await page.PressAsync("Escape");
		Assert.Equal("profile", page.FocusedId);
		await page.OpenProfileAsync("Flight");

		Assert.False(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task ANewProfile_IsOpenedWithTheKeyboardInItsRoutes()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("#profile");
		await page.FillAsync("#picker-input", "Fresh one");

		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Text("#profile") == "Fresh one" && page.FocusedId == "routes-list");
	}
}