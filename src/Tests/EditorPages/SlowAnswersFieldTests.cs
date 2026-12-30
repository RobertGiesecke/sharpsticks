using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.SlowAnswers;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The app answers while the user is still at the field, or has just chosen something else there.</summary>
public sealed class SlowAnswersFieldTests
{
	[Theory]
	[MemberData(nameof(SlowAnswers.Cases), MemberType = typeof(SlowAnswers))]
	public async Task TheOldNameTypedAgain_IsSavedToo(string type, bool hasLibrary, bool hasErrors)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		page.Host.Holds = type;
		await RenameAsync(page, "left", "One");
		await page.UntilAsync(() => page.Host.Held == 1);
		await RenameAsync(page, "left", "Left stick");
		await LetGoAndReloadAsync(page, Before);
	}

	[Theory]
	[MemberData(nameof(SlowAnswers.Cases), MemberType = typeof(SlowAnswers))]
	public async Task AnEditInTheMomentOfTheAnswer_IsNotLost(string type, bool hasLibrary, bool hasErrors)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		page.Host.Holds = type;
		await RenameAsync(page, "left", "One");
		await page.UntilAsync(() => page.Host.Held == 1);
		await page.ClickAsync("[data-device='device/right']");
		await page.FillAsync("#device-name", "Two");

		// The answer comes while the field still has the focus, and once more right before an edit.
		page.Host.LetGo(hasLibrary ? "deviceFile.save" : type);
		await page.PressAsync("Tab");
		await page.UntilAsync(() => page.Host.Held == 1);
		page.Host.LetGo();
		await RenameAsync(page, "pedals", "Three");
		await LetGoAndReloadAsync(page, "One", "Two", "Three");
	}

	/// <summary>The file has the number already, and the page doesn't know that yet.</summary>
	/// <param name="isLeft">The field with the number has lost the focus before.</param>
	/// <param name="isNoticed">The app looks for files that were changed outside before the answer is there, and finds the one it has just written.</param>
	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	[InlineData(true, true)]
	public async Task ARangeChosenBeforeTheAnswer_IsKept(bool isLeft, bool isNoticed)
	{
		await using var page = await OpenAsync("draft.", false, false);
		await page.ClickAsync("[data-device='device/left']");
		const string range = "[data-axis=Slider1] [data-rest=range]";
		const string at = "[data-axis=Slider1] [data-rest=at]";
		await page.ChooseAsync(range, "Signed, −1 to 1");
		await page.ChooseAsync(at, "Other…");
		await page.UntilAsync(() => Rest()?.Value == 0);
		page.Host.Services.Sessions.NoticeFiles(page.Host.Store);
		page.Host.Holds = "draft.";
		await page.FillAsync("[data-axis=Slider1] input", "-0.8");
		if (isLeft)
		{
			await page.PressAsync("Tab");
		}

		await page.UntilAsync(() => page.Host.Held == 1);
		Assert.Equal(-0.8, Rest()?.Value);
		if (isNoticed)
		{
			page.Host.Services.Sessions.NoticeFiles(page.Host.Store);
		}

		await page.ChooseAsync(range, "Not set, −1 to 1");
		Assert.False(page.Has(at));
		page.Host.LetGo();
		await page.UntilAsync(() => Rest() is null);
		Assert.False(page.Has(at));

		NeutralDto? Rest() => page.Host.Stored("flight").Devices!["left"].Axes!["slider1"].Neutral;
	}
}
