using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.LibraryPages;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The order of the device tabs. Dragging them needs a browser.</summary>
public sealed class DeviceTabsPageTests
{
	private static string[] Tabs(EditorPage page) => [..page.All("#frame main [draggable=true][data-device]").Select(static tab => tab["data-device"]!)];

	[Fact]
	public async Task TheyAreMovedByKey_ForEveryProfileOfTheLibrary()
	{
		const string Own = """{ "left": {}, "right": {}, "pedals": {} }""";
		await using var page = await OpenAsync(Following(Own), Following(Own, "Training"));
		await page.ClickAsync("#tab-inputs");
		Assert.Equal(["Left stick", "Pedals", "Right stick"], Tabs(page));

		await page.FocusAsync("[data-device='Right stick']");
		await page.PressAsync("Shift+Alt+ArrowLeft");
		await page.PressAsync("Shift+Alt+ArrowLeft");
		Assert.Equal(["Right stick", "Left stick", "Pedals"], Tabs(page));
		await page.UntilAsync(() => page.Host.Library["right"].Ui is not null);
		Assert.All(page.Host.Stored("flight").Devices!.Values, static device => Assert.Null(device.Ui));

		await page.OpenProfileAsync("Training");
		await page.ClickAsync("#tab-inputs");
		Assert.Equal(["Right stick", "Left stick", "Pedals"], Tabs(page));
	}

	[Fact]
	public async Task WithoutALibrary_TheProfileHasTheOrder_AndUndoTakesItBack()
	{
		await using var page = await EditorPage.OpenAsync(EditorProfiles.Flight);
		await page.ClickAsync("#tab-inputs");
		await page.FocusAsync("[data-device=Pedals]");

		await page.PressAsync("Shift+Alt+ArrowLeft");

		Assert.Equal(["Pedals", "Left stick", "Right stick"], Tabs(page));
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!["pedals"].Ui is not null);
		await page.ClickAsync("#undo");
		Assert.Equal(["Left stick", "Pedals", "Right stick"], Tabs(page));
	}
}