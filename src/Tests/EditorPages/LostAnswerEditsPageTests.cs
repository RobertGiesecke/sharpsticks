using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.SlowAnswers;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The same as <see cref="LostAnswerPageTests"/>, and somebody goes on editing: in this page or in another window.</summary>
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

	[Theory]
	[MemberData(nameof(CasesOfLoss), MemberType = typeof(SlowAnswers))]
	public async Task WhatAnotherWindowDidMeanwhile_IsThereToo(string type, bool hasLibrary, bool hasErrors, bool restarts)
	{
		await using var page = await OpenAsync(type, hasLibrary, hasErrors);
		await SaveWithoutAnswerAsync(page, type, "left", "One");
		await page.PressAsync("Ctrl+z");
		await RenameAsync(page, "right", "Two");
		Lose(page, restarts);
		RenameElsewhere(page, type, "pedals", "Theirs");

		await SavedAsync(page, "Left stick", "Two", "Theirs");
	}

	/// <summary>Another window has given the same device another name, on top of the one that was saved without an answer.</summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task AnotherNameOfAnotherWindow_IsStillNoticed(bool restarts)
	{
		await using var page = await OpenAsync("draft.", false, false);
		await SaveWithoutAnswerAsync(page, "draft.", "left", "One");
		await RenameAsync(page, "left", "Uno");
		Lose(page, restarts);
		RenameElsewhere(page, "draft.", "left", "Theirs");

		await page.UntilAsync(() => page.Has("#conflict-show"));
		Assert.Equal("Uno", Names(page)[0]);
		Assert.Equal("Theirs", page.Host.Stored("flight").Devices!["left"].Name);
	}


	private static void RenameElsewhere(EditorPage page, string type, string alias, string name)
	{
		if (type == "deviceFile.save")
		{
			page.Host.EditElsewhere(Renamed);
		}
		else
		{
			page.Host.EditElsewhere("flight", profile => profile with { Devices = Renamed(profile.Devices!) });
		}

		ImmutableSortedDictionary<string, DeviceDto> Renamed(ImmutableSortedDictionary<string, DeviceDto> devices) => devices.SetItem(alias, devices[alias] with { Name = name });
	}
}
