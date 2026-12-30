using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The steps of a macro and of a mode: what they can do, and their order. Dragging them needs a browser.</summary>
public sealed class StepsPageTests
{
	private const string Again = "#macro-again";

	private static async Task<EditorPage> OpenMacroAsync(ProfileDocument? profile = null)
	{
		var page = await EditorPage.OpenAsync(profile ?? Flight);
		await page.ClickAsync("main [data-route=weapon-group]");
		return page;
	}

	private static async Task<EditorPage> OpenLandingAsync()
	{
		var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("[data-mode=landing]");
		return page;
	}

	private static MacroRouteDto Macro(EditorPage page) => page.Host.Stored("flight").Routes!.Value.OfType<MacroRouteDto>().Single();
	private static LayerDto Landing(EditorPage page) => page.Host.Stored("flight").Layers!.Value.Single(static layer => layer.Id == "landing");
	private static string[] Steps(EditorPage page, string list) => [..page.All($"#macro-{list} .pick-step").Select(static step => step.Text)];
	private static string LastStep(EditorPage page, string list) => page.All($"#mode-{list} .mode-step").Last().One(".mode-text").Text;

	[Fact]
	public async Task PressedAgainWhileItRuns_IsAskedOnlyWhereSomethingWaits()
	{
		await using var page = await OpenMacroAsync();
		Assert.Contains("Pressed again while it runs", page.Text(".macro-again"), StringComparison.Ordinal);
		Assert.Equal(["Run again afterwards", "Ignore the press", "Start over"], page.All($"{Again} option").Select(static option => option.Text));
		Assert.Equal("QueueUntilDone", page.One(Again).Value);

		await page.ChooseAsync(Again, "Ignore the press");
		await page.UntilAsync(() => Macro(page).Reentry == MacroReentry.DropIfBusy);
		await page.ClickAsync("#undo");
		Assert.Equal("QueueUntilDone", page.One(Again).Value);
		await page.DoAsync("pressed again start over");
		Assert.Equal("CancelAndRestart", page.One(Again).Value);
		await page.ChooseAsync(Again, "Run again afterwards");
		// The usual one isn't written.
		await page.UntilAsync(() => page.Host.Store.Read("flight")?.Contains("reentry", StringComparison.Ordinal) == false);

		foreach (var list in new[] { "press", "release" })
		{
			await page.ClickAsync($"#macro-{list}-0 [aria-label='Remove step']");
		}

		Assert.False(page.Has(Again));
	}

	[Fact]
	public async Task ItsName_IsTypedOnce_AndSaidEverywhere()
	{
		await using var page = await OpenMacroAsync();
		Assert.Equal("2 steps", page.One("#route-name")["placeholder"]);
		Assert.Contains("/ Rename [F2]", await page.MenuAsync("main [data-route=weapon-group]"), StringComparer.Ordinal);
		await page.PressAsync("Escape");

		await page.PressAsync("F2");
		Assert.Equal("route-name", page.FocusedId);
		await page.EnterAsync("#route-name", "Hold for gimbals");
		await page.UntilAsync(() => Macro(page).Name == "Hold for gimbals");
		Assert.Contains("Hold for gimbals", page.Text("main [data-route=weapon-group]"), StringComparison.Ordinal);
		Assert.Contains("2 steps", page.Text("main [data-route=weapon-group]"), StringComparison.Ordinal);

		await page.DoAsync("rename this route");
		Assert.Equal("route-name", page.FocusedId);

		// One step back, and the steps stand for the name again.
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Macro(page).Name is null);
		Assert.Equal(string.Empty, page.One("#route-name").Value ?? string.Empty);

		await page.EnterAsync("#route-name", "Gimbals");
		await page.EnterAsync("#route-name", "  ");
		await page.UntilAsync(() => Macro(page).Name is null);
	}

	/// <summary>With or without a name: the name is typed where the route is set, and Back returns.</summary>
	[Theory]
	[InlineData("F2", null)]
	[InlineData("F2", "Hold for gimbals")]
	[InlineData("menu", null)]
	[InlineData("search", "Hold for gimbals")]
	public async Task AnInheritedOne_IsRenamedWhereItIsSet(string way, string? name)
	{
		await using var page = await OpenMacroAsync();
		if (name is not null)
		{
			await page.EnterAsync("#route-name", name);
			await page.UntilAsync(() => Macro(page).Name == name);
		}

		await page.ClickAsync("[data-mode=landing]");
		await page.ClickAsync("main [data-route=weapon-group]");
		await page.PassAsync(2000);
		Assert.True(page.One("#route-name").IsDisabled);
		Assert.EndsWith("It is set in Main and can be renamed there. (F2)", page.One("#route-name")["title"], StringComparison.Ordinal);
		Assert.DoesNotContain("(F2)", page.One("#nmIn")["title"], StringComparison.Ordinal);

		switch (way)
		{
			case "F2":
				await page.PressAsync("F2");
				break;
			case "menu":
				Assert.Contains("/ Rename [F2]", await page.MenuAsync("main [data-route=weapon-group]"), StringComparer.Ordinal);
				await page.ClickAsync(page.All("#menu [role=menuitem]").Single(static entry => entry.Text.Contains("Rename", StringComparison.Ordinal)));
				break;
			default:
				await page.DoAsync("rename this route");
				break;
		}

		await page.UntilAsync(() => page.FocusedId == "route-name");
		Assert.Equal("Main", page.Text("#mode-tree .row.on .nm"));
		Assert.Equal("weapon-group", page.One(".rt-row.on")["data-route"]);
		Assert.False(page.One("#route-name").IsDisabled);

		await page.ClickAsync("#back");
		Assert.Equal("Landing", page.Text("#mode-tree .row.on .nm"));
		Assert.Equal("weapon-group", page.One(".rt-row.on")["data-route"]);
	}

	[Fact]
	public async Task TheKeys_MoveAndCopyAStep()
	{
		await using var page = await OpenMacroAsync(Change("Two", """
			"routes": [{
			  "kind": "macro", "id": "weapon-group", "layer": "main", "source": { "kind": "button", "device": "right", "button": 18 },
			  "onPress": [{ "kind": "press", "output": "vjoy", "button": 71 }, { "kind": "press", "output": "vjoy", "button": 72 }],
			  "onRelease": [{ "kind": "release", "output": "vjoy", "button": 72 }, { "kind": "release", "output": "vjoy", "button": 71 }]
			}]
			"""));
		var before = Steps(page, "press");

		await page.FocusAsync("#macro-press-1-grip");
		await page.PressAsync("Alt+ArrowUp");
		Assert.Equal("macro-press-0-grip", page.FocusedId);
		Assert.Equal([before[1], before[0], ..before[2..]], Steps(page, "press"));
		await page.PressAsync("Ctrl+d");
		Assert.Equal(before.Length + 1, Steps(page, "press").Length);

		await page.ClickAsync("#undo");
		await page.ClickAsync("#undo");
		Assert.Equal(before, Steps(page, "press"));
	}

	[Fact]
	public async Task AStep_CanMoveTheMouse()
	{
		await using var page = await OpenLandingAsync();
		await page.ClickAsync("#mode-enter-add");
		var offered = await page.OfferedAsync("move the mouse");
		Assert.Contains(offered, static row => row.StartsWith("Move the mouse", StringComparison.Ordinal) && !row.StartsWith("Move the mouse to a place", StringComparison.Ordinal));
		Assert.Contains(offered, static row => row.StartsWith("Move the mouse to a place", StringComparison.Ordinal));

		await page.FillAsync("#picker-text", "Move the mouse");
		await page.PressAsync("Enter");
		Assert.Contains("how far", page.Question(), StringComparison.Ordinal);
		Assert.Empty(await page.OfferedAsync("abc"));
		await page.AnswerAsync("40 -10");
		Assert.Equal("40 right, 10 up", LastStep(page, "enter"));
		await page.UntilAsync(() => Landing(page).OnActivated!.Value[^1] is MoveMouseDto { Dx: 40, Dy: -10 });

		var step = page.All("#mode-enter .mode-step").Count - 1;
		await page.ClickAsync($"#mode-enter-{step}-what");
		Assert.Equal("40 -10", page.One("#picker-text").Value);
		await page.AnswerAsync("0 25");
		Assert.Equal("25 down", LastStep(page, "enter"));
		Assert.NotNull(page.One($"#mode-enter-{step}").Find("a"));

		await page.ClickAsync("#mode-leave-add");
		await page.FillAsync("#picker-text", "Move the mouse to a place");
		await page.PressAsync("Enter");
		Assert.Contains("percent", page.Question(), StringComparison.Ordinal);
		Assert.Empty(await page.OfferedAsync("150 50"));
		await page.AnswerAsync("50 25");
		Assert.Equal("50% across, 25% down", LastStep(page, "leave"));
		await page.UntilAsync(() => Landing(page).OnDeactivated!.Value[^1] is MoveMouseToDto { X: 0.5, Y: 0.25 });
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task AStep_CanGoToTheNextOfSeveralModes_AlsoToANewOne()
	{
		await using var page = await OpenLandingAsync();
		await page.ClickAsync("#mode-enter-add");
		await page.FillAsync("#picker-text", "next of several");
		await page.PressAsync("Enter");
		Assert.Contains("Choose the first", page.Question(), StringComparison.Ordinal);
		await page.FillAsync("#picker-text", "Gimbals fine");
		await page.PressAsync("Enter");
		var offered = await page.OfferedAsync("");
		Assert.StartsWith("Done: switch Gimbals fine on and off", offered[0], StringComparison.Ordinal);
		Assert.DoesNotContain(offered[1..], static row => row.StartsWith("Gimbals fine", StringComparison.Ordinal));
		await page.FillAsync("#picker-text", "Landing");
		await page.PressAsync("Enter");
		Assert.StartsWith("Done: Gimbals fine, then Landing, then the first again", (await page.OfferedAsync(""))[0], StringComparison.Ordinal);
		await page.PressAsync("Enter");
		Assert.Equal("Gimbals fine, Landing", LastStep(page, "enter"));
		await page.UntilAsync(() => Landing(page).OnActivated!.Value[^1] is CycleLayersActionDto { Layers: ["gimbals-fine", "landing"] });

		await page.ClickAsync("#mode-leave-add");
		await page.AnswerAsync("next of several", "Brand new", "");
		Assert.Equal("Brand new", LastStep(page, "leave"));
		Assert.Contains(page.All("#mode-tree [data-mode]"), static row => row.Text.StartsWith("Brand new", StringComparison.Ordinal));
		await page.ClickAsync("#undo");
		Assert.DoesNotContain(page.All("#mode-tree [data-mode]"), static row => row.Text.StartsWith("Brand new", StringComparison.Ordinal));
		Assert.False(page.Has("#to-fix"));
	}

	[Fact]
	public async Task AMacro_HasTheSameSteps()
	{
		await using var page = await OpenMacroAsync();

		await page.ClickAsync("#macro-press-add");
		await page.AnswerAsync("Move the mouse", "5 5");
		Assert.Contains("5 right, 5 down", Steps(page, "press")[^1], StringComparison.Ordinal);
		await page.ClickAsync("#macro-press-add");
		await page.AnswerAsync("next of several", "Landing", "");
		Assert.StartsWith("Switch modeLanding", Steps(page, "press")[^1], StringComparison.Ordinal);
	}
}