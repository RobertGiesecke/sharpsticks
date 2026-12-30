using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Whatever can be pressed or filled in says what it does when it is pointed at.</summary>
public sealed class TooltipsPageTests
{
	/// <summary>The controls without a tooltip. Rows and what has a card say it in another way, and a field for a file is behind its button.</summary>
	private static IEnumerable<string> Silent(EditorPage page) => page.All("#frame button, #frame select, #frame input")
		.Where(static control => control["type"] is not ("hidden" or "file") && !control.Has("hidden") && !Within(control).Any(static element =>
			element.HasClass("row") || element["data-card-of"] is not null || !string.IsNullOrEmpty(element["title"]) || !string.IsNullOrEmpty(element["data-tip"])))
		.Select(static control => $"{control.Tag}#{control["id"]}.{control["class"]} {control.Text}");

	private static IEnumerable<PageElement> Within(PageElement element)
	{
		for (var at = element; at is not null; at = at.Parent)
		{
			yield return at;
		}
	}

	[Theory]
	[InlineData("routes", "main [data-route]", "Main")]
	[InlineData("routes", "main [data-route]", "Landing")]
	[InlineData("inputs", "#controls .row.ctl", "Main")]
	[InlineData("outputs", "#controls .row.ctl", "Main")]
	[InlineData("devices", "#devices-list .row", "Main")]
	public async Task EveryControl_HasATooltip(string tab, string rows, string mode)
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight).With(Connected));
		await page.ClickAsync(page.All("#mode-tree .mode-row").Single(row => row.One(".nm").Text == mode));
		await page.ClickAsync($"#tab-{tab}");
		await page.UntilAsync(() => page.Has(rows));
		var silent = new HashSet<string>(Silent(page));
		var count = page.All(rows).Count;
		Assert.InRange(count, 3, 1000);

		// A list has many rows of the same kind.
		foreach (var index in Enumerable.Range(0, count).Where(index => index < 14 || index == count - 1))
		{
			await page.ClickAsync(page.All(rows)[index]);
			silent.UnionWith(Silent(page));
		}

		Assert.Empty(silent);
	}

	[Theory]
	[InlineData("#tab-profile")]
	[InlineData("#pf-versions-kept")]
	public async Task AndSoHasEachOfTheProfileAndTheSettings(string last)
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight).With(Connected));
		await page.ClickAsync("#tab-profile");
		if (last != "#tab-profile")
		{
			await page.ClickAsync(last);
			await page.UntilAsync(() => page.Has("#settings"));
		}

		Assert.Empty(Silent(page));
	}
}