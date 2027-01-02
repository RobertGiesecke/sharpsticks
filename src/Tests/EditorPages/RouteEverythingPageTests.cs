using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;
using static SharpSticks.Tests.EditorPages.OutputHatPageTests;

namespace SharpSticks.Tests.EditorPages;

/// <summary>"Route everything…", and "Send it in 3 s" for binding what came of it in a game.</summary>
public sealed class RouteEverythingPageTests
{
	/// <summary>Without the routes of the other modes, so that vJoy has free axes.</summary>
	private static ProfileDocument OnlyMain(string more = "") =>
		Profile(more: more) is var all ? all with { Routes = [..all.Routes!.Value.Where(static route => route.Layer == LayerDto.MainId)] } : all;

	private static ProfileDocument Edited(EditorPage page) => page.Host.Edited("hats");

	/// <summary>What is ticked, with where it goes.</summary>
	private static string[] Lines(EditorPage page, string kind) =>
		[..page.All("#everything-list .ev-line").Where(line => line.Find("input")!["id"]!.StartsWith($"everything-{kind}-", StringComparison.Ordinal) && line.Find("input")!.IsChecked).Select(static line => string.Join(" > ", line.All(".nm").Select(static name => name.Text)))];

	private static async Task<EditorPage> OpenAsync(ProfileDocument profile, DeviceList? devices = null)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(profile).With(devices ?? With(1)));
		await page.ClickAsync("#tab-devices");
		await page.ClickAsync("#devices-list [data-device='device/left']");
		await page.ClickAsync("#device-route-all");
		return page;
	}

	[Fact]
	public async Task TheList_HasWhatIsFree_AndEachLineCanBeTakenOut()
	{
		await using var page = await OpenAsync(OnlyMain(more: Pushed("up", 20, "up")));
		var before = Edited(page).Routes!.Value.Length;

		// Slider 1 and some buttons do something already. X of vJoy is used by the right stick.
		Assert.Equal(["X > Rx", "Y > Ry"], Lines(page, "axis"));
		Assert.Equal(["Hat 1 > Hat 2"], Lines(page, "hat"));
		var buttons = Lines(page, "button");
		Assert.DoesNotContain(buttons, static line => line.Contains("Button 20 ", StringComparison.Ordinal));
		Assert.Contains("Button 3 > Button 3", buttons);
		Assert.Contains("2 hats instead of 1", page.Text("#everything-counts"), StringComparison.Ordinal);
		Assert.Contains("“POVs” to 2 or more", page.Text("#everything-lacks"), StringComparison.Ordinal);

		Assert.Equal((null, true), (page.One("#everything-all")["aria-checked"], page.One("#everything-all").IsChecked));
		await page.ClickAsync("#everything-hat-1");
		await page.ClickAsync("#everything-button-3");
		Assert.Equal(("mixed", "true", false), (page.One("#everything-all")["aria-checked"], page.One("#everything-all")["data-mixed"], page.One("#everything-all").IsChecked));
		Assert.False(page.Has("#everything-lacks"));
		Assert.Equal($"Add {buttons.Length + 1} routes", page.Text("#everything-yes"));
		await page.ClickAsync("#everything-yes");
		Assert.False(page.Has("#everything-dialog"));
		await page.UntilAsync(() => Edited(page).Routes!.Value.Length == before + buttons.Length + 1);
		Assert.Equal(1, Edited(page).Outputs!["vjoy"].HatCount);
		Assert.DoesNotContain(Edited(page).Routes!.Value.OfType<ButtonRouteDto>(), static route => route.Source is HatSourceDto or DeviceButtonSourceDto { Device: "left", Button: 3 });

		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Edited(page).Routes!.Value.Length == before);
	}

	[Fact]
	public async Task All_TakesEverythingOut_AndEscapeChangesNothing()
	{
		await using var page = await OpenAsync(Profile());
		Assert.Equal("No free axis left · X is used in Main", page.One("#everything-list .ev-line .ev-why").Text);
		await page.ClickAsync("#everything-all");
		Assert.True(page.One("#everything-yes").IsDisabled);
		Assert.Equal("nothing is chosen", page.One("#everything-yes")["data-why"]);
		await page.ClickAsync("#everything-hat-1");
		Assert.Equal("Add 4 routes", page.Text("#everything-yes"));
		await page.FocusAsync("#everything-yes");
		await page.PressAsync("Escape");
		Assert.False(page.Has("#everything-dialog"));
		Assert.Equal("device-route-all", page.FocusedId);
	}

	[Fact]
	public async Task AHat_IsLeftAlone_AndSaysSo_IfOneOfItsDirectionsDoesSomething()
	{
		await using var page = await OpenAsync(Profile(more: """{ "kind": "button", "id": "own", "layer": "main", "source": { "kind": "hat", "device": "left", "hat": 1, "direction": "left" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 40 } }"""));
		Assert.Empty(Lines(page, "hat"));
		Assert.True(page.One("#everything-hat-1").IsDisabled);
		Assert.Equal("Hat 1 · left already has a use in Main", page.One("#everything-list .ev-whole").Text);
	}

	[Fact]
	public async Task Outputs_HaveItToo_AndTheSearch()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(OnlyMain()).With(With(1)));
		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync("[data-device='vJoy 1']");
		await page.ClickAsync("#outputs-route-all");
		Assert.Contains("vJoy 1", page.Text("#everything-output"), StringComparison.Ordinal);
		await page.ChooseAsync("#everything-device", "Pedals");
		Assert.Equal(["Left toe, Slider 1 > Rx", "Right toe, Slider 2 > Slider 2"], Lines(page, "axis"));
		await page.ClickAsync("#everything-no");
	}

	// ---- Send it in 3 s -------------------------------------------------------------------------------

	private static async Task<(EditorPage Page, List<string> Said)> OpenToSendAsync(bool isRunning)
	{
		var host = new EditorHost(Profile(more: Pushed("up", 20, "up"))) { IsRunning = isRunning }.With(With(1));
		_ = new LiveRun(host);
		var said = new List<string>();
		host.Instead = (request, ask) =>
		{
			if (request["type"]!.ToString() == "output.send")
			{
				said.Add(request["send"]?.ToJsonString() ?? "end");
			}

			return ask();
		};
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-outputs");
		await page.ClickAsync(page.All("#controls .row.ctl").First(static row => row.Text.Contains("Hat 1 up", StringComparison.Ordinal)));
		await page.UntilAsync(() => page.Has("#output-send"));
		return (page, said);
	}

	[Fact]
	public async Task SendIt_CountsDown_Sends_AndSaysSo()
	{
		var (page, said) = await OpenToSendAsync(isRunning: true);
		await using var _1 = page;
		await page.UntilAsync(() => !page.One("#output-send").IsDisabled);
		await page.ClickAsync("#output-send");
		await page.UntilAsync(() => said.Count == 1);
		Assert.Equal("""{"output":"vjoy","hat":1,"direction":"Up","times":1}""", said[0]);
		Assert.Equal("In 3 s. Go to the game now.", page.Text("#output-send-state"));
		Assert.Equal("Cancel", page.Text("#output-send"));
		Assert.True(page.One("#output-send-thrice").IsDisabled);
		await page.PassAsync(1000);
		Assert.StartsWith("In 2 s.", page.Text("#output-send-state"), StringComparison.Ordinal);
		await page.PassAsync(1000);
		await page.PassAsync(1000);
		Assert.Equal("It is being sent.", page.Text("#output-send-state"));
		await page.PassAsync(1000);
		Assert.Equal("Sent.", page.Text("#output-send-state"));
		Assert.Equal("Send it in 3 s", page.Text("#output-send"));

		await page.ClickAsync("#output-send-thrice");
		await page.ClickAsync("#output-send");
		await page.UntilAsync(() => said.Count == 2);
		Assert.Contains("\"times\":3", said[1], StringComparison.Ordinal);
		await page.ClickAsync("#output-send");
		await page.UntilAsync(() => said.Count == 3);
		Assert.Equal("end", said[2]);
		await page.PassAsync(1000);
		Assert.Equal("To bind it in a game.", page.Text("#output-send-state"));
	}

	[Fact]
	public async Task SendIt_NeedsTheProfileToRun()
	{
		var (page, _) = await OpenToSendAsync(isRunning: false);
		await using var _1 = page;
		Assert.True(page.One("#output-send").IsDisabled);
		Assert.Equal("Start the profile to send it.", page.Text("#output-send-state"));
	}
}
