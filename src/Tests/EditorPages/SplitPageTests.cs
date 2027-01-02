using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>An axis split into two halves: how it is found and made, its details, its row, and what is live in it.</summary>
public sealed class SplitPageTests
{
	// The Y axis of the left stick and the outputs Gimbal X and Gimbal Y are free in Main.
	private static string SplitRoute(string more = "", string lower = """ "target": { "output": "vjoy", "axis": "rx" } """, string upper = """ "target": { "output": "vjoy", "axis": "ry" } """) =>
		$$"""{ "kind": "split", "id": "split", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "y" }, "lower": { {{lower}} }, "upper": { {{upper}} }{{more}} }""";

	private static ProfileDocument WithSplit(string more = "", string? lower = null) => Change("Halves", more: lower is null ? SplitRoute(more) : SplitRoute(more, lower));

	private static async Task<EditorPage> OpenAsync(ProfileDocument profile)
	{
		var page = await EditorPage.OpenAsync(profile);
		await page.ClickAsync("main [data-route=split]");
		return page;
	}

	private static async Task<(EditorPage Page, LiveRun Run)> OpenLiveAsync(ProfileDocument profile)
	{
		var host = new EditorHost(profile) { IsRunning = true };
		var run = new LiveRun(host);
		var page = await EditorPage.OpenAsync(host);
		await page.UntilAsync(() => run.Asked.Count > 0 && page.Has("#live-mode"));
		await page.ClickAsync("main [data-route=split]");
		return (page, run);
	}

	private static T[] Stored<T>(EditorPage page, string profile = "flight") where T : RouteDto => [..page.Host.Stored(profile).Routes!.Value.OfType<T>()];
	private static Task StoredAsync(EditorPage page, Func<SplitAxisRouteDto, bool> isRight) => page.UntilAsync(() => page.Host.Edited("halves").Routes!.Value.OfType<SplitAxisRouteDto>().ToArray() is [var split] && isRight(split));
	private static string Value(EditorPage page, string half) => page.Text($"#stages [data-part={half}]");

	private static async Task AskAsync(EditorPage page, string input)
	{
		await page.PressAsync("Insert");
		await page.GiveAsync(input);
	}

	private static string[] Group(EditorPage page) =>
		[..page.All("#pick-list .pick-row .nm").Select(static name => name.Text).Where(static text => text is "Zones" or "Merge with another axis…" or "Split into two halves…" or "Fine axis…" or "Absolute from relative…")];

	[Fact]
	public async Task AnAxis_OffersTheRoutesWithMoreEnds_BelowTheFreeOutputs()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await AskAsync(page, "Brake lever");
		Assert.Equal(["Merge with another axis…", "Split into two halves…", "Zones", "Fine axis…", "Absolute from relative…"], Group(page));
		Assert.Contains("More than one input or output", page.One("#pick-list").Parts, StringComparison.Ordinal);
		await page.PressAsync("Escape");

		// A button has none of them.
		await AskAsync(page, "Trigger");
		Assert.Empty(Group(page));
	}

	[Fact]
	public async Task TheSplit_AsksForBothOutputs_AndIsOneRow()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await AskAsync(page, "Seesaw");
		await page.PickAsync("Split into two halves…");
		Assert.Equal("Which output gets the lower half?", page.Question());
		await page.GiveAsync("Gimbal X");
		Assert.Equal("Which output gets the upper half?", page.Question());
		Assert.DoesNotContain(await page.OfferedAsync("Gimbal X"), static row => row.StartsWith("Gimbal X", StringComparison.Ordinal));
		await page.AnswerAsync("Gimbal Y");

		await page.UntilAsync(() => Stored<SplitAxisRouteDto>(page) is [{ Lower.Target.Axis: Axis.Rx, Upper.Target.Axis: Axis.Ry, SplitAt: null, Gap: null, Travel: null }]);
		var row = page.Text($"main [data-route={Stored<SplitAxisRouteDto>(page)[0].Id}]");
		Assert.Contains("Seesaw", row, StringComparison.Ordinal);
		Assert.Contains("Gimbal X / Gimbal Y", row, StringComparison.Ordinal);
		Assert.DoesNotContain("+1", row, StringComparison.Ordinal);
		Assert.Equal("Split", page.One("#route-kind").Value);
	}

	[Fact]
	public async Task OneHalf_CanBeWithoutAnOutput_ButNotBoth()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await AskAsync(page, "Seesaw");
		await page.PickAsync("Split into two halves…");
		await page.PickAsync("No output");
		Assert.Equal("Which output gets the upper half?", page.Question());
		Assert.DoesNotContain(page.All("#pick-list .pick-row .nm"), static name => name.Text == "No output");
		await page.AnswerAsync("Gimbal Y");
		await page.UntilAsync(() => Stored<SplitAxisRouteDto>(page) is [{ Lower.Target: null, Upper.Target.Axis: Axis.Ry }]);
		Assert.Contains("No output for the lower half", page.Text($"main [data-route={Stored<SplitAxisRouteDto>(page)[0].Id}]"), StringComparison.Ordinal);

		// It gets one later.
		await page.ClickAsync("#origin-out");
		Assert.Equal("Choose the output of the lower half", page.Question());
		await page.AnswerAsync("Gimbal X");
		await page.UntilAsync(() => Stored<SplitAxisRouteDto>(page) is [{ Lower.Target.Axis: Axis.Rx }]);
		await page.ClickAsync("#origin-out2");
		await page.PickAsync("No output");
		await page.UntilAsync(() => Stored<SplitAxisRouteDto>(page) is [{ Upper.Target: null }]);
	}

	[Fact]
	public async Task AButtonForAHalf_IsAZone()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await AskAsync(page, "Seesaw");
		await page.PickAsync("Split into two halves…");
		await page.GiveAsync("Gimbal X");
		await page.OfferedAsync("button");
		await page.PickAsync("Zones instead");
		Assert.False(page.Has("#picker"));
		await page.UntilAsync(() => Stored<SplitAxisRouteDto>(page) is [{ Lower.Target.Axis: Axis.Rx, Upper.Target: null }] && Stored<ZonesRouteDto>(page) is [{ Zones: [{ Min: 0.5, Max: 1.0, Target: null }] }]);
		// Both were one step.
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Stored<SplitAxisRouteDto>(page) is [] && Stored<ZonesRouteDto>(page) is []);
	}

	[Theory]
	[InlineData("One goes left, the other right", null, AxisMode.Unsigned, -1.0)]
	[InlineData("The one that is pushed further counts", MergeMode.Max, null, null)]
	[InlineData("Both add up", null, null, null)]
	public async Task AMerge_AsksWhatShouldComeOut_AndSetsIt(string answer, MergeMode? combine, AxisMode? range, double? scale)
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await AskAsync(page, "Left toe");
		await page.PickAsync("Merge with another axis…");
		Assert.Equal("Merge with which axis?", page.Question());
		await page.GiveAsync("Right toe");
		Assert.Equal("What should come out?", page.Question());
		await page.PickAsync(answer);
		Assert.Equal("Choose the output of both", page.Question());
		await page.AnswerAsync("Gimbal X");

		await page.UntilAsync(() => Stored<MergedAxisRouteDto>(page) is
			[{ Target.Axis: Axis.Rx, First: { Source: DeviceAxisSourceDto { Axis: Axis.Slider1 } } first, Second: { Source: DeviceAxisSourceDto { Axis: Axis.Slider2 } second, Scale: null } } merged]
			&& merged.Mode == combine && first.Scale == scale && ((DeviceAxisSourceDto)first.Source).Mode == range && second.Mode == range);
		Assert.Equal(scale is not null, page.Has("#merge-swap"));
		// Nobody pushes anything. The bars begin where the output rests, so those of two brakes are empty.
		var bars = page.All("#merge-inputs .live-bar i").Select(static bar => bar["style"]).ToArray();
		Assert.Equal(3, bars.Length);
		if (combine is MergeMode.Max)
		{
			Assert.All(bars, static bar => Assert.Equal(LiveBar.OfAxis(-1.0, -1.0), bar));
		}
		else if (range is not null)
		{
			Assert.All(bars, static bar => Assert.Equal(LiveBar.OfAxis(0.0, 0.0), bar));
		}

		if (scale is not null)
		{
			await page.ClickAsync("#merge-swap");
			await page.UntilAsync(() => Stored<MergedAxisRouteDto>(page) is [{ First.Scale: null, Second.Scale: -1.0 }]);
		}
	}

	[Fact]
	public async Task AMerge_ShowsBothInputs_AndWhatComesOut()
	{
		var host = new EditorHost(Change("Pedals", more: """{ "kind": "mergedAxis", "id": "split", "layer": "main", "first": { "source": { "kind": "axis", "device": "pedals", "axis": "slider1", "mode": "unsigned" }, "scale": -1 }, "second": { "source": { "kind": "axis", "device": "pedals", "axis": "slider2", "mode": "unsigned" } }, "target": { "output": "vjoy", "axis": "rx" } }""")) { IsRunning = true };
		var run = new LiveRun(host);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=split]");
		await page.UntilAsync(() => run.Asked.Count > 0 && run.Asked[^1].Controls);

		run.Set("split", LiveRun.Axis(-0.5) with { Normalized = 0.25, Scaled = -0.25, Modified = -0.25, Output = 0.5 });
		run.Move("pedals", Axis.Slider2, 0.5);
		await page.UntilAsync(() => (page.Text("#merge-first"), page.Text("#merge-second"), page.Text("#merge-result")) is ("−0.250", "0.750", "0.500"));
		Assert.Equal(3, page.All("#merge-inputs .live-bar i").Count);
	}

	[Theory]
	[InlineData("Merge with another axis…", "Merge with which axis?")]
	[InlineData("Split into two halves…", "Which output gets the lower half?")]
	public async Task ARightClick_AndTheSearch_StartThemToo(string entry, string question)
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device=Pedals]");
		var line = page.All("main .row").First(static row => row.Text.Contains("Left toe", StringComparison.Ordinal));
		Assert.Contains(entry, await page.MenuAsync(line));
		await page.ChooseInMenuAsync(entry);
		Assert.Equal(question, page.Question());
		await page.PressAsync("Escape");

		await page.DoAsync(entry);
		Assert.Equal(question, page.Question());
	}

	[Fact]
	public async Task TheSearch_BeginsWithSplittingTheAxis()
	{
		await using var page = await EditorPage.OpenAsync(WithSplit());
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Left stick']");
		await page.ClickAsync(page.All("main .row").First(static row => row.Text.Contains("Gimbal X / Gimbal Y", StringComparison.Ordinal)));
		await page.PressAsync("Ctrl+k");
		await page.FillAsync("#search-text", "split");

		Assert.StartsWith("Split into two halves…", page.All("#search-list .row")[0].Text, StringComparison.Ordinal);
		Assert.Contains(page.All("#search-list .row"), static row => row.Text.StartsWith("Take the position now as the split", StringComparison.Ordinal));
	}

	[Fact]
	public async Task TheDetails_ShowBothHalves_AndTheirSettings()
	{
		await using var page = await OpenAsync(WithSplit());
		Assert.Equal(["Input", "Lower half", "Upper half"], page.All(".names label").Select(static label => label.Text));
		Assert.True(page.Has("#split-path-lower") && page.Has("#split-path-upper"));
		Assert.False(page.Has("#split-gap"));
		// In the middle both are at their lower end.
		Assert.Equal(("−1.000", "−1.000"), (Value(page, "lower"), Value(page, "upper")));

		await page.EnterAsync("#s-split", "-0.2");
		await page.EnterAsync("#s-gap", "0.1");
		Assert.True(page.Has("#split-gap"));
		await page.ChooseAsync("#s-travel", "From its center");
		Assert.Equal(("0.000", "0.091"), (Value(page, "lower"), Value(page, "upper")));
		await page.ClickAsync("#s-invert-lower");
		await StoredAsync(page, static split => split is { SplitAt: -0.2, Gap: 0.1, Travel: SplitTravel.FromCenter, Lower.Invert: true, Upper.Invert: null });

		await page.ClickAsync("#s-take");
		await StoredAsync(page, static split => split.SplitAt is null);
		await page.ClickAsync("#undo");
		await StoredAsync(page, static split => split.SplitAt == -0.2);
	}

	[Fact]
	public async Task EachHalf_HasItsOwnModifier()
	{
		await using var page = await OpenAsync(WithSplit());
		await page.EnterAsync("#p-max-upper", "0.5");
		await page.ChooseAsync("#stage-select-lower", "Smoothing");
		await StoredAsync(page, static split => split is { Lower.Modifier: SmoothingDto, Upper.Modifier: CurveDto { Max: 0.5 } });
	}

	[Fact]
	public async Task TheLivePoint_IsOnTheLineOfItsHalf()
	{
		var (page, run) = await OpenLiveAsync(WithSplit());
		await using var _ = page;
		run.Set("split", LiveRun.Axis(-0.5), 0.0, -1.0);
		await page.UntilAsync(() => page.Has("#dot[data-part=lower]") && (Value(page, "lower"), Value(page, "upper")) == ("0.000", "−1.000"));
		run.Set("split", LiveRun.Axis(0.75), -1.0, 0.5);
		await page.UntilAsync(() => page.Has("#dot[data-part=upper]") && (Value(page, "lower"), Value(page, "upper")) == ("−1.000", "0.500"));

		// Where it is now becomes the split.
		await page.ClickAsync("#s-take");
		await StoredAsync(page, static split => split.SplitAt == 0.75);
	}

	[Fact]
	public async Task TheKind_AsksForTheUpperHalf_AndGoesBack()
	{
		await using var page = await EditorPage.OpenAsync(Change("Halves"));
		await page.ClickAsync("main [data-route=seesaw]");
		await page.ChooseAsync("#route-kind", "Split into two halves");
		Assert.Equal("Which output gets the upper half?", page.Question());
		await page.AnswerAsync("Gimbal X");
		await StoredAsync(page, static split => split is { Lower.Target.Axis: Axis.Slider1, Upper.Target.Axis: Axis.Rx });
		await page.ChooseAsync("#route-kind", "Axis");
		await page.UntilAsync(() => Stored<AxisRouteDto>(page, "halves").Any(static route => route is { Id: "seesaw", Target.Axis: Axis.Slider1 }));
	}
}
