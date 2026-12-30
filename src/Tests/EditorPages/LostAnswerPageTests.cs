using static SharpSticks.Tests.EditorPages.SlowAnswers;

namespace SharpSticks.Tests.EditorPages;

/// <summary>
/// The app saves something, and the connection breaks before its answer. Nobody tells the page then that it was saved, so the
/// page must not take its own save for that of another window later.
/// </summary>
public sealed class LostAnswerPageTests
{
	[Theory]
	[MemberData(nameof(CasesOfLoss), MemberType = typeof(SlowAnswers))]
	public async Task AnEditThatIsTakenBackMeanwhile_StaysTakenBack(string type, bool hasLibrary, bool hasErrors, bool restarts)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		await SaveWithoutAnswerAsync(page, type, "left", "One");
		await page.PressAsync("Ctrl+z");
		Lose(page, restarts);

		await SavedAsync(page, "Left stick", "Right stick", "Pedals");
	}
}
