using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Where the page opens: at the place in its address, or where the user was last. For the way back see <see cref="HistoryPageTests"/>.</summary>
public sealed class PlacesPageTests
{
	private static EditorHost Host() => new EditorHost(Flight, Change("Zulu")).With(Connected);

	private static string Place(EditorPage page) => $"{page.Text("#profile")} | {page.All("button[id^=tab-].on").First().Text} | {(page.Has("#control-selected") ? page.One("#control-selected")["data-control"] : null)}";

	[Fact]
	public async Task ANewWindow_OpensWhereTheUserWasLast()
	{
		var host = Host();
		await using var page = await EditorPage.OpenAsync(host);
		await page.OpenProfileAsync("Zulu");
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(".ctl-devices [data-device='Left stick']");
		await page.ClickAsync("#controls [data-control='Y']");
		await page.PassAsync(3000);
		// A link that somebody copies has no key to the app.
		Assert.DoesNotContain(EditorHost.Token, page.Address, StringComparison.Ordinal);

		await using var next = await EditorPage.OpenAsync(host);
		await next.UntilAsync(() => Place(next) == "Zulu | Inputs | Y");
	}

	[Fact]
	public async Task TheAddress_LeadsAnotherWindowToTheSamePlace()
	{
		var host = Host();
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(".ctl-devices [data-device='Right stick']");
		await page.ClickAsync("#controls [data-control='Z']");
		await page.PassAsync(2000);
		var there = Place(page);
		var address = page.Address[(page.Address.IndexOf('#', StringComparison.Ordinal) + 1)..];
		await page.OpenProfileAsync("Zulu");

		await using var other = await EditorPage.OpenAsync(host, address);

		await other.UntilAsync(() => Place(other) == there);
		await other.ReloadAsync();
		await other.UntilAsync(() => Place(other) == there);
	}

	[Theory]
	[InlineData("profile=zulu", "Zulu | Routes | ", null)]
	[InlineData("profile=flight&tab=inputs&group=device/nope&origin=Z", null, "What that link leads to isn’t there anymore. This is the nearest place.")]
	[InlineData("profile=nope", null, "The profile of that link isn’t there anymore.")]
	public async Task AnAddress_LeadsToItsPlace_OrSaysThatItIsGone(string address, string? place, string? notice)
	{
		await using var page = await EditorPage.OpenAsync(Host());

		await page.FollowAsync(address);

		await page.UntilAsync(() => place is null ? page.Has(".toast") : Place(page) == place);
		Assert.Equal(notice, page.Has(".toast") ? page.Text(".toast .toast-text") : null);
	}
}
