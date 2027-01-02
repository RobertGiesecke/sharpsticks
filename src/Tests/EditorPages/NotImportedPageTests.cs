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
		Assert.Equal("3 not imported", page.Text("#not-imported"));
		Assert.False(page.Has("#to-fix"));

		await page.ClickAsync("#not-imported");

		Assert.Equal(3, Lines(page).Length);
		Assert.Contains("Merge, Landing", Lines(page)[0], StringComparison.Ordinal);
		Assert.Contains("Chain, Landing", Lines(page)[1], StringComparison.Ordinal);
		await page.ClickAsync(page.All("#not-imported-list a.problem")[1]);
		await page.UntilAsync(() => page.Has("main [data-route=chain]"));
		// The details of the route are there instead, as with a problem.
		Assert.False(page.Has("#not-imported-list"));
		await page.ClickAsync("#not-imported");
		Assert.True(page.Has("#not-imported-list"));
		await page.ClickAsync("#not-imported");
		Assert.False(page.Has("#not-imported-list"));
	}

	[Fact]
	public async Task EachIsDoneOrRemoved_InOneStep()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#not-imported");

		await page.ClickAsync("#not-imported-done-1");
		await page.UntilAsync(() => page.Text("#not-imported") == "2 not imported");
		Assert.Equal("not-imported-done-1", page.FocusedId);
		await page.ClickAsync("#not-imported-remove-0");
		await page.UntilAsync(() => page.Text("#not-imported") == "1 not imported");
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => page.Text("#not-imported") == "2 not imported");
		await page.ClickAsync("#not-imported-clear");
		await page.UntilAsync(() => !page.Has("#not-imported") && !page.Has("#not-imported-list"));

		await page.UntilAsync(() => page.Host.Edited("old").Origin!.Notes!.Value is [_, { Code: NotImportedEdits.DoneCode }]);
		var stored = page.Host.Edited("old");
		// Of the one that is done, a note stays.
		Assert.Equal(["only a note", "Chain: There is no such thing here."], stored.Origin!.Notes!.Value.Select(static note => note.Text));
		Assert.Empty(NotImported.In(stored));
		Assert.Single(stored.Routes!.Value.OfType<MacroRouteDto>().Single(static route => route.Id == "steps").OnPress!.Value);
	}
}
