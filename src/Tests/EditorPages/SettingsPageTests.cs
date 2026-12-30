using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The ways to the settings of the app, and back. A section is marked only where a link has led to it.</summary>
public sealed class SettingsPageTests
{
	private static async Task CloseAsync(EditorPage page)
	{
		Assert.True(page.Has("#settings"));
		await page.ClickAsync("#settings-close");
		Assert.False(page.Has("#settings"));
	}

	[Fact]
	public async Task TheListOfProfiles_AndTheSearch_OpenThem()
	{
		await using var page = await EditorPage.OpenAsync(Flight);

		await page.ClickAsync("#profile");
		await page.ClickAsync(page.All("[id^=picker-row-]").Single(static row => row.Text.StartsWith("Settings", StringComparison.Ordinal)));
		await CloseAsync(page);

		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("settings");
		await page.ClickAsync(page.All("#search-list .row").First(static row => row.Text.StartsWith("Settings", StringComparison.Ordinal)));
		await CloseAsync(page);
	}

	/// <summary>The icon next to the clock opens such a link. The browser takes the tab that has the editor already, if there is one.</summary>
	[Fact]
	public async Task ALink_OpensThem_InANewTabAndInOneThatIsOpen()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight), "page=settings");
		Assert.DoesNotContain("page=settings", page.Address, StringComparison.Ordinal);
		await CloseAsync(page);

		await page.FollowAsync("page=settings");

		await page.UntilAsync(() => page.Has("#settings"));
		Assert.DoesNotContain("page=settings", page.Address, StringComparison.Ordinal);
		await CloseAsync(page);
	}

	[Fact]
	public async Task FromTheListOfProfiles_NoSectionIsMarked()
	{
		await using var page = await EditorPage.OpenAsync(Flight);

		await page.ClickAsync("#profile");
		await page.ClickAsync($"#{page.All("#picker-list .row").First(static row => row.Text.StartsWith("Settings", StringComparison.Ordinal))["id"]}");
		await page.UntilAsync(() => page.Has("#settings-order-title"));
		Assert.False(page.Has("[data-arrived]"));
	}

	[Fact]
	public async Task FromALink_ItsSectionIsMarked()
	{
		await using var page = await EditorPage.OpenAsync(Flight);

		await page.ClickAsync("#search-open");
		await page.FillAsync("#search-text", "settings: sound");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has("#settings-order-title[data-arrived]"));
	}
}
