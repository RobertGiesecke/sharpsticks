using static SharpSticks.Tests.EditorPages.SlowAnswers;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The app answers late, and until then the user takes the edit back or repeats it.</summary>
public sealed class SlowAnswersUndoTests
{
	/// <summary>Back to what the app had before, so that nothing seems to be left to save.</summary>
	[Theory]
	[MemberData(nameof(SlowAnswers.Cases), MemberType = typeof(SlowAnswers))]
	public async Task AnEditThatIsTakenBackWhileItIsSaved_IsTakenBackInTheAppToo(string type, bool hasLibrary, bool hasErrors)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		page.Host.Holds = type;
		await RenameAsync(page, "left", "One");
		await page.UntilAsync(() => page.Host.Held == 1);
		await page.PressAsync("Ctrl+z");
		Assert.Equal(Before, Names(page));
		await LetGoAndReloadAsync(page, Before);
	}

	/// <summary>The same with redo: what is being saved is the state before.</summary>
	[Theory]
	[MemberData(nameof(SlowAnswers.Cases), MemberType = typeof(SlowAnswers))]
	public async Task ARedoWhileTheUndoIsSaved_IsSavedToo(string type, bool hasLibrary, bool hasErrors)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		await RenameAsync(page, "left", "One");
		await page.UntilAsync(() => Stored(page)[0] == "One");
		page.Host.Holds = type;
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.Host.Held == 1);
		await page.PressAsync("Ctrl+y");
		await LetGoAndReloadAsync(page, "One", "Right stick", "Pedals");
	}
}
