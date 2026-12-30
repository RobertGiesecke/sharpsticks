using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The inputs of the devices while the profile doesn't run: the lists, their marks, Follow, and the axes in the Devices tab.</summary>
public sealed class LiveControlsPageTests
{
	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(string tab = "inputs", string device = "[data-device='Left stick']")
	{
		var host = new EditorHost(Flight).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync($"#tab-{tab}");
		await page.ClickAsync(device);
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		return (page, run);
	}

	private static PageElement Row(EditorPage page, string control) => page.One($"#controls [data-control='{control}']");
	private static bool IsLit(EditorPage page, string control) => Row(page, control).Find(".live-dot.lit") is not null;
	private static string? Selected(EditorPage page) => page.All("#control-selected").SingleOrDefault()?["data-control"];
	private static string Device(EditorPage page) => page.One(".ctl-devices .b.on")["data-device"]!;
	private static string[] Moved(EditorPage page) => [..page.All("#controls .row.ctl").Where(static row => row.Find(".live-moved") is not null).Select(static row => row["data-control"]!)];

	[Fact]
	public async Task OnlyTheLists_AskForWhatAllControlsDo()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		Assert.Equal("Not running · inputs live", page.Text("#run-state"));
		Assert.All(page.All("#controls .row.ctl"), static row => Assert.NotNull(row.Find(row["data-control"]!.StartsWith("Button", StringComparison.Ordinal) ? ".live-dot" : ".live-bar")));

		await page.ClickAsync("#tab-routes");
		await page.UntilAsync(() => run.Asked is [.., { Controls: false }]);

		// The mode whose buttons are held right now.
		run.Enter("gimbals");
		await page.UntilAsync(() => page.One("[data-mode=gimbals] .m").HasClass("live"));
		Assert.Equal("hold", page.Text("[data-mode=gimbals] .m"));
	}

	[Theory]
	[InlineData(11, "switches a mode")]
	[InlineData(30, "does nothing")]
	public async Task AButton_LightsUp_AndIsMarkedUntilAnotherMoves(int button, string what)
	{
		Assert.NotEmpty(what);
		var (page, run) = await OpenAsync();
		await using var _ = page;

		run.Press("left", button);
		await page.UntilAsync(() => IsLit(page, $"Button {button}") && Moved(page) is [var moved] && moved == $"Button {button}");
		run.Press("left", button, false);
		await page.PassAsync(1000);
		Assert.False(IsLit(page, $"Button {button}"));
		Assert.Equal([$"Button {button}"], Moved(page));

		run.Move("left", Axis.X, 0.5);
		await page.UntilAsync(() => Moved(page) is ["X"]);
		run.Press("right", 2);
		await page.UntilAsync(() => page.One(".ctl-devices [data-device='Right stick']").Find(".live-moved") is not null);
		Assert.Empty(Moved(page));
	}

	/// <summary>What comes for an old question is ignored, and what is held comes with the answer to the new one.</summary>
	[Fact]
	public async Task AButtonThatIsHeld_IsLit_AfterEachNewQuestion()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		run.Press("left", 30);
		await page.UntilAsync(() => IsLit(page, "Button 30"));

		await page.ClickAsync("#tab-routes");
		await page.UntilAsync(() => run.Asked is [.., { Controls: false }]);
		run.Press("left", 11);
		run.PressLate("left", 12);
		await page.ClickAsync("#tab-inputs");
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }] && IsLit(page, "Button 30") && IsLit(page, "Button 11"));

		run.PressLate("left", 30, false);
		await page.PassAsync(1000);
		Assert.True(IsLit(page, "Button 30"));
		Assert.False(IsLit(page, "Button 12"));
	}

	/// <summary>A mouse has no position: its line shows how fast it moves, and each notch of the wheel for a moment.</summary>
	[Fact]
	public async Task TheMouse_IsShownWhileItMoves_AndEachNotchOfTheWheel()
	{
		var host = new EditorHost(Change("Mouse", more:
			"""{ "kind": "axis", "id": "wheel", "layer": "main", "source": { "kind": "mouseAxis", "axis": "wheel" }, "target": { "output": "vjoy", "axis": "slider2" } }""")).With(Connected);
		var run = new LiveRun(host) { IsWatch = true, MouseAxes = [MouseAxis.X, MouseAxis.Wheel] };
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Mouse']");
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		string? Bar(string axis) => Row(page, axis).One(".live-bar i")["style"];
		var rest = Bar("Scroll");
		Assert.Contains("scaleX(0)", rest, StringComparison.Ordinal);

		for (var notch = 1; notch <= 3; notch++)
		{
			run.MoveMouse(MouseAxis.Wheel, notch * 120);
			await page.UntilAsync(() => Bar("Scroll") != rest);
			Assert.Equal(rest, Bar("Move X"));
			await page.UntilAsync(() => Bar("Scroll") == rest);
		}

		run.MoveMouse(MouseAxis.X, 20);
		await page.UntilAsync(() => Bar("Move X") != rest);
		await page.UntilAsync(() => Bar("Move X") == rest);
	}

	/// <summary>A press can be over before the next picture.</summary>
	[Fact]
	public async Task AShortPress_IsShownForAMoment()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		for (var round = 0; round < 3; round++)
		{
			run.Press("left", 30);
			run.Press("left", 30, false);
			await page.UntilAsync(() => IsLit(page, "Button 30"));
			await page.PassAsync(100);
			Assert.True(IsLit(page, "Button 30"));
			await page.PassAsync(200);
			Assert.False(IsLit(page, "Button 30"));
		}

		await page.ClickAsync("#tab-routes");
		await page.UntilAsync(() => run.Asked is [.., { Controls: false }]);
		run.Set("fire", LiveRun.Button(false));
		await page.PassAsync(500);
		run.Set("fire", LiveRun.Button(true));
		run.Set("fire", LiveRun.Button(false));
		await page.UntilAsync(() => page.Has("main [data-route=fire] .live-dot.lit"));
		await page.PassAsync(300);
		Assert.False(page.Has("main [data-route=fire] .live-dot.lit"));
	}

	[Fact]
	public async Task Follow_SelectsWhatMoves_WhateverIsFiltered_ButNotWhileANameIsTyped()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		var before = Selected(page);
		run.Press("left", 30);
		await page.UntilAsync(() => Moved(page) is ["Button 30"]);
		Assert.Equal(before, Selected(page));

		await page.ClickAsync("#controls-follow");
		Assert.Equal("true", page.One("#controls-follow")["aria-pressed"]);
		run.Move("right", Axis.Z, 0.5);
		await page.UntilAsync(() => (Device(page), Selected(page)) == ("Right stick", "Z"));

		await page.ClickAsync("[data-scope=Mode]");
		await page.FocusAsync("#controls");
		await page.TypeAsync("zzz");
		Assert.Empty(page.All("#controls .row.ctl"));
		run.Press("right", 31);
		await page.UntilAsync(() => Selected(page) == "Button 31");

		await page.FocusAsync("#controls");
		await page.PressAsync("F2");
		Assert.True(page.Has("#control-name"));
		run.Press("left", 3);
		await page.PassAsync(500);
		Assert.True(page.Has("#control-name"));
		Assert.Equal(("Right stick", "Button 31"), (Device(page), Selected(page)));
	}

	[Fact]
	public async Task ADeviceThatCanNotBeRead_HasNothingLit()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		run.Press("left", 1);
		run.Move("left", Axis.X, 0.5);
		await page.UntilAsync(() => IsLit(page, "Button 1") && Row(page, "X").Find(".live-bar i") is not null);

		run.Unplug("left");

		await page.PassAsync(500);
		await page.UntilAsync(() => page.All("#controls .live-dot.lit").Count == 0 && Row(page, "X").Find(".live-bar i") is null && Moved(page) is []);
	}

	[Fact]
	public async Task TheDevicesTab_ShowsWhereAnAxisIs_WhatItsRangeMakesOfThat_AndHowFarItWent()
	{
		var (page, run) = await OpenAsync("devices", "#devices-list [data-device='device/left']");
		await using var _ = page;
		string Numbers(string axis) => string.Join(' ', page.All($"[data-live-axis={axis}] > .m").Select(static number => number.Text));
		string? Bar(string axis) => page.One($"[data-live-axis={axis}] .live-bar").Find("i")?["style"];
		string[] Marks(string axis) => [..page.All($"[data-live-axis={axis}] .live-mark").Select(static mark => mark["style"]!)];

		run.Move("left", Axis.X, -0.5);
		await page.UntilAsync(() => Numbers("X") == "−0.50 −0.50" && Bar("X") == LiveBar.OfAxis(-0.5, 0.0));
		run.Move("left", Axis.X, 0.8);
		await page.UntilAsync(() => Marks("X") is ["left: 25%", "left: 90%"]);
		await page.ClickAsync("#travel-reset");
		await page.UntilAsync(() => Marks("X") is ["left: 90%", "left: 90%"]);

		run.Move("left", Axis.Slider1, -0.5);
		await page.ChooseAsync("[data-axis=Slider1] [data-rest=range]", "Unsigned, 0 to 1");
		await page.UntilAsync(() => Numbers("Slider1") == "−0.50 0.25" && Bar("Slider1") == LiveBar.OfAxis(-0.5, -1.0));
		await page.ChooseAsync("[data-axis=Slider1] [data-rest=at]", "High end");
		await page.UntilAsync(() => Numbers("Slider1") == "−0.50 0.75" && Bar("Slider1") == LiveBar.OfAxis(-0.5, 1.0));
		await page.ChooseAsync("[data-axis=Slider1] [data-rest=range]", "Signed, −1 to 1");
		await page.UntilAsync(() => Numbers("Slider1") == "−0.50 −0.50" && Bar("Slider1") == LiveBar.OfAxis(-0.5, 0.0));

		run.Press("left", 1);
		run.Press("left", 7);
		await page.UntilAsync(() => page.Text("#device-pressed").EndsWith("Button 7", StringComparison.Ordinal) && page.Text("#device-pressed").StartsWith("Pressed: Button 1", StringComparison.Ordinal));
		run.Press("left", 1, false);
		run.Press("left", 7, false);
		await page.PassAsync(500);
		Assert.Equal("Pressed: none", page.Text("#device-pressed"));

		run.Move("right", Axis.X, 0.9);
		await page.UntilAsync(() => page.All("#devices-list .row").Where(static row => row.Find(".live-moved") is not null).Select(static row => row["data-device"]).SequenceEqual(["device/right"]));

		run.Unplug("left");
		await page.UntilAsync(() => Numbers("X") == "– –" && Marks("X") is []);
	}

	[Fact]
	public async Task TheDetailsOfAnAxis_ShowItToo()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		await page.ClickAsync("#controls [data-control=X]");

		run.Move("left", Axis.X, 0.4);

		await page.UntilAsync(() => page.All("aside [data-live-axis] > .m") is [{ Text: "0.40" }, _]);
	}
}
