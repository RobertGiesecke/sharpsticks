using static SharpSticks.Tests.EditorPages.SlowAnswers;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The other half of <see cref="LostAnswerPageTests"/>: the connection breaks before the app gets anything.</summary>
public sealed class LostRequestPageTests
{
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
