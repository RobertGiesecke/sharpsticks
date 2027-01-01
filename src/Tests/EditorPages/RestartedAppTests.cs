using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The app is started again while a page is open. The page goes on where it was, and what is edited then is saved.</summary>
public sealed class RestartedAppTests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task WhatIsEditedAfterwards_IsSaved(bool isRunning)
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(EditorProfiles.Flight) { IsRunning = isRunning });
		await page.ClickAsync("#tab-devices");
		foreach (var name in (string[])["One", "Two"])
		{
			await RenameAsync(page, "left", name);
			await page.UntilAsync(() => Saved(page, "left") == name);
		}

		page.Host.Restart();
		await page.UntilAsync(() => page.Host.HasPage);

		// The first save finds out that the app counts anew, the second one goes on from there.
		await RenameAsync(page, "right", "Three");
		await page.UntilAsync(() => Saved(page, "right") == "Three");
		await RenameAsync(page, "pedals", "Four");
		await page.UntilAsync(() => Saved(page, "pedals") == "Four");
		Assert.Equal("Two", Saved(page, "left"));
		Assert.False(page.Has("#conflict-show"));

		await page.PressAsync("Ctrl+z", "Ctrl+z", "Ctrl+z");
		await page.UntilAsync(() => (Saved(page, "left"), Saved(page, "right"), Saved(page, "pedals")) == ("One", "Right stick", "Pedals"));
	}

	/// <summary>A page of the app before shows problems that the new one doesn't have. What was edited meanwhile isn't lost.</summary>
	[Fact]
	public async Task AnotherVersion_LoadsThePageAgain_AfterItHasSaved()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(EditorProfiles.Flight));
		await page.ClickAsync("#tab-devices");
		page.Host.Restart();
		await page.UntilAsync(() => page.Host.HasPage);
		await RenameAsync(page, "left", "One");
		await page.UntilAsync(() => Saved(page, "left") == "One");
		Assert.Equal(0, page.Reloads);

		page.Host.Restart("another");
		await RenameAsync(page, "left", "Two");
		await page.UntilAsync(() => page.Reloads == 1);
		Assert.Equal("Two", Saved(page, "left"));
	}

	/// <summary>What waits for Apply while the profile runs, or the profile itself.</summary>
	private static string? Saved(EditorPage page, string alias) =>
		(page.Host.Store.ReadDraft("flight", "main") is { } draft ? ProfileJson.Parse(JsonNode.Parse(draft)!["document"]!.ToJsonString()) : page.Host.Stored("flight")).Devices![alias].Name;

	private static async Task RenameAsync(EditorPage page, string alias, string name)
	{
		await page.ClickAsync($"[data-device='device/{alias}']");
		await page.EnterAsync("#device-name", name);
	}
}
