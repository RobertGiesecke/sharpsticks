using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A key is called the same everywhere: in its route, in the Inputs list, and on its card.</summary>
public sealed class KeyNamesPageTests
{
	[Fact]
	public async Task AKey_HasOneName()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Change("Keys", more: $"{Key("f9", "F9", 40)}, {Key("five", "D5", 41)}")));
		Assert.Contains("F9 key", page.Text("main [data-route=f9]"), StringComparison.Ordinal);
		Assert.Contains("5 key", page.Text("main [data-route=five]"), StringComparison.Ordinal);
		Assert.DoesNotContain("D5", page.Text("main [data-route=five]"), StringComparison.Ordinal);

		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Keyboard]");
		var row = page.All("#controls [data-control]").Single(static row => row.Text.Contains("F9", StringComparison.Ordinal));
		Assert.Contains("F9 key", row.Text, StringComparison.Ordinal);
		Assert.Contains("Not named", row.Text, StringComparison.Ordinal);

		var card = await page.CardAsync($"#controls [data-control='{row["data-control"]}'] .carded");
		Assert.StartsWith("F9 key", card, StringComparison.Ordinal);
		Assert.Equal(2, card.Split("F9 key").Length);

		static string Key(string id, string key, int button) =>
			$$"""{ "kind": "button", "id": "{{id}}", "layer": "main", "source": { "kind": "key", "key": "{{key}}" }, "target": { "kind": "outputButton", "output": "vjoy", "button": {{button}} } }""";
	}
}