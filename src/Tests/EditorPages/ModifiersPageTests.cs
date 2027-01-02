using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The tab Modifiers: what it lists, the details, and making, copying and removing one.</summary>
public sealed class ModifiersPageTests
{
	private const string Lever = """{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" } }""";

	private static string Ref(string id) => $$"""{ "kind": "ref", "curve": "{{id}}" }""";
	private static string With(string modifier) => $", \"modifier\": {modifier}";

	/// <summary>One of each kind. "stick" has two routes and the blend, "calm" a list, and nothing has "old".</summary>
	private static ProfileDocument Profile { get; } = Change("Named", $$"""
		"curves": {
		  "stick": { "kind": "curve", "name": "Stick", "exponent": 1.8, "max": 0.9 },
		  "brake": { "kind": "chain", "name": "Gentle brake", "steps": [{ "kind": "curve", "max": 0.6 }, {{Ref("calm")}}] },
		  "calm": { "kind": "smoothing", "name": "Calm", "overMs": 80 },
		  "aim": { "kind": "blended", "name": "Fine aim", "normal": { "kind": "curve" }, "precision": {{Ref("stick")}}, "factors": [{{Lever}}] },
		  "old": { "kind": "curve", "name": "Old curve", "exponent": 2.4 }
		},
		"layers": [{ "id": "main" }, { "id": "other", "name": "Other" }], "layerControls": [],
		"routes": [
		  {{AxisRoute("a", "right", "x", "x", more: With(Ref("stick")))}}, {{AxisRoute("b", "right", "y", "y", more: With(Ref("stick")))}},
		  {{AxisRoute("c", "right", "z", "z", more: With(Ref("brake")))}}, {{AxisRoute("d", "right", "rx", "rx", more: With(Ref("aim"))).Replace("\"main\"", "\"other\"", StringComparison.Ordinal)}}
		]
		""");

	private static async Task<EditorPage> OpenAsync(string? selected = null)
	{
		var page = await EditorPage.OpenAsync(Profile);
		await page.ClickAsync("#tab-modifiers");
		if (selected is not null)
		{
			await page.ClickAsync(Row(selected));
		}

		return page;
	}

	private static string Row(string id) => $"main [data-modifier={id}]";
	private static string[] Names(EditorPage page) => [..page.All("main .row.mods").Select(static row => row.All("[role=gridcell]").First().Text)];
	private static string? Selected(EditorPage page) => page.All("main .row.mods.on").SingleOrDefault()?["data-modifier"];
	private static ProfileDocument Stored(EditorPage page) => page.Host.Stored("named");
	private static ModifierDto? Modifier(EditorPage page, string route) => ((AxisRouteDto)Stored(page).Routes!.Value.Single(other => other.Id == route)).Modifier;

	[Fact]
	public async Task TheList_SaysWhatEachIs_AndWhatUsesIt()
	{
		await using var page = await OpenAsync();

		Assert.Equal(["Calm", "Fine aim", "Gentle brake", "Old curve", "Stick"], Names(page));
		Assert.Equal(
			["Calm | Smoothing | over 80 ms | 1 modifier", "Fine aim | Blend | Linear + Stick, Brake lever | 1 route", "Gentle brake | 2 steps | max 0.6, then Calm | 1 route", "Old curve | Curve | exponent 2.4 | Not used", "Stick | Curve | max 0.9, exponent 1.8 | 2 routes, 1 modifier"],
			page.All("main .row.mods").Select(static row => string.Join(" | ", row.All("[role=gridcell]").Select(static cell => cell.Text))));
		Assert.Equal(["All 5", "Used in Main 3", "Not used 1"], page.All("[data-scope]").Select(static scope => scope.Text));

		await page.PressAsync("Alt+3");
		Assert.Equal(["Old curve"], Names(page));
		await page.PressAsync("Alt+2");
		Assert.Equal(["Calm", "Gentle brake", "Stick"], Names(page));
		await page.PressAsync("Alt+1");
		await page.TypeAsync("smooth");
		Assert.Equal(["Calm"], Names(page));
		await page.PressAsync("Escape");
		Assert.Equal(5, Names(page).Length);
	}

	[Fact]
	public async Task ACurve_ChangesForAllThatUseIt_AndLeadsToThem()
	{
		await using var page = await OpenAsync("stick");

		Assert.Equal("A change here changes 3 routes.", page.Text("#modifier-changes"));
		Assert.Equal(["a", "b", "aim"], page.All("#modifier-uses [data-use]").Select(static use => use["data-use"]!));
		Assert.StartsWith("Modifier Fine aim (1 route)", page.Text("#modifier-uses [data-use=aim]"), StringComparison.Ordinal);
		Assert.False(page.Has("#curve-select"));
		await page.EnterAsync("#p-exponent", "3");
		await page.UntilAsync(() => Stored(page).Curves!["stick"] is CurveDto { Exponent: 3.0, Name: "Stick" });
		Assert.Contains("exponent 3", page.Text(Row("stick")), StringComparison.Ordinal);

		// Another modifier has its place here too.
		await page.ClickAsync("#modifier-uses [data-use=aim]");
		Assert.Equal(("aim", "Fine aim"), (Selected(page), page.One("#shared-name").Value));
		Assert.Contains("modifier=aim", page.Address, StringComparison.Ordinal);
		await page.ClickAsync("#modifier-uses [data-use=d]");
		Assert.Equal("d", page.One("main [data-route].on")["data-route"]);

		// And back with the arrow beside its name.
		await page.ClickAsync(page.All("aside .share-name a.go").Single());
		Assert.Equal("aim", Selected(page));
	}

	[Fact]
	public async Task ABlend_AndAListOfSteps_HaveTheSameEditorAsInARoute()
	{
		await using var page = await OpenAsync("aim");

		await page.ClickAsync("#tab-precision");
		Assert.Equal(("Stick", "Stick"), (page.One("#side-name").Value, page.All("#side-select option").First(option => option["value"] == page.One("#side-select").Value).Text));
		await page.ClickAsync("#make-side-unique");
		await page.UntilAsync(() => Stored(page).Curves!["aim"] is BlendedCurveDto { Name: "Fine aim", Precision: CurveDto { Name: "Stick (Fine aim)", Exponent: 1.8 } });
		await page.ClickAsync("#remove-blend");
		await page.UntilAsync(() => Stored(page).Curves!["aim"] is CurveDto { Name: "Fine aim", Exponent: null });
		Assert.Equal("aim", ((CurveReferenceDto)Modifier(page, "d")!).Curve);

		await page.ClickAsync(Row("brake"));
		Assert.Equal(2, page.All("aside .mod-step").Count);
		await page.EnterAsync("#p-max-step0", "0.7");
		await page.UntilAsync(() => Stored(page).Curves!["brake"] is ModifierChainDto { Steps: [CurveDto { Max: 0.7 }, CurveReferenceDto], Name: "Gentle brake" });
	}

	[Fact]
	public async Task TheKeys_RenameRemoveAndMake()
	{
		await using var page = await OpenAsync("old");

		await page.PressAsync("F2");
		Assert.Equal("shared-name", page.FocusedId);
		Assert.True(page.IsSelected("#shared-name"));
		await page.FillAsync("#shared-name", "Older");
		await page.PressAsync("Enter");
		Assert.Contains("Older", Names(page));

		// Nothing uses it, so nobody is asked. The next one is selected then.
		await page.FocusAsync("#modifiers-list");
		await page.PressAsync("Delete");
		Assert.DoesNotContain("Older", Names(page));
		Assert.Equal(("stick", "modifiers-list"), (Selected(page), page.FocusedId));
		await page.PressAsync("Ctrl+z");
		Assert.Contains("Older", Names(page));
		Assert.Equal("old", Selected(page));

		await page.FocusAsync("#modifiers-list");
		await page.PressAsync("Insert");
		await page.ClickAsync(page.All(".pick-row").First(static row => row.Text.StartsWith("Smoothing", StringComparison.Ordinal)));
		await page.TypeAsync("Calm");
		await page.PressAsync("Enter");
		// The name is taken, so it gets a number.
		Assert.Equal("Calm 2", page.One("#shared-name").Value);
		await page.UntilAsync(() => Stored(page).Curves!.Values.Any(static modifier => modifier is SmoothingDto { Name: "Calm 2" }));
	}

	[Fact]
	public async Task OneThatIsUsed_AsksWhatComesInstead()
	{
		await using var page = await OpenAsync("stick");

		await page.ClickAsync("#modifier-remove");
		Assert.Contains("Remove “Stick”? 2 routes and 1 other modifier use it.", page.Text("#picker"), StringComparison.Ordinal);
		await page.ClickAsync(page.All(".pick-row").First(static row => row.Text.StartsWith("Give each its own copy", StringComparison.Ordinal)));
		await page.UntilAsync(() => Stored(page).Curves is { Count: 4 });
		Assert.All(["a", "b"], route => Assert.Equal(new CurveDto { Name = "Stick", Exponent = 1.8, Max = 0.9 }, Modifier(page, route)));

		await page.ClickAsync("#undo");
		Assert.Equal("stick", Selected(page));
		await page.ClickAsync("#modifier-remove");
		await page.ClickAsync(page.All(".pick-row").First(static row => row.Text.StartsWith("Use another one", StringComparison.Ordinal)));
		// The blend has it inside, so it can't take its place.
		Assert.Equal(["None (linear)", "Calm", "Gentle brake", "Old curve"], page.All(".pick-row").Select(static row => row.One(".nm").Text));
		await page.ClickAsync(page.All(".pick-row").First(static row => row.Text.StartsWith("Old curve", StringComparison.Ordinal)));
		await page.UntilAsync(() => Modifier(page, "a") is CurveReferenceDto { Curve: "old" } && Stored(page).Curves!["aim"] is BlendedCurveDto { Precision: CurveReferenceDto { Curve: "old" } });
		await page.ClickAsync("#undo");
		Assert.True(page.One("#undo").IsDisabled);
	}

	/// <summary>Several routes have the same curve at different points at once, so there is a point only for a single one.</summary>
	[Fact]
	public async Task WhileItRuns_ThePointFollowsTheOneRouteThatIsActive()
	{
		var host = new EditorHost(Profile) { IsRunning = true };
		var run = new LiveRun(host);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-modifiers");
		await page.ClickAsync(Row("stick"));
		await page.UntilAsync(() => run.Asked.Count > 0 && run.Asked[^1].Routes.Contains("a") && run.Asked[^1].Routes.Contains("b"));

		run.Set("d", LiveRun.Axis(0.5, isActive: false));
		run.Set("a", LiveRun.Axis(0.5));
		run.Set("b", LiveRun.Axis(0.25, isActive: false));
		await page.UntilAsync(() => page.Has("#live-note"));
		Assert.False(page.Has("#modifier-several"));
		run.Set("b", LiveRun.Axis(0.25));
		await page.UntilAsync(() => page.Has("#modifier-several") && !page.Has("#live-note"));
		run.Set("a", LiveRun.Axis(0.5, isActive: false));
		await page.UntilAsync(() => page.Has("#live-note"));
		run.Set("b", LiveRun.Axis(0.25, isActive: false));
		await page.UntilAsync(() => page.Has("#sim"));
	}

	[Fact]
	public async Task TheMenu_CopiesAndGoesToARoute()
	{
		await using var page = await OpenAsync();

		Assert.Equal(["Rename [F2]", "/ Duplicate", "Go to a route that uses it (No route uses it.)", "/ Remove [Delete]"], await page.MenuAsync(Row("old")));
		await page.ChooseInMenuAsync("Duplicate");
		Assert.Equal(("Old curve 2", "shared-name"), (page.One("#shared-name").Value, page.FocusedId));
		Assert.True(page.IsSelected("#shared-name"));

		await page.MenuAsync(Row("calm"));
		await page.ChooseInMenuAsync("Go to a route that uses it");
		Assert.Equal("c", page.One("main [data-route].on")["data-route"]);
	}

	[Fact]
	public async Task TheSearch_FindsTheActions_AndALinkOpensThePart()
	{
		await using var page = await OpenAsync("stick");
		foreach (var (action, expected) in new[] { ("rename modifier", "Rename modifier…"), ("duplicate modifier", "Duplicate modifier"), ("remove modifier", "Remove modifier…"), ("new modifier", "New modifier…") })
		{
			await page.PressAsync("Ctrl+k");
			await page.TypeAsync(action);
			Assert.StartsWith(expected, page.All("#search-list .row").First().Text, StringComparison.Ordinal);
			Assert.Single(page.All("#search-list .row"), row => row.Text.StartsWith(expected, StringComparison.Ordinal));
			await page.PressAsync("Escape");
		}

		await page.ClickAsync("#tab-routes");
		await page.FollowAsync("profile=named&tab=modifiers&modifier=aim&stage=precision");
		await page.UntilAsync(() => Selected(page) == "aim");
		Assert.True(page.One("#tab-precision").HasClass("on"));
	}

	[Fact]
	public async Task WithoutAny_TheTabSaysWhereTheyComeFrom()
	{
		await using var page = await EditorPage.OpenAsync(Change("None", $$""" "curves": {}, "layers": [{ "id": "main" }], "layerControls": [], "routes": [ {{AxisRoute("a", "right", "x", "x")}} ] """));
		await page.ClickAsync("#tab-modifiers");

		Assert.StartsWith("No modifiers with a name yet.", page.Text("#modifiers-empty"), StringComparison.Ordinal);
		await page.PressAsync("Delete", "F2", "Enter", "ArrowDown");
		Assert.True(page.Has("#no-modifier"));
	}
}