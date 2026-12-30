using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The tooltip of the page, when something opens over what it belongs to.</summary>
public sealed class TipPageTests
{
	private static async Task<EditorPage> OpenAsync()
	{
		var page = await EditorPage.OpenAsync(Change("Blend", more: AxisRoute("blend", "pedals", "slider1", "ry", more:
			""", "modifier": { "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.5 }, "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" } }] }""")));
		await page.ClickAsync("main [data-route=blend]");
		await page.HoverAsync("#lever-text");
		await page.PassAsync(500);
		Assert.EndsWith("Drag to preview the blend.", page.Text("#tip"), StringComparison.Ordinal);
		return page;
	}

	[Fact]
	public async Task AList_ClosesIt_AndItStaysAway()
	{
		await using var page = await OpenAsync();
		await page.HoverAsync("#blend-lever");
		await page.ClickAsync("#blend-lever");
		Assert.True(page.Has("#picker"));
		Assert.False(page.Has("#tip"));

		// The list is inside the element with the tooltip, as far as the page's tree goes.
		Assert.NotNull(page.One("#picker-back").Closest(".lever"));
		foreach (var under in (string[])["#picker-back", "#picker-text"])
		{
			await page.HoverAsync(under);
			await page.PassAsync(500);
			Assert.DoesNotContain("the blend", page.Has("#tip") ? page.Text("#tip") : string.Empty, StringComparison.Ordinal);
		}
	}

	[Fact]
	public async Task ADialog_ThatTakesTheFocus_ClosesIt()
	{
		await using var page = await OpenAsync();
		await page.PressAsync("Ctrl+k");
		Assert.True(page.Has("#search-window"));
		Assert.False(page.Has("#tip"));
	}
}
