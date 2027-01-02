using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Several modes with the same button: one while it is held, some that it goes through with each press. And where the steps of a mode are listed.</summary>
public sealed class SharedButtonPageTests
{
	private static readonly ProfileDocument _Profile = Change("Buttons", """
		"layerControls": [
		  { "kind": "hold", "id": "c1", "source": { "kind": "button", "device": "left", "button": 2 }, "layer": "gimbals", "inverted": true },
		  { "kind": "hold", "id": "c2", "source": { "kind": "button", "device": "left", "button": 11 }, "layer": "gimbals-fine" },
		  { "kind": "cycle", "id": "c3", "source": { "kind": "button", "device": "left", "button": 11 }, "layers": ["main", "landing", "gimbals"] }]
		""");

	private static string[] Ways(EditorPage page) => [..page.All(".mode-active > select").Select(static select => select.Value)];
	private static LayerControlDto[] Stored(EditorPage page) => [..page.Host.Stored("buttons").LayerControls!.Value];

	private static async Task<EditorPage> OpenAsync(string mode)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(_Profile).With(Connected));
		await page.ClickAsync($"[data-mode={mode}]");
		return page;
	}

	[Fact]
	public async Task AMode_CanLeaveThem_AndTheOthersStay()
	{
		await using var page = await OpenAsync("gimbals");
		Assert.Equal(["unless", "cycle"], Ways(page));

		await page.ChooseAsync(".mode-active[data-control=c1] select", "while");
		Assert.Equal("hold", Ways(page)[0]);
		await page.ClickAsync("#undo");
		await page.ChooseAsync(".mode-active[data-control=c3] select", "while");
		Assert.Equal(["unless", "hold"], Ways(page));

		await page.UntilAsync(() => Stored(page).OfType<CycleLayersDto>().Single().Layers is ["main", "landing"]);
	}

	[Fact]
	public async Task AMode_JoinsThoseThatHaveItsButton()
	{
		await using var page = await OpenAsync("gimbals-fine");

		await page.ChooseAsync(".mode-active select", "cycle");

		Assert.Contains("Main, Landing, Gimbals, Gimbals fine", page.One(".mode-active .mode-text")["title"], StringComparison.Ordinal);
		await page.UntilAsync(() => Stored(page).OfType<CycleLayersDto>().Single().Layers is ["main", "landing", "gimbals", "gimbals-fine"]);
	}

	[Fact]
	public async Task ADeletedMode_IsTakenOut_WithoutAProblem()
	{
		await using var page = await OpenAsync("gimbals");

		await page.ClickAsync("#mode-delete");

		Assert.False(page.Has("#to-fix.bad"));
		await page.UntilAsync(() => Stored(page).OfType<CycleLayersDto>().Single().Layers is ["main", "landing"]);
	}

	[Fact]
	public async Task AnOutput_ListsTheStepsOfAMode_AndLeadsThere()
	{
		await using var page = await OpenAsync("main");
		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("#controls [data-control='Button 80']");
		Assert.Contains("Landing", page.Text("aside"), StringComparison.Ordinal);

		await page.ClickAsync(page.All("aside a, aside button").First(static link => link.Text.Contains("Landing", StringComparison.Ordinal) && !link.Text.Contains("gear", StringComparison.Ordinal)));
		Assert.True(page.One("[data-mode=landing]").HasClass("on"));

		await page.PressAsync("Alt+ArrowLeft");
		await page.UntilAsync(() => page.One("#tab-outputs").HasClass("on"));
	}
}