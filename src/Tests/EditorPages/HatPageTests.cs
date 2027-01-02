using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Hat switches: each direction is an input with its mark, and in the Devices tab the hat is one control.</summary>
public sealed class HatPageTests
{
	private static string Hat(string id, string direction, int button) =>
		$$"""{ "kind": "button", "id": "{{id}}", "layer": "main", "source": { "kind": "hat", "device": "right", "hat": 1, "direction": "{{direction}}" }, "target": { "kind": "outputButton", "output": "vjoy", "button": {{button}} } }""";

	private static ProfileDocument Profile()
	{
		var profile = Change("Hats", more: $"{Hat("hat-up", "up", 5)}, {Hat("hat-diagonal", "upRight", 6)}");
		var right = profile.Devices!["right"];
		return profile with { Devices = profile.Devices.SetItem("right", right with { Identities = right.Identities!.SetItem("windows", right.Identities["windows"] with { HatCount = 1 }) }) };
	}

	private static async Task<EditorPage> InputsAsync(EditorPage page, string device = "Right stick")
	{
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync($"[data-device='{device}']");
		return page;
	}

	private static string[] Hats(EditorPage page) => [..page.All("#controls [data-control]").Select(static row => row["data-control"]!).Where(static control => control.StartsWith("Hat", StringComparison.Ordinal))];
	private static PageElement Row(EditorPage page, string control) => page.One($"#controls [data-control='{control}']");
	private static string? Direction(PageElement row) => row.Find(".live-hat")?["data-direction"];

	[Fact]
	public async Task EachDirection_IsAnInput_AndADiagonalOnceItIsUsed()
	{
		await using var page = await EditorPage.OpenAsync(Profile());
		Assert.Equal(("up", "upRight"), (Direction(page.One("main [data-route=hat-up]")), Direction(page.One("main [data-route=hat-diagonal]"))));
		Assert.Contains("Hat 1 up right", page.Text("main [data-route=hat-diagonal]"), StringComparison.Ordinal);

		await InputsAsync(page);
		Assert.Equal(["Hat 1 up", "Hat 1 up right", "Hat 1 right", "Hat 1 down", "Hat 1 left"], Hats(page));
		Assert.Equal(["up", "upRight", "right", "down", "left"], Hats(page).Select(hat => Direction(Row(page, hat))));
		Assert.StartsWith("Hat", page.All("#controls [data-control]")[^1]["data-control"], StringComparison.Ordinal);
		Assert.Contains("Button 5", Row(page, "Hat 1 up").Text, StringComparison.Ordinal);

		await InputsAsync(page, "Left stick");
		Assert.Empty(Hats(page));
	}

	[Fact]
	public async Task ThePicker_HasAllEight_AndMakesARoute()
	{
		await using var page = await EditorPage.OpenAsync(Profile());
		await page.ClickAsync("#route-add");
		await page.FillAsync("#picker-text", "Hat 1");
		// All of it at once comes first.
		Assert.StartsWith("Hat 1, all directions", page.All("#pick-list .pick-row")[0].Text, StringComparison.Ordinal);
		Assert.Equal(1 + 8, page.All("#pick-list .pick-row").Count(static row => row.Text.StartsWith("Hat 1", StringComparison.Ordinal)));
		await page.FillAsync("#picker-text", "Hat 1 down left");
		await page.PressAsync("Enter");
		await page.FillAsync("#picker-text", "Button 9");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Host.Stored("hats").Routes!.Value.OfType<ButtonRouteDto>().Any(static route => route.Source is HatSourceDto { Hat: 1, Direction: HatDirection.DownLeft }));
		await InputsAsync(page);
		Assert.Contains("Hat 1 down left", Hats(page));
	}

	[Fact]
	public async Task TheNameOfTheHat_IsInItsDirections_AndADirectionCanHaveItsOwn()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Profile()).With(Connected));
		await InputsAsync(page);
		await page.ClickAsync(Row(page, "Hat 1 down"));
		await page.PressAsync("F2");
		await page.FillAsync("#control-name", "Gear down");
		await page.PressAsync("Enter");
		Assert.Contains("Gear down", Row(page, "Hat 1 down").Text, StringComparison.Ordinal);

		await page.ClickAsync("#tab-devices");
		await page.UntilAsync(() => page.Has("#devices-list [data-device='device/right']"));
		await page.ClickAsync("#devices-list [data-device='device/left']");
		Assert.False(page.Has("#device-hats"));
		await page.ClickAsync("#devices-list [data-device='device/right']");
		await page.FillAsync("#hat-name-1", "Trim");
		await page.PressAsync("Enter");
		Assert.Contains("Gear down", page.Text("#device-hats"), StringComparison.Ordinal);

		await InputsAsync(page);
		Assert.Contains("Trim up", Row(page, "Hat 1 up").Text, StringComparison.Ordinal);
		Assert.Contains("Gear down", Row(page, "Hat 1 down").Text, StringComparison.Ordinal);
		await page.ClickAsync("#tab-routes");
		Assert.Contains("Trim up right", page.Text("main [data-route=hat-diagonal]"), StringComparison.Ordinal);
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("Trim left");
		Assert.Contains(page.All("#search-list .row"), static row => row.Text.Contains("Trim left", StringComparison.Ordinal));
	}

	[Fact]
	public async Task TheZoneOfAHat_HasItsMark_WhichTurnsWithIt()
	{
		var profile = Profile();
		var host = new EditorHost(profile with
		{
			Devices = profile.Devices!.SetItem("right", DevicePictures.With(profile.Devices["right"], [new() { Id = "p1", File = $"{1:x64}.webp", Name = "Front", Width = 800, Height = 600, Zones = [new() { Id = "z1", X = 0.5, Y = 0.5, Width = 0.1, Height = 0.1, Hat = 1 }] }])),
		}).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		await using var page = await EditorPage.OpenAsync(host);
		await InputsAsync(page);
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }] && page.Has("[data-zone=z1]"));
		Assert.Equal("Hat 1", page.Text("[data-zone=z1] .pz-name"));
		string? Pushed() => page.One("[data-zone=z1]").Find(".live-hat")?["data-direction"];
		Assert.Null(Pushed());

		run.Push("right", 1, HatDirection.Left);
		await page.UntilAsync(() => Pushed() == "left" && page.One("[data-zone=z1]").Find(".live-hat.lit") is not null);
		run.Push("right", 1, null);
		await page.UntilAsync(() => Pushed() is null);
	}

	/// <summary>A push to a corner is also one to both sides of it.</summary>
	[Fact]
	public async Task APush_LightsItsDirections_AndTurnsTheMarkInDevices()
	{
		var host = new EditorHost(Profile()).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		await using var page = await EditorPage.OpenAsync(host);
		await InputsAsync(page);
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		string[] Lit() => [..Hats(page).Where(hat => Row(page, hat).Find(".live-hat.lit") is not null)];

		run.Push("right", 1, HatDirection.Up);
		await page.UntilAsync(() => Lit() is ["Hat 1 up"]);
		run.Push("right", 1, HatDirection.UpRight);
		await page.UntilAsync(() => Lit() is ["Hat 1 up", "Hat 1 up right", "Hat 1 right"]);
		run.Push("right", 1, null);
		await page.UntilAsync(() => Lit() is []);

		await page.ClickAsync("#tab-devices");
		await page.UntilAsync(() => page.Has("#devices-list [data-device='device/right']"));
		await page.ClickAsync("#devices-list [data-device='device/right']");
		await page.UntilAsync(() => page.Has(".live-hat-now") && page.Text(".live-hat-now") == "at rest");
		run.Push("right", 1, HatDirection.Down);
		await page.UntilAsync(() => page.One(".live-hat-now")["data-pushed"] == "down");
		run.Push("right", 1, null);
		await page.UntilAsync(() => page.One(".live-hat-now")["data-pushed"] is null);
	}
}