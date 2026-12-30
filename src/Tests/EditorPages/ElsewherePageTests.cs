using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What one window says of branches when another one, or another branch, has done something.</summary>
public sealed class ElsewherePageTests
{
	private const string Failure = ".toast.bad[data-about=failure]";

	private static async Task ChooseAsync(EditorPage page, string start)
	{
		await page.ClickAsync("#branch");
		await page.ClickAsync(page.All("#branch-dialog .row").First(row => row.Text.StartsWith(start, StringComparison.Ordinal)));
	}

	[Fact]
	public async Task ABranchThatIsRemovedInTheOtherWindow_IsANoticeThatStays()
	{
		var host = new EditorHost(Flight);
		host.Store.CreateBranch("flight", BranchList.MainId, "Try", ProfileJson.Write(Flight));
		await using var windows = await TwoWindows.OpenAsync(host);
		var (here, there) = windows;
		await windows.DoAsync(async page =>
		{
			await ChooseAsync(page, "Try");
			await page.UntilAsync(() => page.Text("#branch") == "Try");
		});

		await ChooseAsync(there, "Remove");
		await there.PressAsync("Enter");
		await windows.UntilAsync(() => here.Text("#branch") == "Default" && here.Has(Failure));

		Assert.Equal("The branch was removed in another window.", here.Text($"{Failure} .toast-text"));
		Assert.DoesNotContain("removed in another window", here.Text("header"), StringComparison.Ordinal);
		await here.PassAsync(20000);
		await here.ClickAsync($"{Failure} [aria-label=Dismiss]");
		Assert.False(here.Has(Failure));
	}

	/// <summary>Both branches have a new route to the same output. Taking the other one too would give it two.</summary>
	[Fact]
	public async Task ANewRouteToTheSameOutput_IsHintedAtBeforeItIsMerged()
	{
		var start = Change("Hint");
		var host = new EditorHost(start);
		host.Store.Write("hint", ProfileJson.Write(start));
		var branch = host.Store.CreateBranch("hint", BranchList.MainId, "Try", ProfileJson.Write(start));
		host.Store.WriteBranch("hint", branch, ProfileJson.Write(With(ToButton("theirs", 3, 41), ToButton("alone", 4, 42))));
		host.Store.WriteBranch("hint", BranchList.MainId, ProfileJson.Write(With(ToButton("ours", 5, 41))));
		await using var page = await EditorPage.OpenAsync(host);

		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has(".pf-branch"));
		await page.ClickAsync(".pf-branch");
		await page.UntilAsync(() => page.All(".ver-change").Count == 2);

		var hint = Assert.Single(page.All(".ver-hinted")).Text;
		Assert.StartsWith("A new route here also goes to", hint, StringComparison.Ordinal);
		Assert.Contains("41", hint, StringComparison.Ordinal);

		static ProfileDocument With(params string[] routes) => Change("Hint", more: string.Join(", ", routes));
		static string ToButton(string id, int from, int to) => $$"""{ "kind": "button", "id": "{{id}}", "layer": "main", "source": { "kind": "button", "device": "left", "button": {{from}} }, "target": { "kind": "outputButton", "output": "vjoy", "button": {{to}} } }""";
	}
}