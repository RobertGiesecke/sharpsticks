using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Steps of an axis, zones from one side, an axis that stays where it is, where an output starts, and the measured ends of an axis.</summary>
public sealed class AxisKindsPageTests
{
	private const string Lever = """{ "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" }""";

	private static T Only<T>(EditorPage page, string profile = "flight") where T : RouteDto => Assert.Single(page.Host.Edited(profile).Routes!.Value.OfType<T>());
	private static T? First<T>(EditorPage page, string profile = "flight") where T : RouteDto => page.Host.Edited(profile).Routes!.Value.OfType<T>().FirstOrDefault();

	private static async Task SelectAsync(EditorPage page, string tab, string group, string control)
	{
		await page.ClickAsync($"#tab-{tab}");
		await page.ClickAsync($"[data-device='{group}']");
		await page.ClickAsync($"#controls [data-control='{control}']");
	}

	[Fact]
	public async Task Steps_AskForBothOutputs_AndHaveTheirNumbers()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.PressAsync("Insert");
		await page.GiveAsync("Seesaw");
		await page.PickAsync("Steps…");
		Assert.Equal("What is pressed for each step up?", page.Question());
		await page.GiveAsync("Fire 2");
		Assert.Equal("What is pressed for each step down?", page.Question());
		await page.PickAsync("No output");
		await page.UntilAsync(() => First<StepsRouteDto>(page) is { More: OutputButtonTargetDto { Button: 2 }, Less: null, Every: null });

		await page.EnterAsync("#steps-every", "10");
		await page.UntilAsync(() => First<StepsRouteDto>(page) is { Every: 0.1, Margin: null, PulseMs: null });
		var route = Only<StepsRouteDto>(page);
		Assert.Contains("every 10 %", page.Text($"main [data-route={route.Id}]"), StringComparison.Ordinal);
		Assert.Contains("10 steps", page.Text("#steps-at"), StringComparison.Ordinal);

		// This axis goes from -1 to 1.
		await page.EnterAsync("#steps-margin", "2");
		await page.UntilAsync(() => First<StepsRouteDto>(page) is { Margin: 0.04 });
		await page.EnterAsync("#steps-margin", "");
		await page.UntilAsync(() => First<StepsRouteDto>(page) is { Margin: null });

		await page.ClickAsync("#steps-less");
		await page.AnswerAsync("Center view");
		await page.UntilAsync(() => First<StepsRouteDto>(page) is { Less: OutputButtonTargetDto { Button: 79 } });
		await page.ClickAsync("#steps-less-remove");
		await page.UntilAsync(() => First<StepsRouteDto>(page) is { Less: null });
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => First<StepsRouteDto>(page) is { Less: not null });
	}

	[Fact]
	public async Task AZone_CanCountFromOneSideOnly()
	{
		await using var page = await EditorPage.OpenAsync(Change("Zoned", more: $$"""
			{ "kind": "zones", "id": "zones", "layer": "main", "source": {{Lever}}, "zones": [{ "id": "z1", "min": 0.5, "max": 0.7, "target": { "kind": "outputButton", "output": "vjoy", "button": 9 } }] }
			"""));
		await page.ClickAsync("main [data-route=zones]");
		Assert.False(page.Has("#zone-0-comes"));
		await page.ClickAsync("#zones-advanced");
		await page.ChooseAsync("#zone-0-comes", "below only");
		await page.UntilAsync(() => First<ZonesRouteDto>(page, "zoned") is { Zones: [{ From: ComesFrom.Below }] });
		Assert.Contains("from below", page.Text("main [data-route=zones]"), StringComparison.Ordinal);

		// The other way round, it is the other side.
		await page.ChooseAsync("#zone-0-comes", "both sides");
		await page.UntilAsync(() => First<ZonesRouteDto>(page, "zoned") is { Zones: [{ From: null }] });
	}

	/// <summary>They only say when they press, so their axis isn't gone.</summary>
	[Fact]
	public async Task StepsThatRun_HaveTheirDevice()
	{
		var host = new EditorHost(Change("Stepped", more: $$"""
			{ "kind": "steps", "id": "steps", "layer": "main", "source": {{Lever}}, "more": { "kind": "outputButton", "output": "vjoy", "button": 9 } }
			""")) { IsRunning = true }.With(Connected);
		var run = new LiveRun(host);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=steps]");
		foreach (var isPressed in (bool[])[false, true, false])
		{
			run.Set("steps", LiveRun.Button(isPressed));
			await page.PassAsync(200);
			Assert.DoesNotContain("no device", page.Text("#frame aside"), StringComparison.Ordinal);
		}
	}

	[Fact]
	public async Task TwoInputsWithTheSameName_HaveTheirDevice()
	{
		await using var page = await EditorPage.OpenAsync(Change("Merged", more: """
			{ "kind": "mergedAxis", "id": "both", "layer": "main", "first": { "source": { "kind": "axis", "device": "left", "axis": "x" } }, "second": { "source": { "kind": "axis", "device": "right", "axis": "x" } }, "target": { "output": "vjoy", "axis": "x" } },
			{ "kind": "mergedAxis", "id": "toes", "layer": "main", "first": { "source": { "kind": "axis", "device": "pedals", "axis": "slider1" } }, "second": { "source": { "kind": "axis", "device": "pedals", "axis": "slider2" } }, "target": { "output": "vjoy", "axis": "y" } }
			"""));
		var text = new RouteText(page.Host.Edited("merged"));
		var routes = page.Host.Edited("merged").Routes!.Value;
		var both = text.Line(routes.Single(static route => route.Id == "both")).Input;
		Assert.Equal("Left stick X + Right stick X", both.Name);
		Assert.Equal(["X", "X"], both.Parts.Select(static part => part.Name));
		Assert.Equal(["Left stick X", "Right stick X"], both.PiecesOf(both.Name).Where(static piece => piece.End is not null).Select(piece => both.Name[piece.From..piece.To]));
		Assert.Equal("Left toe + Right toe", text.Line(routes.Single(static route => route.Id == "toes")).Input.Name);
		await page.ClickAsync("main [data-route=both]");
		Assert.Contains("Right stick X", page.Text("#frame aside"), StringComparison.Ordinal);
	}

	/// <summary>A comparison names a button with everything that it has to do, as for the input of a route.</summary>
	[Theory]
	[InlineData("hold")]
	[InlineData("more")]
	[InlineData("less")]
	[InlineData("reset")]
	public void AButton_IsNamedWithHowItIsPressed(string setting)
	{
		const string trigger = """{ "kind": "button", "device": "left", "button": 1 }""";
		const string longer = $$"""{ "kind": "press", "how": "heldFor", "ms": 700, "source": {{trigger}} }""";
		var route = Lines(static button => Change("Words", more: $$"""{ "kind": "button", "id": "one", "layer": "main", "source": {{button}}, "target": { "kind": "outputButton", "output": "vjoy", "button": 9 } }"""));
		var trim = Lines(button => Change("Words", more: AxisRoute("one", "left", "x", "x", more: $$""", "modifier": { "kind": "trim", "{{setting}}": {{button}} }""")));
		Assert.Contains("700 ms", route, StringComparison.Ordinal);
		Assert.Equal(route, trim);
		if (setting != "hold")
		{
			var others = string.Concat(new[] { "more", "less" }.Where(other => other != setting).Select(static other => $$""", "{{other}}": {{trigger}}"""));
			Assert.Equal(route, Lines(button => Change("Words", $$""" "computed": { "m": { "type": "movedAxis", "settings": { "{{setting}}": {{button}}{{others}} } } } """)));
		}

		static string Lines(Func<string, ProfileDocument> with)
		{
			var (before, after) = (with(trigger), with(longer));
			var line = Assert.Single(VersionChanges.Compare(new("words", 1, after), before, after).SelectMany(static item => item.Settings));
			return $"{line.Before} → {line.After}";
		}
	}

	[Theory]
	[InlineData("axis that stays where it is")]
	[InlineData("throttle")]
	[InlineData("relative")]
	public async Task TheSearch_FindsTheAxisThatStays(string words)
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		Assert.Contains("New axis that stays where it is…", await page.ActionsAsync(words));
	}

	[Fact]
	public async Task TheSearch_MakesAnAxisThatStays_AndGoesThere()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.DoAsync("New axis that stays");
		Assert.Equal("What moves the axis?", page.Question());
		await page.PickAsync("Another axis…");
		await page.AnswerAsync("Thumb vertical");
		await page.UntilAsync(() => page.Has("#moved-axis"));
	}

	[Fact]
	public void ATurnedAxis_TurnsTheSideOfItsZones()
	{
		var document = Change("Zoned", more: $$"""
			{ "kind": "zones", "id": "zones", "layer": "main", "source": {{Lever}}, "zones": [{ "id": "z1", "min": 0.5, "max": 0.7, "from": "below", "target": { "kind": "outputButton", "output": "vjoy", "button": 9 } }] }
			""");
		var route = document.Routes!.Value.OfType<ZonesRouteDto>().Single();
		var source = (DeviceAxisSourceDto)route.Source;
		var turned = (ZonesRouteDto)RouteReading.MovePositions(document, route, route with { Source = source with { Invert = true } }, null);
		Assert.Equal((ComesFrom.Above, 0.3, 0.5), (turned.Zones[0].From, turned.Zones[0].Min, turned.Zones[0].Max));
	}

	[Fact]
	public async Task AStateOfAnAxis_CanCountFromOneSideOnly()
	{
		await using var page = await EditorPage.OpenAsync(Change("Zoned", $$""" "computed": { "braking": { "type": "axisZone", "name": "Braking", "settings": { "axis": {{Lever}}, "min": 0.5, "max": 1 } } } """));
		await page.ClickAsync("#tab-states");
		await page.ClickAsync("main .row.ctl");
		await page.ChooseAsync("[id^=custom-computed-][id$=-settings-from]", "above only");
		await page.UntilAsync(() => page.Host.Edited("zoned").Computed!["braking"].Settings["from"]?.ToString() == "above");
		Assert.Contains("from above", page.One("main .row.ctl").Parts, StringComparison.Ordinal);
		Assert.Contains("is inside the zone and came in from above.", page.Text(".state-text"), StringComparison.Ordinal);
		Assert.Equal("Never true: the axis can’t come from above 1.", page.Text("#state-never"));
	}

	[Fact]
	public async Task TwoSticksThatCanBothFly_AreMerged()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.PressAsync("Insert");
		await page.GiveAsync("Left toe");
		await page.PickAsync("Merge with another axis…");
		await page.GiveAsync("Right toe");
		await page.PickAsync("The one farther from its center counts");
		await page.AnswerAsync("Gimbal X");
		await page.UntilAsync(() => First<MergedAxisRouteDto>(page) is { Mode: MergeMode.FartherFromCenter });
	}

	[Fact]
	public async Task AnAxisThatStays_IsMovedByAnotherOne_OrByButtons()
	{
		await using var page = await EditorPage.OpenAsync(Change("Stick", """ "routes": [], "layerControls": [], "layers": [{ "id": "main" }] """, ""));
		// Nobody needs an empty list of computed inputs, so the first one is made where an input is chosen.
		await page.PressAsync("Insert");
		await page.PickAsync("Axis that stays where it is…");
		Assert.Equal("What moves the axis?", page.Question());
		await page.PickAsync("Another axis…");
		await page.GiveAsync("Thumb vertical");
		await page.AnswerAsync("Gimbal X");
		await page.UntilAsync(() => Moved() is { } axis && BuiltInSources.MovedBy(axis) is DeviceAxisSourceDto { Axis: Axis.Ry });
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Computed]");
		await page.ClickAsync("#controls .row.ctl");
		Assert.True(page.Has("#moved-axis"));
		Assert.Contains(page.All("#controls .row.ctl"), static row => row.Parts.Contains("Axis moved by Thumb vertical", StringComparison.Ordinal));

		// Of the whole travel: 25 % of it is half of the way from the center to an end.
		await page.EnterAsync(Field("perSecond"), "25");
		await page.EnterAsync(Field("start"), "-1");
		await page.EnterAsync(Field("max"), "0.5");
		await page.UntilAsync(() => Moved() is { } axis && (MovedAxes.SpeedOf(axis), BuiltInSources.StartOf(axis), MovedAxes.HighestOf(axis)) == (0.5, -1.0, 0.5));
		// Where it starts stays between its ends.
		await page.EnterAsync(Field("min"), "-0.5");
		await page.UntilAsync(() => Moved() is { } axis && BuiltInSources.StartOf(axis) == -0.5);

		await page.ClickAsync("#moved-by-buttons");
		await page.GiveAsync("Trigger");
		await page.AnswerAsync("Hat east");
		await page.UntilAsync(() => Moved() is { } axis && BuiltInSources.MovedBy(axis) is null && BuiltInSources.ButtonOf(axis, "more") is DeviceButtonSourceDto { Button: 1 } && BuiltInSources.ButtonOf(axis, "less") is DeviceButtonSourceDto { Button: 18 });
		Assert.Equal(0.5, MovedAxes.SpeedOf(Moved()!));
		Assert.False(page.Has("#to-fix"));

		ComputedSourceDto? Moved() => page.Host.Edited("stick").Computed?.Values.SingleOrDefault();
		static string Field(string setting) => $"[id^=custom-computed-][id$=-settings-{setting}]";
	}

	[Fact]
	public async Task AnOutput_HasAPlaceAtTheStart()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await SelectAsync(page, "outputs", "vJoy 1", "Z");
		await page.EnterAsync("#at-start", "-1");
		await page.UntilAsync(() => page.Host.Edited("flight").Outputs!["vjoy"].AtStart is { Count: 1 } all && all["z"] == -1.0);
		await page.EnterAsync("#at-start", "");
		await page.UntilAsync(() => page.Host.Edited("flight").Outputs!["vjoy"].AtStart is null);
	}

	[Fact]
	public async Task Measuring_TakesTheEndsAndTheRest_AndThePageStretchesThem()
	{
		var host = new EditorHost(Flight).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		await using var page = await EditorPage.OpenAsync(host);
		await SelectAsync(page, "inputs", "Pedals", "Z");
		await page.UntilAsync(() => page.Has("#measure-pedals-z-start") && !page.One("#measure-pedals-z-start").IsDisabled);
		run.Move("pedals", Axis.Z, 0.02);
		await page.ClickAsync("#measure-pedals-z-start");
		Assert.Contains("Move it all the way to both ends", page.Text("#measure-pedals-z"), StringComparison.Ordinal);
		Assert.True(page.One("#measure-pedals-z-done").IsDisabled);
		Assert.Equal("measure-pedals-z-cancel", page.FocusedId);
		foreach (var place in (double[])[-0.75, 0.75, 0.25])
		{
			run.Move("pedals", Axis.Z, place);
			await page.PassAsync(200);
		}

		await page.UntilAsync(() => page.Text("#measure-pedals-z-now") == "−0.75 to 0.75, now 0.25");
		await page.ClickAsync("#measure-pedals-z-done");
		await page.UntilAsync(() => Ends() == new AxisEndsDto { Min = -0.75, Max = 0.75, Rest = 0.25 });
		Assert.Contains("Measured: −0.75 to 0.75, rests at 0.25", page.Text("#measure-pedals-z"), StringComparison.Ordinal);
		Assert.Equal("measure-pedals-z-start", page.FocusedId);

		// It rests in its center now, and is at its end there.
		await page.UntilAsync(() => page.Text("[data-live-axis=Z] .m") == "0.00");
		run.Move("pedals", Axis.Z, 0.75);
		await page.UntilAsync(() => page.Text("[data-live-axis=Z] .m") == "1.00");

		await page.ClickAsync("#measure-pedals-z-forget");
		await page.UntilAsync(() => Ends() is null && page.Text("[data-live-axis=Z] .m") == "0.75");


		AxisEndsDto? Ends() => AxisMeasuring.Of(page.Host.Edited("flight").Devices!["pedals"], Axis.Z);
	}
}
