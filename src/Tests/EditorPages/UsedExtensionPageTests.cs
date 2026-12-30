using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>An extension that is still used can't be removed, and its details say by what. And its ways to the settings.</summary>
public sealed class UsedExtensionPageTests
{
	private const string Kinds = """{ "type": "contoso.smooth", "category": "modifier", "package": "Contoso.Smooth", "properties": [] }""";

	private const string Extensions =
		"""
		"sources": [{ "package": "Mine.Extensions" }],
		"packages": [{ "package": "Mine.Extensions", "version": "1.0.0-debug.3" }, { "package": "Contoso.Smooth", "version": "2.1.0" }]
		""";

	private static async Task<EditorPage> OpenAsync(string extension)
	{
		var profile = Change("Used", """ "packages": [{ "id": "Mine.Extensions", "version": "1.0.0-debug.3", "follow": true }, { "id": "Contoso.Smooth", "version": "2.1.0" }] """,
			AxisRoute("smooth", "left", "x", "slider2", more: """, "modifier": { "kind": "custom", "type": "contoso.smooth", "package": "Contoso.Smooth", "values": {} }"""));
		var page = await EditorPage.OpenAsync(new EditorHost(Kinds, Extensions, [profile]));
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has($"[data-extension='{extension}']"));
		await page.ClickAsync($"[data-extension='{extension}']");
		await page.UntilAsync(() => page.Has("#extension-details"));
		return page;
	}

	[Fact]
	public async Task ItSaysSoOnce_AndTheRouteIsALink()
	{
		await using var page = await OpenAsync("Contoso.Smooth");

		await page.ClickAsync("#ext-remove");

		await page.UntilAsync(() => page.Has("#ext-failure"));
		Assert.Equal("Contoso.Smooth is still used by 1 route.", page.Text("#ext-failure"));
		Assert.False(page.Has("#ext-error") || page.Has("#ext-failure a"));
		Assert.Equal(2, page.Host.Stored("used").Packages!.Value.Length);

		await page.ClickAsync("#ext-uses a.ext-use");
		await page.UntilAsync(() => page.One("#tab-routes").HasClass("on") && page.One("main [data-route=smooth]").HasClass("on"));
	}

	[Theory]
	[InlineData("#ext-folders", "settings-folders-title")]
	[InlineData("#ext-open-with", "settings-code-title")]
	public async Task ItsLinks_LeadToTheirSection(string link, string title)
	{
		await using var page = await OpenAsync("Mine.Extensions");

		await page.ClickAsync(link);

		await page.UntilAsync(() => page.Has($"#{title}[data-arrived]"));
	}
}