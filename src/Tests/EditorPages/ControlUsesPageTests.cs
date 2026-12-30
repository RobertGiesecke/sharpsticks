using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The details of an input or output: what uses it, a route for it, a press without the device, and a zone of a picture that gets the input that is pressed.</summary>
public sealed class ControlUsesPageTests
{
	private static async Task SelectAsync(EditorPage page, string tab, string device, string control)
	{
		await page.ClickAsync($"#tab-{tab}");
		await page.ClickAsync($"[data-device='{device}']");
		await page.ClickAsync($"#controls [data-control='{control}']");
	}

	[Fact]
	public async Task AnInput_HasWhatUsesIt_AndAnUnusedOneGetsARoute()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await SelectAsync(page, "inputs", "Right stick", "Button 6");
		Assert.Equal("Right stick, Button 6", page.Text("#control-uses .axis-title"));
		Assert.Equal("Add route in Main", page.Text("#control-add"));
		Assert.True(page.Has("#route-note"));
		await page.ClickAsync("#control-uses [data-use]");
		Assert.True(page.One("main [data-route=mouse-left]").HasClass("on"));

		await SelectAsync(page, "inputs", "Left stick", "Button 2");
		Assert.Contains("Gimbals", page.Text("#control-uses"), StringComparison.Ordinal);

		await page.ClickAsync("#controls [data-control='Button 9']");
		Assert.Contains("Not used in any mode.", page.Text("#control-uses"), StringComparison.Ordinal);
		await page.ClickAsync("#control-add");
		await page.FillAsync("#picker-text", "Button 20");
		await page.PressAsync("Enter");
		Assert.Single(page.All("#control-uses [data-use]"));
		await page.UntilAsync(() => page.Host.Stored("flight").Routes!.Value.OfType<ButtonRouteDto>().Any(static route => route is { Source: DeviceButtonSourceDto { Device: "left", Button: 9 }, Target: OutputButtonTargetDto { Button: 20 } }));
	}

	[Fact]
	public async Task AnOutput_HasItsRoutes_AndAsksForAnInput()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await SelectAsync(page, "outputs", "vJoy 1", "X");
		Assert.Single(page.All("#control-uses [data-use]"));

		await page.ClickAsync("#control-add");

		Assert.True(page.Has("#pick-list"));
	}

	[Theory]
	[InlineData(" ")]
	[InlineData("Enter")]
	public async Task HoldToTest_PressesWhileTheKeyIsDown_AndEndsWithTheRoute(string key)
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("main [data-route=fire]");
		Assert.Equal("Input and output are released", page.Text("#hold-state"));

		await page.FocusAsync("#hold-test");
		await page.PressAsync(key);
		Assert.Equal(("Input and output are pressed", "true"), (page.Text("#hold-state"), page.One("#hold-test")["aria-pressed"]));
		await page.ReleaseAsync(key);
		Assert.Equal("Input and output are released", page.Text("#hold-state"));

		await page.PressAsync(key);
		await page.ClickAsync("main [data-route=center]");
		Assert.EndsWith("released", page.Text("#hold-state"), StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("button")]
	[InlineData("axis")]
	[InlineData("hat")]
	public async Task AZone_GetsTheInputThatIsPressed_WithoutANameToo(string kind)
	{
		var zone = new PictureZone { Id = "z1", X = 0.5, Y = 0.5, Width = 0.06, Height = 0.06, Button = 1 };
		var host = new EditorHost(Flight with
		{
			Devices = Flight.Devices!.SetItem("right", DevicePictures.With(Flight.Devices["right"], [new() { Id = "p1", File = $"{1:x64}.webp", Name = "Front", Width = 800, Height = 600, Zones = [zone] }])),
		}).With(Connected);
		var listener = new MadeUpListener();
		host.Services = host.Services with { Listener = listener };
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.ClickAsync("#zone-assign");
		await page.UntilAsync(() => page.Has("#picker-listen") && listener.IsListening);

		// The picture is of the right stick, so another device is no answer.
		listener.Press(0, 3);
		var name = kind switch { "button" => "Button 14", "axis" => "X", _ => "Hat 1 up right" };
		switch (kind)
		{
			case "button":
				listener.Press(2, 14);
				break;
			case "axis":
				listener.Move(2, Axis.X, 0.9);
				break;
			default:
				listener.Push(2, 1, HatDirection.UpRight);
				break;
		}

		await page.UntilAsync(() => page.Has("#pick-list .pick-row.on") && page.Text("#picker-listen").Contains("One control reacted.", StringComparison.Ordinal));
		Assert.Contains(name, page.Text("#pick-list .pick-row.on"), StringComparison.Ordinal);
		await page.PressAsync("Enter");

		await page.UntilAsync(() => Assert.Single(DevicePictures.Of(page.Host.Stored("flight").Devices!["right"])[0].Zones) is var stored && kind switch
		{
			"button" => stored.Button == 14,
			"axis" => stored.Axis == Axis.X,
			// A zone is for all of a hat.
			_ => stored.Hat == 1,
		});
	}
}