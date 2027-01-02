using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The kind of an axis route: a plain one, one of two axes, a fine axis, or one that moves another axis up and down.</summary>
public sealed class RouteKindsPageTests
{
	// The modes have no route of their own to one of its outputs. A mode that takes only one of two away is an error.
	private static readonly ProfileDocument _Profile = Change("Kinds",
		$$"""
		"routes": [
		  { "kind": "axis", "id": "roll", "layer": "main", "source": { "kind": "axis", "device": "right", "axis": "x" }, "target": { "output": "vjoy", "axis": "x" }, "modifier": { "kind": "ref", "curve": "stick" } },
		  {{AxisRoute("landing-brake", "left", "slider1", "slider2", "landing")}}
		]
		""");

	private static async Task<EditorPage> OpenAsync()
	{
		var page = await EditorPage.OpenAsync(_Profile);
		await page.ClickAsync("main [data-route=roll]");
		return page;
	}

	private static T? Stored<T>(EditorPage page) where T : RouteDto => page.Host.Stored("kinds").Routes!.Value.Single(static route => route.Id == "roll") as T;
	private static Task StoredAsync<T>(EditorPage page, Func<T, bool> isRight) where T : RouteDto => page.UntilAsync(() => Stored<T>(page) is { } route && isRight(route));
	private static string Tip(EditorPage page, string field) => page.One(field).Closest("label")!["title"]!;
	private static string[] Labels(EditorPage page) => [..page.All(".names label").Select(static label => label.Text)];

	[Fact]
	public async Task TwoAxes_CanBeMerged_EachWithItsOwnSettings()
	{
		await using var page = await OpenAsync();
		Assert.Equal(["Axis", "Merged from two axes", "Split into two halves", "Fine axis", "Absolute from relative"], page.All("#route-kind option").Select(static option => option.Text));
		Assert.Equal(4, (await page.ActionsAsync("kind of this route")).Count(static title => title.StartsWith("Change the kind of this route to:", StringComparison.Ordinal)));

		await page.ChooseAsync("#route-kind", "Merged from two axes");
		Assert.Equal("Merge with which axis?", page.Question());
		await page.GiveAsync("Twist");
		Assert.Equal("What should come out?", page.Question());
		await page.PickAsync("Both add up");
		// The curve stays where it was.
		await StoredAsync<MergedAxisRouteDto>(page, static route => route is
		{
			First: { Source: DeviceAxisSourceDto { Axis: Axis.X }, Modifier: CurveReferenceDto }, Second: { Source: DeviceAxisSourceDto { Axis: Axis.Z }, Modifier: null },
		});
		Assert.StartsWith("X + Twist", page.Text("main [data-route=roll] .nm"), StringComparison.Ordinal);
		Assert.Equal(["Sum", "Average", "Min", "Max", "Multiply", "Farther from center", "Closer to center"], page.All("#merge-mode option").Select(static option => option.Text));
		await page.ChooseAsync("#merge-mode", "Max");
		Assert.Contains("Combine the two inputs: average", await page.ActionsAsync("combine the two inputs"));

		await page.EnterAsync("#p-scale", "0.5");
		await page.ClickAsync("#tab-second");
		Assert.Equal("1", page.One("#p-scale").Value);
		await page.ClickAsync("#p-invert");
		await page.EnterAsync("#p-max-second", "0.5");
		Assert.Equal(4, page.All("#stages .m").Count);
		await StoredAsync<MergedAxisRouteDto>(page, static route => route is
		{
			Mode: MergeMode.Max, First: { Scale: 0.5, Source: DeviceAxisSourceDto { Invert: not true } }, Second: { Source: DeviceAxisSourceDto { Invert: true }, Modifier: CurveDto { Max: 0.5 } },
		});

		await page.ClickAsync("#origin-in2");
		await page.AnswerAsync("Seesaw");
		await StoredAsync<MergedAxisRouteDto>(page, static route => route.Second is { Source: DeviceAxisSourceDto { Device: "pedals", Axis: Axis.Z, Invert: true } });

		await page.ChooseAsync("#route-kind", "Axis");
		Assert.False(page.Has("#picker"));
		await StoredAsync<AxisRouteDto>(page, static route => route.Scale == 0.5);
		await page.ClickAsync("#undo");
		await StoredAsync<MergedAxisRouteDto>(page, static _ => true);
	}

	[Fact]
	public async Task AFineAxis_AsksForItsSecondOutput_AndCanHaveALever()
	{
		await using var page = await OpenAsync();

		await page.ChooseAsync("#route-kind", "Fine axis");
		Assert.Equal("Which output gets the fine part?", page.Question());
		// Landing has a route of its own to that one, so only the coarse one would be left there.
		Assert.Contains("in Landing: only one of its two outputs is left there", (await page.OfferedAsync("Wheel brake"))[0], StringComparison.Ordinal);
		Assert.DoesNotContain("breaks", (await page.OfferedAsync("Gimbal X"))[0], StringComparison.Ordinal);
		await page.AnswerAsync("Gimbal X");
		await StoredAsync<FineAxisRouteDto>(page, static route => route is { Coarse.Axis: Axis.X, Fine.Axis: Axis.Rx, FineScale: 0.05 });
		Assert.Equal(["Input", "Coarse", "Fine"], Labels(page));
		Assert.Contains("+1", page.Text("main [data-route=roll]"), StringComparison.Ordinal);

		await page.EnterAsync("#f-scale", "0.1");
		Assert.False(page.Has("#f-threshold"));
		await page.ClickAsync("#fine-lever-add");
		await page.AnswerAsync("Brake");
		Assert.Equal("0.9", page.One("#f-threshold")["placeholder"]);
		Assert.Contains("isn’t pulled", page.Text("#fine-state"), StringComparison.Ordinal);
		await page.EnterAsync("#f-threshold", "0.8");
		await StoredAsync<FineAxisRouteDto>(page, static route => route is { FineScale: 0.1, SwitchThreshold: 0.8, SwitchAxes: [AxisValueDto] });
		await page.ClickAsync("#fine-lever-remove-0");
		await StoredAsync<FineAxisRouteDto>(page, static route => route.SwitchAxes is null or { IsEmpty: true });

		// Both outputs stay, so nothing has to be asked.
		await page.ChooseAsync("#route-kind", "Absolute from relative");
		Assert.False(page.Has("#picker"));
		await StoredAsync<AbsoluteRelativeRouteDto>(page, static route => route.Increase.Axis != route.Decrease.Axis);
		Assert.Equal(["Input", "Increase", "Decrease"], Labels(page));
	}

	[Fact]
	public async Task WhatHappensToLargerValues_IsAskedOnlyWithALever_AndGoesWithTheLastOne()
	{
		await using var page = await OpenAsync();
		await page.ChooseAsync("#route-kind", "Fine axis");
		await page.AnswerAsync("Gimbal X");
		Assert.False(page.Has("#f-overflow"));
		Assert.DoesNotContain("Lever from", Tip(page, "#f-hysteresis"), StringComparison.Ordinal);

		await page.ClickAsync("#fine-lever-add");
		await page.AnswerAsync("Brake");
		Assert.Equal("Larger values while pulled", page.Text("#fine-overflow .d.small"));
		Assert.Equal(["Stop at the end of the fine output", "Go to the coarse output"], page.All("#f-overflow option").Select(static option => option.Text));
		Assert.Equal("StopAtEnd", page.One("#f-overflow").Value);
		Assert.Equal("Keeps the outputs from switching back and forth: the lever counts as let go only this much below “Lever from”.", Tip(page, "#f-hysteresis"));
		Assert.Contains("Larger values while pulled: go to the coarse output", await page.ActionsAsync("larger values"));

		await page.ChooseAsync("#f-overflow", "Go to the coarse output");
		await StoredAsync<FineAxisRouteDto>(page, static route => route.Overflow == FineAxisOverflow.CoarseTakesOver);
		Assert.Contains("below the fine share, and the lever counts as let go only this much below “Lever from”.", Tip(page, "#f-hysteresis"), StringComparison.Ordinal);
		await page.ClickAsync("#undo");
		Assert.Equal("StopAtEnd", page.One("#f-overflow").Value);
		await StoredAsync<FineAxisRouteDto>(page, static route => route is { Overflow: null, SwitchAxes: [_] });

		await page.ChooseAsync("#f-overflow", "Go to the coarse output");
		await page.ClickAsync("#fine-lever-add");
		await page.AnswerAsync("Twist");
		await page.ClickAsync("#fine-lever-remove-0");
		await StoredAsync<FineAxisRouteDto>(page, static route => route is { Overflow: FineAxisOverflow.CoarseTakesOver, SwitchAxes: [_] });
		await page.ClickAsync("#fine-lever-remove-0");
		Assert.False(page.Has("#f-overflow"));
		await StoredAsync<FineAxisRouteDto>(page, static route => route is { Overflow: null, SwitchAxes: null });
		await page.ClickAsync("#undo");
		await StoredAsync<FineAxisRouteDto>(page, static route => route is { Overflow: FineAxisOverflow.CoarseTakesOver, SwitchAxes: [_] });

		// Back to what is usual, which the file doesn't say.
		await page.ChooseAsync("#f-overflow", "Stop at the end of the fine output");
		await StoredAsync<FineAxisRouteDto>(page, static route => route.Overflow is null);
	}

	[Fact]
	public async Task AbsoluteFromRelative_ShowsOnlyTheSettingsThatMatter()
	{
		await using var page = await OpenAsync();
		await page.ChooseAsync("#route-kind", "Absolute from relative");
		if (page.Has("#picker"))
		{
			await page.AnswerAsync("Gimbal X");
		}

		Assert.Equal("1000", page.One("#r-increaseTimeToFullMs")["placeholder"]);
		await page.EnterAsync("#r-gain", "6");
		Assert.False(page.Has("#r-resumeDelayAfterMinimumMs"));
		await page.ClickAsync("#r-reset");
		Assert.True(page.Has("#r-resumeDelayAfterMinimumMs"));
		await StoredAsync<AbsoluteRelativeRouteDto>(page, static route => route is { Gain: 6.0, ResetWhileInputAtMinimum: true });

		// Two outputs can rest somewhere. One for both ways can't.
		Assert.True(page.Has("#r-increaseRestPosition"));
		await page.ClickAsync("#origin-out2");
		await page.AnswerAsync("Roll");
		await StoredAsync<AbsoluteRelativeRouteDto>(page, static route => route.Increase == route.Decrease);
		Assert.False(page.Has("#r-increaseRestPosition"));
	}

	[Fact]
	public async Task TheSearch_OpensTheGroupOfASetting()
	{
		const string group = "#relative-following-a-moving-input";
		await using var page = await OpenAsync();
		await page.ChooseAsync("#route-kind", "Absolute from relative");
		if (page.Has("#picker"))
		{
			await page.AnswerAsync("Gimbal X");
		}

		Assert.False(page.One(group).HasClass("open"));
		await page.DoAsync("Push ahead");
		Assert.True(page.One(group).HasClass("open"));
		Assert.Equal("r-targetVelocityFeedForward", page.FocusedId);

		await page.EnterAsync("#r-targetVelocityFeedForward", "1");
		await page.ClickAsync($"{group}-head");
		Assert.False(page.One(group).HasClass("open"));
		Assert.Contains("1 set", page.Text($"{group}-head"), StringComparison.Ordinal);
	}
}