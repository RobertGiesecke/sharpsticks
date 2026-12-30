using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Somebody has copied the file of a profile, so two have the same id. Neither starts until one gets another.</summary>
public sealed class TwoFilesPageTests
{
	[Fact]
	public async Task ThePageAsksWhichOneGetsANewId()
	{
		var host = new EditorHost(Change("Twin"), Change("Other")) { IsRunning = false };
		await using var page = await EditorPage.OpenAsync(host);
		Assert.False(page.One("#run").IsDisabled);

		host.Services.Sessions.NoticeFiles(host.Store);
		var path = host.Store.Find("twin")!.Path;
		var copy = Path.Combine(host.Folder, "Twin copy.sharpsticks.json");
		File.Copy(path, copy);
		host.Services.Sessions.NoticeFiles(host.Store);
		await page.UntilAsync(() => page.Has(".toast"));

		Assert.Contains("have the same id, so none of them can start. Which one gets a new id?", page.Text(".toast"), StringComparison.Ordinal);
		Assert.True(page.One("#run").IsDisabled);
		Assert.Contains("same id", page.One("#run")["data-why"], StringComparison.Ordinal);
		await page.ClickAsync(page.All(".toast button").Single(static button => button.Text.Contains("Twin copy.sharpsticks.json", StringComparison.Ordinal)));
		await page.UntilAsync(() => !page.Has(".toast.ask") && !page.One("#run").IsDisabled);
		Assert.Equal("twin", ProfileJson.Parse(File.ReadAllText(path)).Id);
		Assert.NotEqual("twin", ProfileJson.Parse(File.ReadAllText(copy)).Id);
	}
}
