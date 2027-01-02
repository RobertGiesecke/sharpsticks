using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What works differently than in the program that a profile was imported from: with the result of the import, and with its version.</summary>
public sealed class WorksDifferentlyPageTests
{
	private const string Notes = """{ "code": "merge", "name": "Merge", "text": "Two axes can’t do that.", "layer": "landing" }""";

	private const string Differences =
		"""
		{ "text": "It is slower here.", "route": "steps" }, { "text": "It starts later.", "layer": "landing" }, { "text": "It has more buttons.", "output": "vjoy" },
		{ "text": "It rests elsewhere.", "device": "left" }, { "text": "It is another program." }, { "text": "It is gone.", "route": "gone" }
		""";

	private static ProfileDocument Profile(string notes = "") => EditorProfiles.Change("Old",
		$$""" "origin": { "program": "Other program", "script": "old.setup", "notes": [{{notes}}], "differences": [{{Differences}}] } """,
		"""{ "kind": "macro", "id": "steps", "layer": "main", "source": { "kind": "button", "device": "left", "button": 8 }, "onPress": [{ "kind": "wait", "durationMs": 5 }] }""");

	private static async Task<EditorPage> OpenAsync(EditorHost host)
	{
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has("#import-summary"));
		return page;
	}

	private static string[] Lines(EditorPage page) => [..page.All("#works-differently .problem-why").Select(static line => line.Text)];

	[Fact]
	public async Task TheResultOfAnImport_HasThem_AndCountsNoneOfThem()
	{
		await using var page = await OpenAsync(new(Profile()));

		Assert.Equal(["It is slower here.", "It starts later.", "It has more buttons.", "It rests elsewhere.", "It is another program.", "It is gone."], Lines(page));
		// The one that is gone has no place.
		Assert.Equal(5, page.All("#works-differently .problem-place").Count);
		Assert.Equal(["Landing", "Whole profile"], page.All("#works-differently .problem-place").Select(static line => line.Text).Where(static text => text is "Landing" or "Whole profile"));
		Assert.Equal(4, page.All("#works-differently a[href]").Count);
		Assert.False(page.Has("#not-imported"));
		Assert.False(page.Has("#to-fix"));
		Assert.DoesNotContain("not imported", page.Text("#import-counts"), StringComparison.Ordinal);

		await page.ClickAsync(page.All("#works-differently a.problem")[0]);
		await page.UntilAsync(() => page.Has("main [data-route=steps]"));
	}

	[Fact]
	public async Task TheyAreBelowWhatWasNotImported()
	{
		await using var page = await OpenAsync(new(Profile(Notes)));
		Assert.Equal("1 not imported", page.Text("#not-imported"));
		Assert.Equal(6, Lines(page).Length);

		await page.ClickAsync("#import-left");

		Assert.Single(page.All("#not-imported-list .problem-line"));
		Assert.Equal(6, Lines(page).Length);
		await page.ClickAsync(page.All("#works-differently a.problem")[3]);
		await page.UntilAsync(() => !page.Has("#works-differently") && page.Text("main").Contains("Output devices in this profile", StringComparison.Ordinal));
	}

	[Fact]
	public async Task TheVersionOfTheImport_HasThemLater_AndNoOtherOne()
	{
		var host = new EditorHost(Profile()).WithVersion("20260101-120000-000", Profile());
		host.Store.KeepImport("old", BranchList.MainId, ProfileJson.Write(Profile() with { Name = "As imported" }), "old.setup", "Imported from old.setup");
		await using var page = await OpenAsync(host);
		await page.ClickAsync("#import-done");
		Assert.False(page.Has("#works-differently"));

		await page.UntilAsync(() => page.All("#pf-versions .pf-version").Any(static line => line.Text.Contains("Imported from", StringComparison.Ordinal)));
		await page.ClickAsync(page.All("#pf-versions .pf-version").Single(static line => line.Text.Contains("Imported from", StringComparison.Ordinal)));
		await page.UntilAsync(() => page.Has("#works-differently"));
		Assert.Equal(6, Lines(page).Length);

		await page.ClickAsync(page.All("#pf-versions .pf-version")[^1]);
		await page.UntilAsync(() => page.Has("#pf-back") && !page.Has("#works-differently"));
	}

	[Fact]
	public async Task OneOnAnotherBranch_HasThemToo()
	{
		const string first = "20260101-120000-000";
		var host = new EditorHost(Profile() with { Origin = null }).WithVersion(first, Profile() with { Origin = null });
		var branch = host.Store.CreateBranch("old", StoredVersion.Parse(first)!, "From old.setup");
		host.Store.KeepImport("old", branch, ProfileJson.Write(Profile()), "old.setup", "Imported again");
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.All("#pf-versions .pf-version").Any(static line => line.Text.Contains("Imported again", StringComparison.Ordinal)));

		await page.ClickAsync(page.All("#pf-versions .pf-version").Single(static line => line.Text.Contains("Imported again", StringComparison.Ordinal)));

		await page.UntilAsync(() => page.Has("#branch-details") && page.Has("#works-differently"));
		Assert.Equal(6, Lines(page).Length);
	}
}
