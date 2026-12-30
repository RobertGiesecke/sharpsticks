using static SharpSticks.Tests.EditorPages.SlowAnswers;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The app answers late. What the user edits until then must not be lost.</summary>
public sealed class SlowAnswersTests
{
	/// <param name="type">The request whose first answer waits, see <see cref="EditorHost.Holds"/>.</param>
	/// <param name="hasLibrary">The devices are in the library, whose file is saved first.</param>
	/// <param name="hasErrors">The profile stays a draft.</param>
	[Theory]
	[MemberData(nameof(SlowAnswers.Cases), MemberType = typeof(SlowAnswers))]
	public async Task WhatIsEditedWhileASaveIsUnderWay_IsNotLost(string type, bool hasLibrary, bool hasErrors)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		var host = page.Host;
		host.Holds = type;
		await RenameAsync(page, "left", "One");
		await page.UntilAsync(() => host.Held == 1);
		await RenameAsync(page, "right", "Two");
		await page.PassAsync(3000);
		await RenameAsync(page, "pedals", "Three");
		Assert.Equal(["One", "Two", "Three"], Names(page));

		host.LetGo();
		await page.PassAsync(3000);
		Assert.Equal(["One", "Two", "Three"], Names(page));

		// Undo takes them back one by one, and redo brings them again.
		await page.PressAsync("Ctrl+z");
		Assert.Equal(["One", "Two", "Pedals"], Names(page));
		await page.PressAsync("Ctrl+z");
		Assert.Equal(["One", "Right stick", "Pedals"], Names(page));
		await page.PressAsync("Ctrl+z");
		Assert.Equal(Before, Names(page));
		await page.PressAsync("Ctrl+y", "Ctrl+y", "Ctrl+y");
		Assert.Equal(["One", "Two", "Three"], Names(page));

		// The app has them too.
		await LetGoAndReloadAsync(page, "One", "Two", "Three");
	}
}
