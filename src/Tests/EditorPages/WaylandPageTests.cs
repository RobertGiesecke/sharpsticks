using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>On a PC that can't tell which window is in front, what asks for it is a warning. It is about the PC, so nothing of it is stored.</summary>
public sealed class WaylandPageTests : StartsPageTestBase
{
	private const string NotKnown = "This PC can't tell which window is in front.";

	private static readonly ProfileDocument _Profile = Change("Wayland", """
		"activation": { "programs": ["Game.exe"] }, "computed": {
			"front": { "type": "program", "name": "Game in front", "settings": { "program": "Game.exe", "when": "focused" } },
			"away": { "type": "program", "name": "Game away", "inverted": true, "settings": { "program": "Game.exe", "when": "focused" } },
			"runs": { "type": "program", "name": "Game runs", "settings": { "program": "Game.exe", "when": "running" } } }
		""");

	private static string[] About(EditorPage page) => [..page.All(".problem").Select(static row => row.Parts).Where(static row => row.Contains(NotKnown, StringComparison.Ordinal))];

	[Fact]
	public async Task StatesOfTheWindowInFront_AreWarnings_ThatLeadToThem()
	{
		_Programs.FocusKnown = false;
		var page = await OpenAsync(_Profile);
		await page.ClickAsync("#to-fix");

		Assert.False(page.One("#to-fix").HasClass("bad"));
		Assert.Equal(3, About(page).Length);
		Assert.Contains($"State Game in front | {NotKnown} This state counts as true while the program runs.", About(page));
		Assert.Contains($"State Game away | {NotKnown} This state counts as true while the program doesn't run.", About(page));
		await page.ClickAsync(page.All(".problem").First(static row => row.Text.Contains("counts as true while the program runs", StringComparison.Ordinal)));
		Assert.True(page.One("#tab-states").HasClass("on"));
		Assert.Equal($"{NotKnown} This state counts as true while the program runs.", page.Text(".state-problem"));
		Assert.DoesNotContain("which window", page.Host.Store.Read("wayland"), StringComparison.Ordinal);
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task APcThatKnows_HasNoSuchWarning()
	{
		var page = await OpenAsync(_Profile);
		if (page.Has("#to-fix"))
		{
			await page.ClickAsync("#to-fix");
		}

		Assert.Empty(About(page));
		Assert.False(page.Has("#pf-no-focus"));
	}
}
