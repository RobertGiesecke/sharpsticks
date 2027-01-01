using System.Text.Json.Nodes;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The lever of a blend, and new routes, on an axis that rests at one of its ends.</summary>
public sealed class LeverPageTests
{
	private const string Reads = "[id=\"reads-modifier.factors[0].source\"]";
	private const string Relative = "Relative to the axis";

	private static string Blend(string source = "") =>
		$$"""{ "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.2 }, "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1"{{source}} } }] }""";

	private static string OnLever(string id, string axis, string target, string source = "") => AxisRoute(id, "left", axis, target, more: $""", "modifier": {Blend(source)}""");

	/// <param name="neutral">Where the brake lever rests, as JSON. Null if the profile doesn't say it.</param>
	private static ProfileDocument Rests(string? neutral, string routes, string curves = "")
	{
		var profile = JsonNode.Parse(ProfileJson.Write(Change("Lever",
			$$"""
			"curves": { {{curves}} }, "layers": [{ "id": "main" }], "layerControls": [], "routes": [ {{routes}} ]
			""")))!;
		if (neutral is not null)
		{
			profile["devices"]!["left"]!["axes"]!["slider1"]!["neutral"] = JsonNode.Parse(neutral);
		}

		return ProfileJson.Parse(profile.ToJsonString());
	}

	private const string AtLowEnd = """{ "kind": "value", "value": -1 }""";

	private static async Task<EditorPage> OpenAsync(ProfileDocument profile, string? route = "blend", bool isRunning = false, Action<EditorHost>? prepare = null)
	{
		var host = new EditorHost(profile) { IsRunning = isRunning }.With(Connected);
		prepare?.Invoke(host);
		var page = await EditorPage.OpenAsync(host);
		if (route is not null)
		{
			await page.ClickAsync($"main [data-route={route}]");
		}

		return page;
	}

	private static string ToFix(EditorPage page) => page.Has("#to-fix") ? page.Text("#to-fix") : "";

	private static async Task<string> PullAsync(EditorPage page, int percent)
	{
		await page.FillAsync("#blend-lever-0", $"{percent}");
		return Said(page);
	}

	/// <summary>How far the lever is pulled, if that is known, and how much of the precision curve applies, if it is that of a blend.</summary>
	private static string Said(EditorPage page) =>
		string.Join(" | ", new[]
		{
			page.Has("#blend-lever-0") ? page.One("#blend-lever-0")["aria-valuetext"] : page.Has("#blend-lever-live-0") ? page.Text("#blend-lever-live-0 .live") : null,
			page.Has("#blend-share") ? page.Text("#blend-share") : null,
		}.Where(static text => !string.IsNullOrEmpty(text)));

	private static Task StoredAsync(EditorPage page, Func<RouteDto[], bool> isRight) => page.UntilAsync(() => isRight([..page.Host.Stored("lever").Routes!.Value]));
	private static DeviceAxisSourceDto? Lever(RouteDto route) => route is AxisRouteDto { Modifier: BlendedCurveDto { Factors: [AxisValueDto { Source: DeviceAxisSourceDto source }] } } ? source : null;

	[Fact]
	public async Task HalfThePullDoesNothing_WhereTheRestIsIgnored_AndOneClickUsesAllOfIt()
	{
		await using var page = await OpenAsync(Rests(AtLowEnd, OnLever("blend", "x", "x", """, "base": "raw" """)));

		foreach (var (pulled, share) in new[] { (0, 0), (25, 0), (50, 0), (75, 50), (100, 100) })
		{
			Assert.Equal($"{pulled}% pulled | blend {share}%", await PullAsync(page, pulled));
		}

		Assert.Equal("Reads −1 to 1: the first half of the pull does nothing. Switch to “Relative to the axis” to use the whole pull.", page.Text("#lever-dead"));
		Assert.True(page.Has(".lever-way.dead"));
		Assert.Contains("Brake lever", page.Text("#lever-reads"), StringComparison.Ordinal);
		// It is only a warning.
		Assert.Equal("1 to check", ToFix(page));
		await page.ClickAsync("#to-fix");
		Assert.Contains("does nothing", page.Text(".problem"), StringComparison.Ordinal);
		await page.ClickAsync(".problem");
		Assert.Equal("reads-modifier.factors[0].source", page.FocusedId);

		await page.ClickAsync("#lever-follow");
		Assert.False(page.Has("#lever-dead"));
		Assert.False(page.Has(".lever-way.dead"));
		Assert.Equal(("Axis", ""), (page.One(Reads).Value, ToFix(page)));
		foreach (var pulled in new[] { 0, 25, 50, 75, 100 })
		{
			Assert.Equal($"{pulled}% pulled | blend {pulled}%", await PullAsync(page, pulled));
		}

		await page.ClickAsync("#undo");
		Assert.True(page.Has("#lever-dead"));
		Assert.True(page.One("#undo").IsDisabled);
		await page.ChooseAsync(Reads, Relative);
		Assert.False(page.Has("#lever-dead"));
		await StoredAsync(page, static routes => Lever(routes[0]) is { Base: AxisBase.Axis, Mode: null });
	}

	[Fact]
	public async Task ALeverWithoutSettings_FollowsTheAxis_AndAsksNothing()
	{
		await using var page = await OpenAsync(Rests(AtLowEnd, OnLever("blend", "x", "x")));

		Assert.Equal("50% pulled | blend 50%", await PullAsync(page, 50));
		Assert.False(page.Has("#lever-reads"));
		Assert.False(page.Has("#lever-dead"));
	}

	[Fact]
	public async Task TheLeverOfASharedBlend_ChangesForAll_InOneStep()
	{
		const string modifier = """, "modifier": { "kind": "ref", "curve": "aim" }""";
		await using var page = await OpenAsync(Rests(AtLowEnd, $"{AxisRoute("blend", "left", "x", "x", more: modifier)}, {AxisRoute("other", "left", "y", "y", more: modifier)}",
			$"\"aim\": {Blend(""", "base": "raw" """).Replace("\"kind\": \"blended\"", "\"kind\": \"blended\", \"name\": \"Aim\"", StringComparison.Ordinal)}"));

		await page.ClickAsync("#lever-follow");
		Assert.False(page.Has("#lever-dead"));
		await page.ClickAsync("main [data-route=other]");
		Assert.False(page.Has("#lever-dead"));
		Assert.Equal("50% pulled | blend 50%", await PullAsync(page, 50));

		await page.ClickAsync("#undo");
		Assert.True(page.Has("#lever-dead"));
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task WhereNothingSaysWhereItRests_WhatIsReadIsShown_AndSayingItCountsTheLevers()
	{
		await using var page = await OpenAsync(Rests(null, OnLever("blend", "x", "x")));
		Assert.Equal("50% pulled | blend 50%", await PullAsync(page, 50));
		Assert.False(page.Has("#lever-dead"));
		Assert.False(page.Has("#lever-reads"));

		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Left stick']");
		await page.ClickAsync("#controls [data-control='Slider 1']");
		await page.ChooseAsync("#axis-details [data-rest=range]", "Unsigned, 0 to 1");

		Assert.Equal("1 lever on this axis now reads it from its resting end.", page.Text(".toast[data-about=change] .toast-text"));
	}

	/// <summary>A custom modifier has no axis that the page could move. The slider is what the blend reads then.</summary>
	[Fact]
	public async Task ALeverThatIsNoAxis_HasASliderToo()
	{
		await using var page = await OpenAsync(Rests(AtLowEnd, AxisRoute("blend", "left", "x", "x", more:
			""", "modifier": { "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.2 }, "factors": [{ "kind": "custom", "type": "Mine.Unknown", "values": {} }] }""")));
		await page.FillAsync("#sim", "100");
		Assert.Equal("50% pulled | blend 50%", await PullAsync(page, 50));
		Assert.Equal("0.600", page.All("#stages .m")[3].Text);
	}

	[Fact]
	public async Task TheThresholdOfAFineAxis_Asks_AndStaysAtTheSamePull()
	{
		const string reads = "[id=\"reads-switchAxes[0].source\"]";
		await using var page = await OpenAsync(Rests(AtLowEnd,
			"""
			{ "kind": "fineAxis", "id": "fine", "layer": "main", "fineScale": 0.05, "source": { "kind": "axis", "device": "left", "axis": "x" }, "coarse": { "output": "vjoy", "axis": "x" }, "fine": { "output": "vjoy", "axis": "y" },
			  "switchThreshold": 0.6, "switchAxes": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1" } }] }
			"""), "fine");
		Assert.StartsWith("1 to fix", ToFix(page), StringComparison.Ordinal);
		await page.ClickAsync("#to-fix");
		await page.ClickAsync(".problem");
		Assert.Equal(("reads-switchAxes[0].source", ""), (page.FocusedId, page.One(reads).Value));

		await page.ChooseAsync(reads, "Ignoring the axis’ setting");
		Assert.Equal("", ToFix(page));
		await page.ChooseAsync(reads, Relative);

		await StoredAsync(page, static routes => routes[0] is FineAxisRouteDto { SwitchThreshold: 0.8 });
	}

	/// <summary>It goes from where the lever rests, and gives way to the values of a running profile.</summary>
	[Fact]
	public async Task TheLeverOfAFineAxis_IsPulledFromWhereItRests_UntilTheProfileRuns()
	{
		LiveRun run = null!;
		await using var page = await OpenAsync(Rests("""{ "kind": "max" }""",
			"""
			{ "kind": "fineAxis", "id": "fine", "layer": "main", "fineScale": 0.1, "source": { "kind": "axis", "device": "left", "axis": "x" }, "coarse": { "output": "vjoy", "axis": "x" }, "fine": { "output": "vjoy", "axis": "y" },
			  "switchAxes": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1" } }] }
			"""), "fine", isRunning: true, prepare: host => run = new(host));

		Assert.Equal(("0", "The lever isn’t pulled far enough for the fine output."), (page.One("#lever").Value, page.Text("#fine-state")));
		await page.FillAsync("#lever", "95");
		Assert.Equal(("95%", "95% pulled"), (page.Text("#lever-text"), page.One("#lever")["aria-valuetext"]));
		Assert.Equal("The lever is pulled: only the fine output is used.", page.Text("#fine-state"));

		await page.UntilAsync(() => run.Asked.Count > 0);
		run.Set("fine", LiveRun.Axis(0.5));
		await page.UntilAsync(() => !page.Has("#lever") && !page.Has("#sim"));

		// Only the lever moves, so the route has nothing new to say.
		await page.UntilAsync(() => run.Asked[^1].Controls);
		run.Move("left", Axis.Slider1, 0.2);
		await page.UntilAsync(() => page.Has("#fine-lever-live") && page.One("#fine-lever-live").Parts == "Lever | 40% pulled");
		Assert.Equal("How far the lever is pulled now. The fine output is used from “Lever from”.", page.One("#fine-lever-live")["title"]);
		run.Move("left", Axis.Slider1, -1.0);
		await page.UntilAsync(() => page.One("#fine-lever-live").Parts == "Lever | 100% pulled");

		// Nobody knows where it is then.
		run.Unplug("left");
		await page.UntilAsync(() => !page.Has("#fine-lever-live"));
	}

	/// <summary>Of several levers, the one that is pulled furthest says it. The lever of a blend has a line of its own if it is another one.</summary>
	[Fact]
	public async Task TheLiveLeversOfAFineAxis_AreTheOneThatIsPulledFurthest_AndThatOfTheBlend()
	{
		LiveRun run = null!;
		await using var page = await OpenAsync(Rests(AtLowEnd,
			$$"""
			{ "kind": "fineAxis", "id": "fine", "layer": "main", "fineScale": 0.1, "source": { "kind": "axis", "device": "right", "axis": "x" }, "coarse": { "output": "vjoy", "axis": "x" }, "fine": { "output": "vjoy", "axis": "y" },
			  "switchAxes": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1" } }, { "kind": "axisValue", "source": { "kind": "axis", "device": "pedals", "axis": "slider1", "mode": "unsigned" } }],
			  "modifier": { "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.2 }, "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "pedals", "axis": "slider2", "mode": "unsigned" } }] } }
			"""), "fine", isRunning: true, prepare: host => run = new(host));
		await page.UntilAsync(() => run.Asked.Count > 0 && run.Asked[^1].Controls);
		run.Set("fine", LiveRun.Axis(0.5));

		foreach (var (brake, toe, furthest) in new[] { (30, 20, 30), (30, 60, 60), (10, 60, 60), (10, 0, 10) })
		{
			run.Move("left", Axis.Slider1, brake / 50.0 - 1.0);
			run.Move("pedals", Axis.Slider1, toe / 50.0 - 1.0);
			run.Move("pedals", Axis.Slider2, 0.5);
			await page.UntilAsync(() => page.Has("#fine-lever-live") && page.One("#fine-lever-live").Parts == $"Brake lever / Left toe | {furthest}% pulled"
			                            && page.One("#blend-lever-live-0").Parts == "Right toe | 75% pulled");
		}

		run.Set("fine", LiveRun.Axis(0.5) with { Blend = 0.75 });
		await page.UntilAsync(() => page.Text("#stage-share") == "blend 75%");

		// The point stays on what the curve gives, whichever output gets it.
		run.Set("fine", LiveRun.Axis(0.5, -0.05));
		await page.UntilAsync(() => page.One("#cross")["d"] != "" && page.Text("#stages").Contains("−0.050", StringComparison.Ordinal));
		var at = page.One("#dot")["cy"];
		run.Set("fine", LiveRun.Axis(0.5, -0.05) with { Output = 0.0 }, 0.0, -0.5);
		await page.UntilAsync(() => page.Text("#stages").Contains("−0.500", StringComparison.Ordinal));
		Assert.Equal(at, page.One("#dot")["cy"]);
	}

	/// <summary>What is new, or gets another input, never has to be asked about.</summary>
	[Fact]
	public async Task NewRoutesOnIt_FollowTheAxis()
	{
		await using var page = await OpenAsync(Rests("""{ "kind": "max" }""",
			$$"""
			{ "kind": "axis", "id": "deadzone", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "x", "deadzone": 0.1 }, "target": { "output": "vjoy", "axis": "x" } },
			{{AxisRoute("plain", "left", "y", "y")}}
			"""), null);

		await page.ClickAsync("#route-add");
		await page.AnswerAsync("Brake lever", "Fire 2");
		Assert.Equal("", ToFix(page));
		await StoredAsync(page, static routes => routes[^1] is ZonesRouteDto { Source: DeviceAxisSourceDto { Base: AxisBase.Axis, Mode: null }, Zones: [{ Min: 0.5 }] });
		await page.EnterAsync("#zones-count", "2");
		Assert.Equal(("0", "0.5"), (page.One("#zone-1-from").Value, page.One("#zone-1-to").Value));
		await page.ClickAsync("#undo");

		await page.ClickAsync("#route-add");
		await page.AnswerAsync("Brake lever", "Mouse X");
		await StoredAsync(page, static routes => routes[^1] is AxisToMouseRouteDto { Source: DeviceAxisSourceDto source } && IsBare(source));
		foreach (var id in new[] { "plain", "deadzone" })
		{
			await page.ClickAsync($"main [data-route={id}]");
			await page.ClickAsync("#origin-in");
			await page.AnswerAsync("Brake lever");
			Assert.Equal("", ToFix(page));
		}

		await StoredAsync(page, static routes => routes is
		[
			AxisRouteDto { Source: DeviceAxisSourceDto { Axis: Axis.Slider1, Base: AxisBase.Axis, Mode: null, Deadzone: 0.1 } }, AxisRouteDto { Source: DeviceAxisSourceDto { Axis: Axis.Slider1 } moved }, ..,
		] && IsBare(moved));

		await page.ClickAsync("main [data-route=plain]");
		await page.ClickAsync("#add-blend");
		await page.AnswerAsync("Brake lever", "");
		Assert.Equal("0", page.One("#blend-lever-0").Value);
		await StoredAsync(page, static routes => Lever(routes[1]) is { } lever && IsBare(lever));
		// It is the input too.
		await page.FillAsync("#blend-lever-0", "30");
		Assert.Equal(["0.400", "0.300"], page.All("#stages .m").Take(2).Select(static stage => stage.Text));

		static bool IsBare(DeviceAxisSourceDto source) => source is { Base: null, Mode: null, Invert: not true };
	}

	[Fact]
	public async Task TheLiveLever_SaysThePullOfTheDevice_AlsoInTheHalfThatIsIgnored()
	{
		LiveRun run = null!;
		await using var page = await OpenAsync(Rests(AtLowEnd, OnLever("blend", "x", "x", """, "base": "raw" """)), isRunning: true, prepare: host => run = new(host));
		await page.UntilAsync(() => run.Asked.Count > 0 && run.Asked[^1].Controls);

		await PullLiveAsync(25, 0.0, "25% pulled | blend 0%");
		await PullLiveAsync(75, 0.5, "75% pulled | blend 50%");

		// Not applied yet, so the share that comes is still the old one. Shown is what the edited blend makes of the pull.
		await page.ClickAsync("#lever-follow");
		await PullLiveAsync(25, 0.0, "25% pulled | blend 25%");
		await page.ClickAsync("#apply");
		await page.UntilAsync(() => page.Text("#apply") == "Applied");
		await PullLiveAsync(40, 0.4, "40% pulled | blend 40%");

		async Task PullLiveAsync(int percent, double share, string text)
		{
			run.Move("left", Axis.Slider1, percent / 50.0 - 1.0);
			run.Set("blend", LiveRun.Axis(0.5) with { Blend = share });
			await page.UntilAsync(() => !page.Has("#blend-lever-0") && Said(page) == text);
		}
	}
}