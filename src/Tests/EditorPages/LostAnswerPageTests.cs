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

	/// <summary>Taken back only after the loss, when the page can ask nobody.</summary>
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

	/// <summary>The connection was gone before the app got anything.</summary>
	[Theory]
	[MemberData(nameof(CasesOfLoss), MemberType = typeof(SlowAnswers))]
	public async Task WhatTheAppNeverGot_IsSaved(string type, bool hasLibrary, bool hasErrors, bool restarts)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		var asked = false;
		page.Host.Instead = (request, handle) =>
		{
			if (!request["type"]!.GetValue<string>().StartsWith(type, StringComparison.Ordinal))
			{
				return handle();
			}

			asked = true;
			return null;
		};
		await RenameAsync(page, "left", "One");
		await page.UntilAsync(() => asked);
		await RenameAsync(page, "right", "Two");
		page.Host.Instead = null;
		Lose(page, restarts);

		await SavedAsync(page, "One", "Two", "Pedals");
	}
}
