using static SharpSticks.Tests.EditorPages.SlowAnswers;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The same as <see cref="LostAnswerPageTests"/>, but the edit is taken back only after the loss, when the page can ask nobody.</summary>
public sealed class LostAnswerUndoPageTests
{
	[Theory]
	[MemberData(nameof(CasesOfLoss), MemberType = typeof(SlowAnswers))]
	public async Task AnEditThatIsTakenBackAfterTheLoss_StaysTakenBack(string type, bool hasLibrary, bool hasErrors, bool restarts)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		await SaveWithoutAnswerAsync(page, type, "left", "One");
		Lose(page, restarts);
		await page.PressAsync("Ctrl+z");

		await SavedAsync(page, "Left stick", "Right stick", "Pedals");
	}
}
