using System.Text.Json.Nodes;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.SlowAnswers;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The same as <see cref="LostAnswerPageTests"/>, with another window that edits too, and with new branches.</summary>
public sealed class LostAnswerWindowsPageTests
{
	/// <summary>
	/// Two windows change the same, so what was done here goes to a new branch. The app makes it, and the page doesn't hear of
	/// it. It asks again, and there must not be two.
	/// </summary>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ABranchForAConflict_IsMadeOnce(bool restarts)
	{
		await using var page = await OpenAsync("draft.", hasLibrary: false, hasErrors: false);
		await page.ClickAsync("[data-device='device/left']");
		await page.FillAsync("#device-name", "Mine");
		page.Host.EditElsewhere("flight", static document => document with { Devices = document.Devices!.SetItem("left", document.Devices["left"] with { Name = "Theirs" }) });
		page.Host.Holds = "branch.create";
		await page.PressAsync("Tab");
		await page.UntilAsync(() => page.Host.Held == 1);
		var made = Assert.Single(page.Host.Store.Branches("flight").Branches, static branch => branch.Id != BranchList.MainId).Id;
		await RenameAsync(page, "right", "Later");
		Lose(page, restarts);

		string[] names = ["Mine", "Later", "Pedals"];
		await page.UntilAsync(() => page.Host.HasPage && page.Has("#conflict-show") && InBranch().SequenceEqual(names));
		await page.PassAsync(5000);
		Assert.Equal(2, page.Host.Store.Branches("flight").Branches.Length);
		Assert.Equal(names, Names(page));
		Assert.Equal(names, InBranch());
		Assert.Equal(["Theirs", "Right stick", "Pedals"], Stored(page));

		string[] InBranch() => page.Host.Store.ReadDraft("flight", made) is not { } draft ? []
			: [..((string[])["left", "right", "pedals"]).Select(alias => ProfileJson.Parse(JsonNode.Parse(draft)!["document"]!.ToJsonString()).Devices![alias].Name!)];
	}

	/// <summary>The user starts a branch, hears nothing and does it again.</summary>
	[Fact]
	public async Task ANewBranchThatIsAskedForAgain_IsMadeOnce()
	{
		await using var page = await OpenAsync("draft.", hasLibrary: false, hasErrors: false);
		page.Host.Holds = "branch.create";
		await StartAsync();
		await page.UntilAsync(() => page.Host.Held == 1);
		Lose(page, restarts: false);
		await page.UntilAsync(() => page.Host.HasPage);
		await page.PassAsync(5000);

		await StartAsync();
		await page.UntilAsync(() => page.Text("#branch").Contains("Try", StringComparison.Ordinal));
		Assert.Equal(["Default", "Try"], page.Host.Store.Branches("flight").Branches.Select(static branch => branch.Name));

		async Task StartAsync()
		{
			await page.ClickAsync("#branch");
			await page.ClickAsync(page.All("#branch-dialog .row").Single(static row => row.Text.StartsWith("New branch", StringComparison.Ordinal)));
			await page.FillAsync("#branch-input", "Try");
			await page.PressAsync("Enter");
		}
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
