using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What the search doesn't find can be made with the typed name.</summary>
public sealed class SearchNewPageTests
{
	private static async Task SearchAsync(EditorPage page, string text)
	{
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync(text);
	}

	private static Task ChooseAsync(EditorPage page, string start) =>
		page.ClickAsync(page.All("#search-list .row").First(row => row.Text.StartsWith(start, StringComparison.Ordinal)));

	[Fact]
	public async Task AllKinds_AreOffered()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight).With(Connected));
		await SearchAsync(page, "Zebra");

		var rows = page.All("#search-list .row").Select(static row => row.Text).ToArray();

		Assert.All(["New output “Zebra”", "New input “Zebra”", "New mode “Zebra”", "New profile “Zebra”", "New route"],
			start => Assert.Contains(rows, row => row.StartsWith(start, StringComparison.Ordinal)));
	}

	[Theory]
	[InlineData("input", "inputs", "Which control is “Zebra”?")]
	[InlineData("output", "outputs", "Where should “Zebra” go?")]
	public async Task AnInputAndAnOutput_AskWhichControlItIs_AndGetTheName(string kind, string tab, string question)
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight).With(Connected));
		await SearchAsync(page, "Zebra");
		await ChooseAsync(page, $"New {kind} “Zebra”");
		Assert.StartsWith(question, page.One("#picker")["aria-label"], StringComparison.Ordinal);

		await page.ClickAsync(page.All("#pick-list .pick-row").First());

		Assert.True(page.One($"#tab-{tab}").HasClass("on"));
		Assert.Equal("Zebra", page.One("#axis-name").Value);
		await page.ClickAsync("#undo");
		Assert.False(page.Has("#axis-name") && page.One("#axis-name").Value == "Zebra");
	}

	[Fact]
	public async Task AMode_ARoute_AndAProfile()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight).With(Connected));
		await SearchAsync(page, "Zebra");
		await ChooseAsync(page, "New mode");
		await page.UntilAsync(() => page.Host.Stored("flight").Layers!.Value.Any(static mode => mode.Name == "Zebra"));

		await SearchAsync(page, "qqq");
		await ChooseAsync(page, "New route");
		Assert.Contains("New route", page.One("#picker")["aria-label"], StringComparison.Ordinal);
		await page.PressAsync("Escape");

		await SearchAsync(page, "Fresh one");
		await ChooseAsync(page, "New profile");
		await page.UntilAsync(() => page.Text("#profile") == "Fresh one");
	}
}