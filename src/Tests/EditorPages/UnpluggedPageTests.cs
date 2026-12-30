using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;
using static SharpSticks.Tests.EditorPages.Plugs;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Devices are pulled out and plugged in while the page is open: the notices, and where else the page says it.</summary>
public sealed class UnpluggedPageTests
{
	private const string Lost = ".toast.bad[data-about='devices/lost']";
	private const string Waits = "Right stick is not connected.";

	private static readonly ProfileDocument _Profile = Change("Plugs", more: AxisRoute("blend", "right", "rx", "ry", more: """
		, "modifier": { "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.2 }, "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1" } }] }
		"""));

	private static async Task<(EditorPage Page, Plugs Plugs)> OpenAsync()
	{
		var plugs = new Plugs(Left, Right, Pedals);
		var host = new EditorHost(_Profile);
		host.Services = host.Services with { Devices = plugs };
		var page = await EditorPage.OpenAsync(host);
		// The page has seen all of them. Until then nothing counts as pulled out.
		await page.ClickAsync("#tab-devices");
		await page.UntilAsync(() => page.One("#devices-list [data-device='device/right']").Text.Contains("Connected", StringComparison.Ordinal));
		await page.ClickAsync("#tab-routes");
		Assert.False(page.Has(".toast"));
		Assert.Empty(Waiting(page));
		return (page, plugs);
	}

	private static string[] Waiting(EditorPage page) =>
		[..page.All("main [data-route]").Where(static row => row.All(".rt-note").Any(static note => note.Text.Contains("no device", StringComparison.Ordinal))).Select(static row => row["data-route"]!)];

	private static string Toast(EditorPage page, string toast) => page.Has(toast) ? page.Text($"{toast} .toast-text") : string.Empty;
	private static string About(string kind, string alias) => $".toast.{kind}[data-about='device/{alias}']";
	private static Task PressInAsync(EditorPage page, string toast, string button) => page.ClickAsync(page.All($"{toast} button").Single(found => found.Text == button));
	private static bool IsOn(EditorPage page, string selector) => page.One(selector).HasClass("on");

	[Fact]
	public async Task ADeviceThatIsPulledOut_IsANoticeThatStays_AndItsRoutesSayIt()
	{
		var (page, plugs) = await OpenAsync();
		await using var closes = page;

		plugs.Set(Left, Pedals);
		await page.UntilAsync(() => page.Has(Lost));

		var waiting = Waiting(page);
		Assert.Equal(9, waiting.Length);
		Assert.Equal("Right stick disconnected. 9 routes wait for it.", Toast(page, Lost));
		Assert.Equal("Its buttons are released and its axes are in neutral. The other devices keep working.", page.One($"{Lost} .toast-text")["title"]);
		Assert.All(page.All(".rt-note.bad").Where(static note => note.Text.Contains("no device", StringComparison.Ordinal)), static note => Assert.Contains(Waits, note["title"], StringComparison.Ordinal));
		await page.PassAsync(20000);
		Assert.True(page.Has(Lost));

		await page.ClickAsync("main [data-route=roll]");
		Assert.Equal(Waits, page.Text("#route-waits span"));
		await page.ClickAsync("#show-device");
		Assert.True(IsOn(page, "#tab-devices"));
		Assert.True(IsOn(page, "#devices-list [data-device='device/right']"));
		Assert.Contains("Not found", page.Text("#devices-list [data-device='device/right']"), StringComparison.Ordinal);
		await page.ClickAsync("#tab-routes");
		await PressInAsync(page, Lost, "Show device");
		Assert.True(IsOn(page, "#tab-devices"));

		// Its action is in the search too.
		Assert.Contains("Show the device that was disconnected", await page.ActionsAsync("show the device that"));
	}

	[Fact]
	public async Task ItsInputs_StayInTheList_WithTheReason()
	{
		var (page, plugs) = await OpenAsync();
		await using var closes = page;
		plugs.Set(Left, Pedals);
		await page.UntilAsync(() => page.Has(Lost));

		await page.ClickAsync("#tab-inputs");
		Assert.Equal("bad", page.One(".ctl-devices [data-device='Right stick']")["data-state"]);
		Assert.Contains("Not found", page.One(".ctl-devices [data-device='Right stick']")["title"], StringComparison.Ordinal);
		Assert.Null(page.One(".ctl-devices [data-device='Left stick']")["data-state"]);
		await page.ClickAsync(".ctl-devices [data-device='Right stick']");
		Assert.Equal($"{Waits} Its controls are listed as the profile has them.", page.Text("#controls-waits span"));
		Assert.NotEmpty(page.All("#controls .row.ctl"));
		Assert.All(page.All("#controls .row.ctl"), static row => Assert.True(row.HasClass("gone")));

		await page.ClickAsync(".ctl-devices [data-device='Left stick']");
		Assert.False(page.Has("#controls-waits"));
		Assert.False(page.Has("#controls .row.ctl.gone"));
		await page.ClickAsync(".ctl-devices [data-device='Right stick']");
		await page.ClickAsync("#controls-show-device");
		Assert.True(IsOn(page, "#tab-devices"));
	}

	[Fact]
	public async Task ADeviceThatIsBack_IsSaidForAMoment_InPlaceOfTheOtherNotice()
	{
		var (page, plugs) = await OpenAsync();
		await using var closes = page;
		plugs.Set(Left, Pedals);
		await page.UntilAsync(() => page.Has(Lost));

		plugs.Set(Left, Pedals, Right);
		await page.UntilAsync(() => page.Has(About("done", "right")));

		Assert.Equal("Right stick reconnected. Its 9 routes work again.", Toast(page, About("done", "right")));
		Assert.False(page.Has(Lost));
		await page.UntilAsync(() => Waiting(page).Length == 0);
		await page.UntilAsync(() => !page.Has(".toast"));
	}

	[Fact]
	public async Task SeveralDevices_ShareOneNotice()
	{
		var (page, plugs) = await OpenAsync();
		await using var closes = page;

		plugs.Set(Left, Pedals);
		await page.UntilAsync(() => page.Has(Lost));
		plugs.Set(Left);
		await page.UntilAsync(() => Toast(page, Lost).StartsWith("Right stick and Pedals disconnected.", StringComparison.Ordinal));
		Assert.EndsWith("routes wait for them.", Toast(page, Lost), StringComparison.Ordinal);
		Assert.Single(page.All(".toast.bad"));
		Assert.Contains(page.All($"{Lost} button"), static button => button.Text == "Show devices");

		plugs.Set(Left, Pedals);
		await page.UntilAsync(() => Toast(page, Lost).StartsWith("Right stick disconnected.", StringComparison.Ordinal));
		Assert.True(page.Has(About("done", "pedals")));

		Assert.Equal(("Dismiss", "Hide this message."), (page.One($"{Lost} .q")["aria-label"], page.One($"{Lost} .q")["title"]));
		await page.ClickAsync($"{Lost} .q");
		Assert.False(page.Has(Lost));
	}

	[Fact]
	public async Task WithoutTheDeviceOfItsLever_ARouteGoesOn()
	{
		var (page, plugs) = await OpenAsync();
		await using var closes = page;

		plugs.Set(Right, Pedals);
		await page.UntilAsync(() => page.Has(Lost));

		await page.ClickAsync("main [data-route=blend]");
		Assert.Equal("Left stick is not connected. It has the lever, so until it is back this route works as if the lever were let go.", page.Text("#route-waits span"));
		Assert.DoesNotContain("blend", Waiting(page));
	}

	[Fact]
	public async Task TwoOfTheSameModel_AreAskedAbout()
	{
		var (page, plugs) = await OpenAsync();
		await using var closes = page;
		var ask = About("ask", "left");
		plugs.Set(Right, Pedals);
		await page.UntilAsync(() => page.Has(Lost));

		plugs.Set(Right, Pedals, Twin(Left, 7), Twin(Left, 8));
		await page.UntilAsync(() => page.Has(ask));
		Assert.Equal("Two identical devices could be Left stick. Its routes wait until you choose.", Toast(page, ask));
		await page.PassAsync(20000);
		Assert.True(page.Has(ask));
		await page.ClickAsync("main [data-route=zoom]");
		Assert.StartsWith("Left stick matches two devices.", page.Text("#route-waits span"), StringComparison.Ordinal);

		await PressInAsync(page, ask, "Choose");
		Assert.True(IsOn(page, "#tab-devices"));
		await page.UntilAsync(() => page.Has("#devices-picker"));
		Assert.Equal("Which device is “Left stick”?", page.One("#devices-picker-text")["placeholder"]);
		await page.ClickAsync($"#devices-picker [data-choice*='{Twin(Left, 8).InstanceGuid}']");

		await page.UntilAsync(() => page.Has(About("done", "left")));
		Assert.Equal("Left stick is Left now. Its routes work again.", Toast(page, About("done", "left")));
		Assert.False(page.Has(ask));
	}
}