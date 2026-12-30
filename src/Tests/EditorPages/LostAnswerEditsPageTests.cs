using static SharpSticks.Tests.EditorPages.SlowAnswers;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The same as <see cref="LostAnswerPageTests"/>, and the user goes on editing.</summary>
public sealed class LostAnswerEditsPageTests
{
	[Theory]
	[MemberData(nameof(CasesOfLoss), MemberType = typeof(SlowAnswers))]
	public async Task FurtherEditsOfTheSameAndOfOthers_AreSaved(string type, bool hasLibrary, bool hasErrors, bool restarts)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		await SaveWithoutAnswerAsync(page, type, "left", "One");
		await RenameAsync(page, "left", "Uno");
		Lose(page, restarts);
		await RenameAsync(page, "right", "Two");

		await SavedAsync(page, "Uno", "Two", "Pedals");
		await page.PressAsync("Ctrl+z", "Ctrl+z", "Ctrl+z");
		await SavedAsync(page, "Left stick", "Right stick", "Pedals");
	}
}
