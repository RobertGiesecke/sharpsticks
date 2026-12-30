using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Which mode wins when the buttons of two are held.</summary>
public sealed class ModeOrderPageTests
{
	/// <summary>Landing is held too, so all three can be held at once.</summary>
	private static Task<EditorPage> OpenAsync() => EditorPage.OpenAsync(Change("Order", """
		"layerControls": [
		  { "kind": "hold", "id": "hold-gimbals", "source": { "kind": "button", "device": "left", "button": 2 }, "layer": "gimbals" },
		  { "kind": "hold", "id": "hold-fine", "source": { "kind": "button", "device": "left", "button": 20 }, "layer": "gimbals-fine" },
		  { "kind": "hold", "id": "hold-landing", "source": { "kind": "button", "device": "left", "button": 11 }, "layer": "landing" }
		]
		"""));

	private static string[] Lines(EditorPage page) => [..page.All(".mode-wins > span").Select(static line => line.Text)];
	private static string[] Order(EditorPage page) => [..page.Host.Stored("order").LayerControls!.Value.Select(static control => control.Id)];

	private static async Task<string[]> LinesAsync(EditorPage page, string mode)
	{
		await page.ClickAsync($"[data-mode={mode}]");
		return Lines(page);
	}

	[Theory]
	[InlineData("main")]
	[InlineData("landing")]
	[InlineData("gimbals-fine")]
	public async Task AModeThatIsSwitched_AndAChildOverItsParent_NeedNoLine(string mode)
	{
		await using var page = await EditorPage.OpenAsync(Flight);

		Assert.Empty(await LinesAsync(page, mode));
	}

	[Fact]
	public async Task Swap_LetsTheOtherOneWin()
	{
		await using var page = await OpenAsync();
		Assert.Equal(["If Gimbals is held too, Landing wins.", "If Gimbals fine is held too, Landing wins."], await LinesAsync(page, "landing"));
		Assert.Equal(["If Landing is held too, Landing wins."], await LinesAsync(page, "gimbals"));

		await page.ClickAsync(".mode-wins button");
		Assert.Equal(["If Landing is held too, Gimbals wins."], Lines(page));
		// The child goes along, so that it still wins over its parent.
		await page.UntilAsync(() => Order(page) is ["hold-landing", "hold-gimbals", "hold-fine"]);
		Assert.Equal(["If Landing is held too, Gimbals fine wins."], await LinesAsync(page, "gimbals-fine"));
		await page.ClickAsync("#undo");
		Assert.Equal(["If Landing is held too, Landing wins."], await LinesAsync(page, "gimbals"));

		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("Let Gimbals win over Landing");
		await page.PressAsync("Enter");
		Assert.Equal(["If Landing is held too, Gimbals wins."], Lines(page));
		Assert.Equal(["main", "gimbals", "gimbals-fine", "landing"], page.All("#mode-tree [data-mode]").Select(static row => row["data-mode"]));
	}

	/// <summary>Moving the child before Landing would let its parent win over it. So Landing moves behind both, and the parent's line says so too.</summary>
	[Fact]
	public async Task AChild_NeverLosesToItsParent()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("[data-mode=gimbals]");
		await page.ClickAsync(".mode-wins button");

		await page.ClickAsync("[data-mode=gimbals-fine]");
		await page.ClickAsync(".mode-wins button");

		Assert.Equal(["If Landing is held too, Landing wins."], Lines(page));
		await page.UntilAsync(() => Order(page) is ["hold-gimbals", "hold-fine", "hold-landing"]);
		Assert.Equal(["If Landing is held too, Landing wins."], await LinesAsync(page, "gimbals"));
	}
}