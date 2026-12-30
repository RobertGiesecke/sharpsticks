using SharpSticks.OutputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What a mode does with what it inherits: another route in its place, a route that is off, or a whole input that is.</summary>
public sealed class OverridesPageTests
{
	private const string Landing = "landing";
	private const string Fine = "gimbals-fine";

	private static async Task<EditorPage> OpenAsync(string mode, string route)
	{
		var page = await EditorPage.OpenAsync(Flight);
		await SelectAsync(page, mode, route);
		return page;
	}

	private static async Task SelectAsync(EditorPage page, string mode, string route)
	{
		await page.ClickAsync($"[data-mode={mode}]");
		await page.ClickAsync(Row(route));
		await page.FocusAsync("#routes-list");
	}

	private static string Row(string route) => $"#routes-scroll [data-route={route}]";
	private static string[] Rows(EditorPage page) => [..page.All("#routes-scroll .rt-row").Select(static row => row["data-route"]!)];
	private static string Selected(EditorPage page) => Assert.Single(page.All("#routes-scroll .rt-row.on"))["data-route"]!;
	private static string[] Buttons(EditorPage page) => [..page.All("#band button").Select(static button => button.Text)];
	private static LayerDto Layer(EditorPage page, string id) => page.Host.Stored("flight").Layers!.Value.Single(layer => layer.Id == id);
	private static RouteDto? Route(EditorPage page, string id) => page.Host.Stored("flight").Routes!.Value.SingleOrDefault(route => route.Id == id);
	private static void HasNoProblems(EditorPage page) => Assert.False(page.Has("#to-fix"), page.Has("#to-fix") ? page.Text("#to-fix") : null);

	[Fact]
	public async Task Enter_PutsAnOwnRouteInTheSamePlace_AndDeleteBringsTheInheritedOneBack()
	{
		await using var page = await OpenAsync(Landing, "roll");
		var before = Rows(page);
		Assert.Equal(["Override", "Block here"], Buttons(page));
		Assert.Equal("Switch this route off in this mode and its child modes.", page.One("#block-route")["title"]);

		await page.PressAsync("Enter");
		var own = Selected(page);
		Assert.DoesNotContain(own, before);
		Assert.Equal(before.Select(route => route == "roll" ? own : route), Rows(page));
		Assert.Contains("replaced from Main", page.Text(Row(own)), StringComparison.Ordinal);
		Assert.Equal(["Block here", "Back to inherited"], Buttons(page));
		Assert.StartsWith("Overrides the inherited route", page.Text("#band"), StringComparison.Ordinal);
		Assert.Equal("Remove this mode’s own route and switch the inherited one off here.", page.One("#block-route")["title"]);
		Assert.Equal("routes-list", page.FocusedId);
		HasNoProblems(page);

		// There is nothing more to override.
		await page.PressAsync("Enter");
		Assert.Equal(own, Selected(page));
		await page.PressAsync("Ctrl+z");
		Assert.Equal((before, "roll"), (Rows(page), Selected(page)), static (one, other) => one.Item1.SequenceEqual(other.Item1) && one.Item2 == other.Item2);
		await page.PressAsync("Ctrl+y");
		Assert.Equal(own, Selected(page));

		// Its curve is its own.
		await page.ClickAsync("#make-unique");
		await page.EnterAsync("#p-exponent", "2.5");
		await page.UntilAsync(() => Route(page, own) is AxisRouteDto { Layer: Landing, Replaces: ["roll"], Modifier: CurveDto { Exponent: 2.5 } });
		Assert.IsType<CurveReferenceDto>(((AxisRouteDto)Route(page, "roll")!).Modifier);

		await page.FocusAsync("#routes-list");
		await page.PressAsync("Delete");
		Assert.Equal("roll", Selected(page));
		Assert.Equal(before, Rows(page));
	}

	[Fact]
	public async Task ABlockedAxis_SaysWhereItsOutputGoes()
	{
		await using var page = await OpenAsync(Landing, "roll");
		var before = Rows(page);

		await page.ClickAsync("#block-route");
		Assert.Equal("roll", Selected(page));
		Assert.Equal("Blocked", page.One(Row("roll")).One(".nm.bad").Text);
		Assert.Contains("to center", page.Text(Row("roll")), StringComparison.Ordinal);
		Assert.Equal("Blocked in this mode | Unblock", page.One("#band").Parts);
		Assert.Empty(page.All("#nmOut, #p-exponent, #graph, #stages"));

		foreach (var (choice, shown) in new[] { ("Keep last value", "keeps value"), ("Minimum", "to minimum"), ("Maximum", "to maximum"), ("Center", "to center"), ("Custom value", "to 0") })
		{
			await page.ChooseAsync("#block-select", choice);
			Assert.Contains(shown, page.Text(Row("roll")), StringComparison.Ordinal);
		}

		await page.EnterAsync("#block-value", "-7");
		Assert.Equal("-1", page.One("#block-value").Value);
		await page.EnterAsync("#block-value", "-0.25");
		Assert.Contains("to −0.25", page.Text(Row("roll")), StringComparison.Ordinal);
		await page.UntilAsync(() => Layer(page, Landing).Blocks is [{ Route: "roll", Output: BlockedAxisBehavior.Value, Value: -0.25 }]);
		HasNoProblems(page);

		await page.FocusAsync("#routes-list");
		await page.PressAsync("Enter");
		Assert.Contains("Blocked", page.Text(Row("roll")), StringComparison.Ordinal);
		await page.PressAsync("Delete");
		Assert.DoesNotContain("Blocked", page.Text(Row("roll")), StringComparison.Ordinal);
		Assert.Equal(before, Rows(page));
		await page.PressAsync("Ctrl+z");
		await page.ClickAsync("#unblock-route");
		Assert.DoesNotContain("Blocked", page.Text(Row("roll")), StringComparison.Ordinal);
	}

	[Fact]
	public async Task BlockingAnOwnRoute_BlocksTheInheritedOne_AndAButtonHasNoOutputToChoose()
	{
		await using var page = await OpenAsync(Landing, "landing-fire");
		Assert.Equal(["Block here", "Back to inherited"], Buttons(page));

		await page.ClickAsync("#block-route");

		Assert.Equal("fire", Selected(page));
		Assert.Contains("Blocked", page.Text(Row("fire")), StringComparison.Ordinal);
		Assert.False(page.Has(Row("landing-fire")));
		Assert.False(page.Has("#block-output"));
		HasNoProblems(page);
		await page.ClickAsync("#undo");
		Assert.Equal("landing-fire", Selected(page));
	}

	[Fact]
	public async Task ABlockOfTheParent_IsInherited_AndADoubleClickOverridesIt()
	{
		await using var page = await OpenAsync("gimbals", "yaw");
		await page.ClickAsync("#block-route");

		await SelectAsync(page, Fine, "yaw");
		Assert.Equal("Blocked in | Gimbals | Override", page.One("#band").Parts);

		await page.DoubleClickAsync(Row("yaw"));
		Assert.NotEqual("yaw", Selected(page));
		Assert.Equal(2, Buttons(page).Length);
	}

	/// <summary>An own route names the one it takes the place of. It has to stay a right one when that goes, or when it isn't inherited anymore.</summary>
	[Fact]
	public async Task WhatAnOwnRouteReplaces_IsKeptRight()
	{
		await using var page = await OpenAsync(Fine, "gimbal-y");
		await page.PressAsync("Enter");
		var own = Selected(page);
		Assert.Contains("replaced from Gimbals", page.Text(Row(own)), StringComparison.Ordinal);
		await page.UntilAsync(() => Route(page, own)?.Replaces is ["gimbal-y"]);

		await SelectAsync(page, "gimbals", "gimbal-y");
		await page.ClickAsync("#delete-route");
		await page.UntilAsync(() => Route(page, own)?.Replaces is ["pitch"]);
		HasNoProblems(page);
		await page.ClickAsync("#undo");

		await page.ClickAsync("[data-mode=gimbals]");
		await page.ClickAsync(page.All("nav button").First(static button => button.Text.StartsWith("Delete", StringComparison.Ordinal)));
		Assert.False(page.Has("[data-mode=gimbals]"));
		await page.UntilAsync(() => Route(page, own)?.Replaces is ["pitch"]);
		HasNoProblems(page);
		await page.ClickAsync("#undo");

		await SelectAsync(page, Fine, own);
		await page.ChooseAsync("#mode-parent", "Landing");
		Assert.StartsWith("Adjusted 1 route", page.Text(".toast[data-about=change] .toast-text"), StringComparison.Ordinal);
		await page.UntilAsync(() => Route(page, own) is { Replaces: null or { IsEmpty: true } });
		HasNoProblems(page);
		await page.ClickAsync("#undo");
		Assert.False(page.Has(".toast[data-about=change]"));
		Assert.Contains("replaced from Gimbals", page.Text(Row(own)), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AWholeInput_IsBlockedInItsDetails_WithAChoiceForItsOutputs()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Right stick']");
		await page.ClickAsync("#controls [data-control=X]");
		// Main inherits nothing.
		Assert.False(page.Has("#input-block"));

		await page.ClickAsync("[data-mode=gimbals]");
		Assert.Equal("Block in Gimbals", page.Text("#input-block-add"));
		Assert.All(["mode button", "lever", "merged"], word => Assert.Contains(word, page.One("#input-block-add")["title"], StringComparison.Ordinal));
		await page.ClickAsync("#input-block-add");
		Assert.Equal("Blocked in Gimbals", page.Text("#input-block-state"));
		Assert.Contains("mode button", page.Text("#input-block-note"), StringComparison.Ordinal);
		Assert.Equal(["Keep last value", "Center", "Minimum", "Maximum", "Custom value"], page.All("#input-block-select option").Select(static option => option.Text));

		await page.ChooseAsync("#input-block-select", "Custom value");
		await page.EnterAsync("#input-block-value", "0.25");
		await page.UntilAsync(() => Layer(page, "gimbals").Blocks is [{ Axis: DeviceAxisSourceDto { Device: "right", Axis: InputAbstractions.Axis.X }, Output: BlockedAxisBehavior.Value, Value: 0.25 }]);
		await page.ChooseAsync("#input-block-select", "Center");
		// The usual one isn't written.
		await page.UntilAsync(() => Layer(page, "gimbals").Blocks is [{ Output: null, Value: null }]);

		await page.ClickAsync("[data-mode=gimbals-fine]");
		Assert.Equal("Gimbals", page.Text("#input-block-from"));
		Assert.False(page.Has("#input-unblock"));
		await page.ClickAsync("#input-block-from");
		Assert.Equal("Gimbals", page.Text("#mode-tree .row.on .nm"));
		await page.ClickAsync("#input-unblock");
		Assert.True(page.Has("#input-block-add"));
		await page.ClickAsync("#undo");
		Assert.True(page.Has("#input-unblock"));

		await page.ClickAsync("#controls [data-control='Button 1']");
		await page.ClickAsync("#input-block-add");
		Assert.False(page.Has("#input-block-select"));
		await page.UntilAsync(() => Layer(page, "gimbals").Blocks is [_, { Button: DeviceButtonSourceDto { Button: 1 } }]);
	}

	[Fact]
	public async Task ARouteWhoseInputIsBlocked_LeadsToTheInput()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("[data-mode=gimbals]");
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Right stick']");
		await page.ClickAsync("#controls [data-control=X]");
		await page.ClickAsync("#input-block-add");
		await page.ClickAsync("#tab-routes");

		var blocked = Assert.Single(page.All("#routes-scroll .rt-row"), static row => row.Find(".rt-struck") is not null);
		await page.ClickAsync(blocked);
		Assert.Contains("Its input is blocked in this mode", page.Text("#band"), StringComparison.Ordinal);
		Assert.Equal("Unblock input", page.Text("#unblock-route"));

		await page.FocusAsync("#routes-scroll .rt-row.on .rt-note a");
		await page.PressAsync("Enter");
		Assert.Equal("X", page.One("#control-selected")["data-control"]);
		Assert.True(page.Has("#input-unblock"));
	}
}