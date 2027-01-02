using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What an importer couldn't take over: a list beside the one of the problems.</summary>
public sealed class NotImportedPageTests
{
	private static readonly ProfileDocument _Profile = EditorProfiles.Change("Old",
		"""
		"origin": { "program": "Other program", "script": "old.setup", "notes": [{ "code": "merge", "name": "Merge", "text": "Two axes can’t do that.", "layer": "landing" }, { "code": "x", "text": "only a note" }] }
		""",
		"""
		{ "kind": "unsupported", "id": "chain", "layer": "landing", "description": "Chain", "reason": "chain", "why": "There is no such thing here.", "button": { "kind": "button", "device": "left", "button": 7 } },
		{ "kind": "macro", "id": "steps", "layer": "main", "source": { "kind": "button", "device": "left", "button": 8 }, "onPress": [{ "kind": "unsupported", "description": "Pause", "reason": "pause", "why": "Nothing does that." }, { "kind": "wait", "durationMs": 5 }] }
		""");

	private static string[] Lines(EditorPage page) => [..page.All("#not-imported-list .problem-place").Select(static line => line.Text)];

	private static async Task<EditorPage> OpenAsync()
	{
		var page = await EditorPage.OpenAsync(_Profile);
		await page.UntilAsync(() => page.Has("#not-imported"));
		return page;
	}

	[Fact]
	public async Task TheyAreNoProblems_AndHaveAListOfTheirOwn()
	{
		await using var page = await OpenAsync();
		Assert.Equal("4 not imported", page.Text("#not-imported"));
		Assert.False(page.Has("#to-fix"));

		await page.ClickAsync("#not-imported");

		Assert.Equal("These parts of old.setup couldn’t be imported. Everything else works without them.", page.Text("#not-imported-note"));
		Assert.Equal(4, Lines(page).Length);
		Assert.Contains("Merge, Landing", Lines(page)[0], StringComparison.Ordinal);
		// What has no place is in it too.
		Assert.Contains("only a note, Whole profile", Lines(page)[1], StringComparison.Ordinal);
		Assert.Contains("Chain, Landing", Lines(page)[2], StringComparison.Ordinal);
		await page.ClickAsync(page.All("#not-imported-list a.problem")[2]);
		await page.UntilAsync(() => page.Has("main [data-route=chain]"));
		// The details of the route are there instead, as with a problem.
		Assert.False(page.Has("#not-imported-list"));
		await page.ClickAsync("#not-imported");
		Assert.True(page.Has("#not-imported-list"));
		await page.ClickAsync("#not-imported");
		Assert.False(page.Has("#not-imported-list"));
	}

	[Fact]
	public async Task EachIsDone_InOneStep_AndNothingIsLeftOfIt()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#not-imported");

		await page.ClickAsync("#not-imported-done-1");
		await page.UntilAsync(() => page.Text("#not-imported") == "3 not imported");
		Assert.Equal("not-imported-done-1", page.FocusedId);
		await page.ClickAsync("#not-imported-done-0");
		await page.UntilAsync(() => page.Text("#not-imported") == "2 not imported");
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => page.Text("#not-imported") == "3 not imported");
		await page.ClickAsync("#not-imported-clear");
		await page.UntilAsync(() => !page.Has("#not-imported") && !page.Has("#not-imported-list"));

		await page.UntilAsync(() => page.Host.Edited("old").Origin!.Notes.OrEmpty().IsEmpty);
		var stored = page.Host.Edited("old");
		Assert.Empty(NotImported.In(stored));
		Assert.Single(stored.Routes!.Value.OfType<MacroRouteDto>().Single(static route => route.Id == "steps").OnPress!.Value);
	}

	[Fact]
	public async Task TheSameReasonManyTimes_IsThereOnce_AndEachIsDoneByItself()
	{
		var notes = string.Join(", ", Enumerable.Range(1, 5).Select(static number => $$"""{ "code": "x", "name": "Condition {{number}}", "text": "Nothing here looks at that." }"""));
		await using var page = await EditorPage.OpenAsync(EditorProfiles.Change("Old", $$""" "origin": { "program": "Other program", "script": "old.setup", "notes": [{ "code": "x", "name": "Merge", "text": "Not like that." }, {{notes}}] } """));
		await page.UntilAsync(() => page.Has("#not-imported"));
		await page.ClickAsync("#not-imported");

		Assert.Equal("Nothing here looks at that.", Assert.Single(page.All("#not-imported-list .note-text")).Text);
		Assert.Equal(["Merge, Whole profile", "Condition 1, Whole profile", "Condition 2, Whole profile", "Condition 3, Whole profile"], Lines(page));
		Assert.Equal("and 2 more", page.Text("#not-imported-list .problem-more"));

		// The next one moves up, also from those that are not shown, and has the focus.
		await page.ClickAsync("#not-imported-done-3");
		await page.UntilAsync(() => page.Text("#not-imported") == "5 not imported");
		Assert.Equal("Condition 4, Whole profile", Lines(page)[^1]);
		Assert.Equal("not-imported-done-3", page.FocusedId);

		await page.ClickAsync("#not-imported-list .problem-more button");
		Assert.Equal(5, Lines(page).Length);
		await page.ClickAsync("#not-imported-done-4");
		await page.UntilAsync(() => page.Text("#not-imported") == "4 not imported");
		Assert.Equal("not-imported-done-3", page.FocusedId);
		Assert.Equal(["Condition 1", "Condition 2", "Condition 4"], Lines(page)[1..].Select(static line => line.Split(",")[0]));
		Assert.False(page.Has("#not-imported-list .problem-more"));
	}

	[Fact]
	public async Task TheSummary_LeadsToTheList()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has("#import-summary"));
		Assert.EndsWith(", 4 not imported.", page.Text("#import-counts"), StringComparison.Ordinal);
		Assert.DoesNotContain("0 ", page.Text("#import-counts"), StringComparison.Ordinal);
		Assert.False(page.Has("#import-notes"));

		await page.ClickAsync("#import-left");

		Assert.True(page.Has("#not-imported-list"));
	}
}
