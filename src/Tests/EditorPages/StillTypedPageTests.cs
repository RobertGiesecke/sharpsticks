using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>An edit is saved soon, also while its field still has the keyboard and while one edit follows the other.</summary>
public sealed class StillTypedPageTests
{
	private static double? Scale(EditorPage page, string route) => page.Host.Stored("flight").Routes!.Value.OfType<SharpSticks.Profiles.AxisRouteDto>().Single(entry => entry.Id == route).Scale;

	[Fact]
	public async Task WhatIsTyped_IsSaved_BeforeTheFieldIsLeft()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("main [data-route=roll]");

		foreach (var number in new[] { 0.7, 0.8 })
		{
			await page.FillAsync("#p-scale", FormattableString.Invariant($"{number}"));
			await page.UntilAsync(() => Scale(page, "roll") == number);
		}

		Assert.Equal(("p-scale", "0.8"), (page.FocusedId, page.One("#p-scale").Value));
	}

	/// <summary>Nobody has to pause for it.</summary>
	[Fact]
	public async Task WhileOneEditFollowsTheOther_TheyAreSavedInBetween()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("main [data-route=roll]");
		var before = Scale(page, "roll");

		for (var step = 1; step <= 12; step++)
		{
			await page.EnterAsync("#p-scale", FormattableString.Invariant($"0.{10 + step}"));
			await page.PassAsync(400);
		}

		Assert.NotEqual(before, Scale(page, "roll"));
	}

	[Fact]
	public async Task AnEditInTheOtherWindow_LeavesTheFieldAlone_AndIsKept()
	{
		await using var windows = await TwoWindows.OpenAsync(new EditorHost(Flight));
		var (here, there) = windows;
		await here.ClickAsync("main [data-route=roll]");
		await here.FillAsync("#p-scale", "0.8");
		await there.ClickAsync("main [data-route=pitch]");
		await there.EnterAsync("#p-scale", "0.25");
		await windows.UntilAsync(() => Scale(here, "pitch") == 0.25);

		await here.FillAsync("#p-scale", "0.9");
		await windows.UntilAsync(() => Scale(here, "roll") == 0.9);
		Assert.Equal(0.25, Scale(here, "pitch"));
		Assert.Equal(("p-scale", "0.9"), (here.FocusedId, here.One("#p-scale").Value));
	}
}