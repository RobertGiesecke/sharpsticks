using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The profile that runs while no other profile’s program does, and programs with a folder.</summary>
public sealed class NoProgramFitsPageTests : StartsPageTestBase
{
	[Fact]
	public async Task TheSettings_ChooseIt_AndNothingAgain()
	{
		var page = await OpenAsync(Flight, StartedBy("Landing"));
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("profile’s program runs");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.FocusedId == "settings-fallback");
		Assert.Equal(string.Empty, page.One("#settings-fallback").Value);
		await page.ChooseAsync("#settings-fallback", "Landing");
		await page.UntilAsync(() => _Settings.Read().WhenNoProgramFits == "landing" && page.One("#settings-fallback").Value == "landing");
		await page.ChooseAsync("#settings-fallback", "nothing");
		await page.UntilAsync(() => _Settings.Read().WhenNoProgramFits is null);
		await page.PressAsync("Escape");


	}
}