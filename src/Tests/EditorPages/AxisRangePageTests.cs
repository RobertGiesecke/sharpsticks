using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>
/// Where an axis rests, in the Inputs tab, and what the routes make of it. The Devices tab has the same fields, see
/// <see cref="DevicesPageTests"/>.
/// </summary>
public sealed class AxisRangePageTests
{
	private const string Range = "#axis-details [data-rest=range]";
	private const string At = "#axis-details [data-rest=at]";
	private const string Number = "#axis-details .rest-at input";
	private const string Reads = "#reads-source";
	private const string Suggestion = "#axis-details .rest-now button";
	private const string Slider = """{ "kind": "axis", "device": "left", "axis": "slider1" }""";

	private static readonly string[] _OwnRanges = ["−1 to 1", "0 to 1"];
	private static readonly string[] _WithThatOfTheAxis = ["0 to 1, from the axis", .._OwnRanges];

	/// <summary>Only these routes, all of the slider that has no range yet.</summary>
	private static ProfileDocument Routes(params string[] routes) =>
		Change("Range", $"""
			"curves": {"{}"}, "layers": [{"{"} "id": "main" {"}"}], "layerControls": [], "routes": [{string.Join(", ", routes)}]
			""");

	private static ProfileDocument Plain => Routes(AxisRoute("plain", "left", "slider1", "x"), AxisRoute("other", "left", "x", "y", more: """, "scale": 2"""));

	private static async Task<EditorPage> OpenAsync(ProfileDocument profile, string? control = "Slider 1")
	{
		var page = await EditorPage.OpenAsync(new EditorHost(profile).With(Connected));
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Left stick']");
		if (control is not null)
		{
			await SelectAsync(page, control);
		}

		return page;
	}

	private static Task SelectAsync(EditorPage page, string control) => page.ClickAsync($"#controls [data-control='{control}']");

	private static async Task ShowAsync(EditorPage page, string route)
	{
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync($"main [data-route={route}]");
	}

	private static async Task RestAtAsync(EditorPage page, string end)
	{
		await page.ClickAsync("#tab-inputs");
		await SelectAsync(page, "Slider 1");
		await page.ChooseAsync(Range, "Unsigned, 0 to 1");
		if (end != "Low end")
		{
			await page.ChooseAsync(At, end);
		}
	}

	private static async Task UndoAsync(EditorPage page, int times = 1)
	{
		for (; times > 0; times--)
		{
			await page.ClickAsync("#undo");
		}
	}

	private static string Value(EditorPage page, string selector) => page.One(selector).Value;
	private static string[] Options(EditorPage page, string selector) => [..page.All($"{selector} option").Select(static option => option.Text)];
	private static string ToFix(EditorPage page) => page.Has("#to-fix") ? page.Text("#to-fix") : "";
	private static bool CanUndo(EditorPage page) => !page.One("#undo").IsDisabled;
	private static string Notice(EditorPage page) => string.Join(' ', page.All(".toast[data-about=change] .toast-text, .toast[data-about=choices] .toast-text").Select(static text => text.Text));
	private static double Normalized(EditorPage page) => double.Parse(page.All("#stages .m")[1].Text.Replace('−', '-'), CultureInfo.InvariantCulture);

	/// <summary>What is stored of the route, once all changes are.</summary>
	private static async Task<T> StoredAsync<T>(EditorPage page, string route) where T : RouteDto
	{
		await page.PassAsync(1500);
		return (T)page.Host.Stored("range").Routes!.Value.Single(stored => stored.Id == route);
	}

	[Fact]
	public async Task AnAxis_HasItsRangeAndItsUses_AndEachUseLeadsToItsRoute()
	{
		await using var page = await OpenAsync(Flight, null);
		Assert.False(page.Has("#axis-details"));

		await SelectAsync(page, "Slider 1");
		Assert.StartsWith("Left stick, Slider 1", page.Text("#axis-details"), StringComparison.Ordinal);
		Assert.Equal(["Not set, −1 to 1", "Signed, −1 to 1", "Unsigned, 0 to 1"], Options(page, Range));
		Assert.Equal(["Main: Zoom", "Landing: Wheel brake"], page.All("#axis-details [data-use]").Select(static use => use.Text));
		// Its route is below and has the name.
		Assert.True(page.Has("#nmIn"));
		Assert.False(page.Has("#axis-name"));
		Assert.False(page.Has(Suggestion));

		await SelectAsync(page, "Button 2");
		Assert.False(page.Has("#axis-details"));
		await SelectAsync(page, "Slider 1");
		await page.ClickAsync(page.All("#axis-details [data-use]")[^1]);
		Assert.False(page.Has("#axis-details"));
		Assert.Equal("landing-brake", page.One("main [data-route].on")["data-route"]);

		await page.ClickAsync("#tab-inputs");
		Assert.StartsWith("Left stick, Slider 1", page.Text("#axis-details"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AnAxisWithoutARoute_CanBeNamed()
	{
		await using var page = await OpenAsync(Flight, "X");
		Assert.StartsWith("Left stick, X", page.Text("#axis-details"), StringComparison.Ordinal);
		Assert.Contains("Not used in any mode.", page.Text("#axis-details"), StringComparison.Ordinal);
		Assert.False(page.Has("#no-route"));

		await page.EnterAsync("#axis-name", "Sideways");
		Assert.Contains("Sideways", page.Text("#controls [data-control=X]"), StringComparison.Ordinal);
		Assert.Equal("Sideways", Value(page, "#axis-name"));
	}

	[Fact]
	public async Task ACenter_AsksNothing_AndAnEndDoesWhereARouteHasSettings()
	{
		await using var page = await OpenAsync(Flight);

		await page.ChooseAsync(Range, "Signed, −1 to 1");
		Assert.Equal(["Center", "Other…"], Options(page, At));
		Assert.Equal(("", ""), (Notice(page), ToFix(page)));

		await page.ChooseAsync(Range, "Unsigned, 0 to 1");
		Assert.Equal(["Low end", "High end"], Options(page, At));
		Assert.Contains("Choose how", Notice(page), StringComparison.Ordinal);
		Assert.Contains("to fix", ToFix(page), StringComparison.Ordinal);

		await UndoAsync(page, 2);
		Assert.Equal(("", false), (ToFix(page), CanUndo(page)));
	}

	[Fact]
	public async Task ATypedPositionAtAnEnd_BecomesThatEndOnlyWhenTheFieldIsLeft()
	{
		await using var page = await OpenAsync(Plain);
		await page.ChooseAsync(Range, "Signed, −1 to 1");
		await page.ChooseAsync(At, "Other…");

		await page.FillAsync(Number, "-1");
		Assert.True(page.Has(Number));
		Assert.Equal("signed", Value(page, Range));
		await page.PressAsync("Tab");
		Assert.False(page.Has(Number));
		Assert.Equal(("unsigned", "Min"), (Value(page, Range), Value(page, At)));

		await UndoAsync(page);
		Assert.Equal("0", Value(page, Number));
		await UndoAsync(page, 2);
		Assert.False(CanUndo(page));
	}

	[Fact]
	public async Task ARouteWithoutSettings_FollowsTheAxis_AndItsFirstSettingDoesNotAsk()
	{
		await using var page = await OpenAsync(Plain);
		await ShowAsync(page, "plain");
		await page.FillAsync("#sim", "-40");
		Assert.Equal((-0.4, "s"), (Normalized(page), Value(page, "#p-range")));
		Assert.Equal(_OwnRanges, Options(page, "#p-range"));

		await RestAtAsync(page, "Low end");
		Assert.Equal(("1 route on this axis now reads it from its resting end.", ""), (Notice(page), ToFix(page)));
		await ShowAsync(page, "plain");
		await page.FillAsync("#sim", "-40");
		Assert.False(page.Has(Reads));
		Assert.Equal((0.3, "a"), (Normalized(page), Value(page, "#p-range")));
		Assert.Equal(_WithThatOfTheAxis, Options(page, "#p-range"));

		await page.EnterAsync("#p-deadzone", "0.1");
		Assert.Equal((0.222, "Axis", "a", ""), (Normalized(page), Value(page, Reads), Value(page, "#p-range"), ToFix(page)));
		var source = (DeviceAxisSourceDto)(await StoredAsync<AxisRouteDto>(page, "plain")).Source;
		Assert.Equal((AxisBase.Axis, null), (source.Base, source.Mode));

		await page.ChooseAsync("#p-range", "−1 to 1");
		Assert.Equal((-0.333, "Raw", "s", ""), (Normalized(page), Value(page, Reads), Value(page, "#p-range"), ToFix(page)));
		await UndoAsync(page);
		Assert.Equal((0.222, "Axis"), (Normalized(page), Value(page, Reads)));
		await page.ChooseAsync("#p-range", "0 to 1");
		await page.ChooseAsync("#p-range", "0 to 1, from the axis");
		Assert.Equal((0.222, "Axis", "a"), (Normalized(page), Value(page, Reads), Value(page, "#p-range")));

		// Without another setting, the range says it all.
		await page.EnterAsync("#p-deadzone", "0");
		await page.ChooseAsync("#p-range", "−1 to 1");
		Assert.False(page.Has(Reads));
		Assert.Equal((-0.4, "s"), (Normalized(page), Value(page, "#p-range")));
		await page.ChooseAsync("#p-range", "0 to 1, from the axis");
		source = (DeviceAxisSourceDto)(await StoredAsync<AxisRouteDto>(page, "plain")).Source;
		Assert.Equal((null, null, null), (source.Base, source.Mode, source.Deadzone));

		await ShowAsync(page, "other");
		Assert.False(page.Has(Reads));
		Assert.Equal(_OwnRanges, Options(page, "#p-range"));
	}

	[Fact]
	public async Task AnAxisThatRestsAtItsHighEnd_IsZeroThere()
	{
		await using var page = await OpenAsync(Plain);
		await RestAtAsync(page, "High end");
		await ShowAsync(page, "plain");
		await page.FillAsync("#sim", "-40");
		Assert.Equal(0.7, Normalized(page));

		await page.ClickAsync("#p-invert");
		Assert.Equal((0.3, "Axis", ""), (Normalized(page), Value(page, Reads), ToFix(page)));
	}

	[Fact]
	public async Task ARouteWithSettings_AsksHowItReadsTheAxis_AndTheProblemLeadsThere()
	{
		await using var page = await OpenAsync(Routes(AxisRoute("plain", "left", "slider1", "x"),
			"""{ "kind": "axis", "id": "dead", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned", "deadzone": 0.1 }, "target": { "output": "vjoy", "axis": "y" } }"""));
		await RestAtAsync(page, "Low end");
		Assert.StartsWith("1 to fix", ToFix(page), StringComparison.Ordinal);
		Assert.EndsWith("1 route on this axis has settings of its own. Choose how it reads it.", Notice(page), StringComparison.Ordinal);

		await page.ClickAsync(".toast[data-about=choices] .b");
		await page.ClickAsync(page.All(".problem").First(static problem => problem.Text.Contains("rests at its", StringComparison.Ordinal)));
		Assert.Equal(("reads-source", ""), (page.FocusedId, Value(page, Reads)));
		Assert.Equal("Choose…", Options(page, Reads)[0]);
		Assert.True(page.One(Reads).HasClass("missing"));
		Assert.Equal(_OwnRanges, Options(page, "#p-range"));

		await page.FillAsync("#sim", "-40");
		var before = Normalized(page);
		await page.ChooseAsync(Reads, "Ignoring the axis’ setting");
		Assert.Equal((before, "u", ""), (Normalized(page), Value(page, "#p-range"), ToFix(page)));
		Assert.Equal(_WithThatOfTheAxis, Options(page, "#p-range"));
		await UndoAsync(page);
		Assert.Equal("", Value(page, Reads));
		Assert.StartsWith("1 to fix", ToFix(page), StringComparison.Ordinal);

		await page.ChooseAsync(Reads, "Relative to the axis");
		Assert.Equal((0.222, "a", ""), (Normalized(page), Value(page, "#p-range"), ToFix(page)));
		await UndoAsync(page, 2);
		Assert.False(CanUndo(page));
	}

	/// <summary>Zones have no scale and no offset, but the settings of the input.</summary>
	[Fact]
	public async Task TheInputOfZones_HasARangeADeadzoneAndInvert()
	{
		await using var page = await OpenAsync(Routes(
			"""{ "kind": "zones", "id": "plain", "layer": "main", "source": { "kind": "axis", "device": "left", "axis": "slider1" }, "zones": [{ "id": "z1", "min": 0.5, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 5 } }] }"""), null);
		string[] Labels() => [..page.All("#zone-strip text").Select(static label => label.Text)];
		await ShowAsync(page, "plain");
		Assert.Equal(["p-range", "p-deadzone", "p-invert"], page.All("#settings select, #settings input").Select(static field => field.Id));
		Assert.Equal(("−1", "1"), (Labels()[0], Labels()[2]));

		await page.ChooseAsync("#p-range", "0 to 1");
		Assert.Equal(("0", "1"), (Labels()[0], Labels()[2]));
		Assert.Equal(("0.75", "1"), (Value(page, "#zone-0-from"), Value(page, "#zone-0-to")));
		await UndoAsync(page);
		await page.EnterAsync("#p-deadzone", "0.1");
		await page.ClickAsync("#p-invert");

		await page.UntilAsync(() => page.Host.Stored("range").Routes!.Value[0] is ZonesRouteDto { Source: DeviceAxisSourceDto { Deadzone: 0.1, Invert: true, Mode: null }, Zones: [{ Min: 0.5 }] });
		Assert.Contains("Stop inverting input axis", await page.ActionsAsync("invert"));
	}

	[Theory]
	[InlineData("Low end", new[] { 0, 0.3, 0.6, 0.9 }, "0, 0.5, 1")]
	[InlineData("High end", new[] { 0.7, 1, 0.1, 0.4 }, "1, 0.5, 0")]
	public async Task Zones_StayWhereTheyAreOnTheDevice(string end, double[] relative, string scale)
	{
		await using var page = await OpenAsync(Routes(
			$$"""
			{ "kind": "zones", "id": "zones", "layer": "main", "source": {{Slider}}, "zones": [
			  { "id": "z1", "min": -1, "max": -0.4, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } },
			  { "id": "z2", "min": 0.2, "max": 0.8, "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } }] }
			"""));
		double[] raw = [-1, -0.4, 0.2, 0.8];
		double[] Edges() => [..page.All("[id^=zone-][id$=-from], [id^=zone-][id$=-to]").Select(static edge => double.Parse(edge.Value, CultureInfo.InvariantCulture))];
		string States() => string.Join(", ", page.All(".zone").Select(static zone => zone.Parts.Split(" | ").Single(static part => part is "pressed" or "released")));

		await RestAtAsync(page, end);
		Assert.StartsWith("1 to fix", ToFix(page), StringComparison.Ordinal);
		await ShowAsync(page, "zones");
		Assert.Equal("", Value(page, Reads));
		Assert.Equal(raw, Edges());
		var before = States();

		await page.ChooseAsync(Reads, "Relative to the axis");
		Assert.Equal(relative, Edges());
		Assert.Equal((before, ""), (States(), ToFix(page)));
		// The low end of the travel stays on the left.
		Assert.Equal(scale, string.Join(", ", page.All("#zone-strip .zone-scale").Select(static tick => tick.Text)));

		await page.ChooseAsync(Reads, "Ignoring the axis’ setting");
		Assert.Equal(raw, Edges());
		Assert.Equal(before, States());
		await UndoAsync(page);
		Assert.Equal(relative, Edges());
		await UndoAsync(page);
		Assert.Equal("", Value(page, Reads));
		Assert.Equal(raw, Edges());
	}

	[Theory]
	[InlineData("Low end", 0.1, 0.8)]
	[InlineData("High end", 0.2, 0.9)]
	public async Task TheLimitsOfARelativeRoute_StayWhereTheyAreOnTheDevice(string end, double low, double high)
	{
		await using var page = await OpenAsync(Routes(
			$$"""
			{ "kind": "absoluteRelative", "id": "relative", "layer": "main", "source": {{Slider}}, "increase": { "output": "vjoy", "axis": "x" }, "decrease": { "output": "vjoy", "axis": "y" },
			  "sourceInputMinimum": -0.8, "sourceInputMaximum": 0.6 }
			"""));
		async Task<(double?, double?)> LimitsAsync() => await StoredAsync<AbsoluteRelativeRouteDto>(page, "relative") is var route ? (route.SourceInputMinimum, route.SourceInputMaximum) : default;

		await RestAtAsync(page, end);
		Assert.StartsWith("1 to fix", ToFix(page), StringComparison.Ordinal);
		await ShowAsync(page, "relative");
		await page.ChooseAsync(Reads, "Relative to the axis");
		Assert.Equal((low, high), await LimitsAsync());
		Assert.Equal("", ToFix(page));

		await UndoAsync(page);
		Assert.Equal("", Value(page, Reads));
		await page.ClickAsync("#redo");
		await page.ChooseAsync(Reads, "Ignoring the axis’ setting");
		Assert.Equal((-0.8, 0.6), await LimitsAsync());
	}

	[Fact]
	public async Task OfTwoInputs_OnlyTheOneWithSettingsAsks()
	{
		await using var page = await OpenAsync(Routes(
			"""
			{ "kind": "mergedAxis", "id": "merged", "layer": "main", "first": { "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" } },
			  "second": { "source": { "kind": "axis", "device": "left", "axis": "x" }, "scale": 0.5 }, "target": { "output": "vjoy", "axis": "x" } }
			"""));
		await RestAtAsync(page, "Low end");

		await page.ClickAsync("#to-fix");
		await page.ClickAsync(page.All(".problem").First(static problem => problem.Text.Contains("rests at its", StringComparison.Ordinal)));
		Assert.Equal("reads-first.source", page.FocusedId);
		Assert.False(page.Has("[id='reads-second.source']"));
		await page.ChooseAsync("[id='reads-first.source']", "Ignoring the axis’ setting");
		Assert.Equal(("", "Raw"), (ToFix(page), Value(page, "[id='reads-first.source']")));
	}

	[Fact]
	public async Task AStatedChoiceWithoutOtherSettings_IsInTheRange()
	{
		static string Merged(string id, string first, string second) =>
			$$"""
			{ "kind": "mergedAxis", "id": "{{id}}", "layer": "main", "first": { "source": { "kind": "axis", "device": "left", "axis": "slider1"{{first}} } },
			  "second": { "source": { "kind": "axis", "device": "left", "axis": "{{second}}" } }, "target": { "output": "vjoy", "axis": "{{second}}" } }
			""";
		await using var page = await OpenAsync(Routes(Merged("said", """, "base": "raw" """, "x"), Merged("quiet", "", "y")));
		async Task<AxisBase?> StoredBaseAsync() => ((DeviceAxisSourceDto)(await StoredAsync<MergedAxisRouteDto>(page, "said")).First.Source).Base;
		await RestAtAsync(page, "Low end");

		await ShowAsync(page, "said");
		Assert.Empty(page.All("[id^=reads-]"));
		Assert.Equal(("s", ""), (Value(page, "#p-range"), ToFix(page)));
		await page.ChooseAsync("#p-range", "0 to 1, from the axis");
		Assert.Equal(("a", ""), (Value(page, "#p-range"), ToFix(page)));
		Assert.Null(await StoredBaseAsync());
		await page.ChooseAsync("#p-range", "−1 to 1");
		Assert.Equal(AxisBase.Raw, await StoredBaseAsync());

		await ShowAsync(page, "quiet");
		Assert.Empty(page.All("[id^=reads-]"));
		Assert.Equal("a", Value(page, "#p-range"));
	}

	[Fact]
	public async Task WhereAnAxisSitsNow_IsOfferedAsItsRange_ButNeverSetByItself()
	{
		var host = new EditorHost(Plain).With(Connected);
		var inputs = new LiveInputs(host.Store);
		inputs.Move("left", Axis.Slider1, -1);
		inputs.Move("left", Axis.X, 0.02);
		inputs.Move("left", Axis.Y, 0.5);
		host.Services = host.Services with { Telemetry = inputs };
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Left stick']");
		await SelectAsync(page, "Slider 1");

		await page.UntilAsync(() => page.Has(Suggestion));
		Assert.Equal("Set Unsigned", page.Text(Suggestion));
		Assert.Contains("seems to rest at its low end", page.One(Suggestion)["title"], StringComparison.Ordinal);
		Assert.Equal(("", false), (Value(page, Range), CanUndo(page)));

		await page.ClickAsync(Suggestion);
		Assert.Equal(("unsigned", "Min", false), (Value(page, Range), Value(page, At), page.Has(Suggestion)));
		await UndoAsync(page);
		Assert.False(CanUndo(page));
		await page.UntilAsync(() => page.Has(Suggestion));

		await page.ClickAsync("#tab-devices");
		await page.ClickAsync("#devices-list [data-device='device/left']");
		await page.UntilAsync(() => page.Has("[data-axis=X] .rest-now button"));
		Assert.Equal("Set Signed", page.Text("[data-axis=X] .rest-now button"));
		// Somewhere in between.
		Assert.False(page.Has("[data-axis=Y] .rest-now button"));

		// Only a list of controls needs what all of them do.
		Assert.True(inputs.GivesControls);
		await page.ClickAsync("#tab-routes");
		await page.UntilAsync(() => !inputs.GivesControls);
	}
}
