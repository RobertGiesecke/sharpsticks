using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A modifier with a name, which several routes use: naming one, using it again, renaming, its own copy, and removing it.</summary>
public sealed class SharedModifiersPageTests
{
	private const string Select = "#curve-select";
	private const string Own = """, "modifier": { "kind": "curve", "exponent": 1.6 }""";
	private const string Blend =
		"""
		"kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.3 }, "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" } }]
		""";

	private static ProfileDocument Profile(string curves, params string[] modifiers) => Change("Shared",
		$$"""
		"curves": { {{curves}} }, "layers": [{ "id": "main" }, { "id": "aim", "name": "Aim" }], "layerControls": [],
		"routes": [ {{string.Join(", ", modifiers.Select(static (modifier, place) => AxisRoute($"{"abcd"[place]}", "right", new[] { "x", "y", "z", "rx" }[place], new[] { "x", "y", "z", "rx" }[place], more: modifier)))}} ]
		""");

	private static string Ref(string curve) => $$""", "modifier": { "kind": "ref", "curve": "{{curve}}" }""";

	private static async Task<EditorPage> OpenAsync(ProfileDocument profile, string? kinds = null)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(kinds, profile));
		await ShowAsync(page, "a");
		return page;
	}

	private static Task ShowAsync(EditorPage page, string route) => page.ClickAsync($"main [data-route={route}]");
	private static string Row(EditorPage page, string route) => page.Text($"main [data-route={route}]");
	private static string Chosen(EditorPage page, string select = Select) => page.All($"{select} option").First(option => option["value"] == page.One(select).Value).Text;
	private static string Graph(EditorPage page) => string.Join(' ', page.All("#graph path").Select(static path => path["d"]));
	private static string[] Unused(EditorPage page) => [..page.All($"{Select} optgroup").Where(static group => group["label"] == "Not used").SelectMany(static group => group.All("option")).Select(static option => option.Text)];
	private static bool CanUndo(EditorPage page) => !page.One("#undo").IsDisabled;
	private static ModifierDto? Modifier(EditorPage page, string route) => ((AxisRouteDto)page.Host.Stored("shared").Routes!.Value.Single(other => other.Id == route)).Modifier;

	private static async Task ShareAsync(EditorPage page, string name, string button = "share-modifier")
	{
		await page.ClickAsync($"#{button}");
		await page.FillAsync($"#{button}-name", name);
		await page.PressAsync("Enter");
		Assert.False(page.Has($"#{button}-name"));
	}

	[Fact]
	public async Task Sharing_AsksForAFreeName_AndIsOneStep()
	{
		await using var page = await OpenAsync(Profile("""  "old": { "kind": "curve", "name": "Pedals" } """, Own, "", ""));
		Assert.Equal(["Pedals"], Unused(page));
		Assert.False(page.Has("#make-unique"));
		Assert.False(page.Has("#shared-name"));

		await page.ClickAsync("#share-modifier");
		Assert.Equal("share-modifier-name", page.FocusedId);
		Assert.NotEqual("", page.One("#share-modifier-name").Value);
		await page.PressAsync("Escape");
		Assert.False(page.Has("#share-modifier-name"));
		Assert.Equal(("share-modifier", false), (page.FocusedId, CanUndo(page)));

		await page.ClickAsync("#share-modifier");
		foreach (var (name, problem) in new[] { ("", "Enter a name."), ("pedals", "Another shared modifier is named “pedals”.") })
		{
			await page.FillAsync("#share-modifier-name", name);
			await page.PressAsync("Enter");
			Assert.Equal(problem, page.Text("#share-modifier-name-problem"));
			Assert.True(page.One("#share-modifier-ok").IsDisabled);
		}

		var graph = Graph(page);
		await page.FillAsync("#share-modifier-name", "Stick");
		await page.PressAsync("Enter");
		Assert.Equal(("Stick", "Stick", "curve-select", graph), (Chosen(page), page.One("#shared-name").Value, page.FocusedId, Graph(page)));
		Assert.True(page.Has("#make-unique"));
		Assert.False(page.Has("#share-modifier"));
		Assert.Contains("Stick", Row(page, "a"), StringComparison.Ordinal);

		await page.ClickAsync("#undo");
		Assert.True(page.Has("#share-modifier"));
		Assert.False(CanUndo(page));
	}

	[Fact]
	public async Task UsedAgain_AChangeCountsForBoth_AndTheListOfUsesLeadsToThem()
	{
		await using var page = await OpenAsync(Profile("""  "stick": { "kind": "curve", "name": "Stick", "exponent": 1.6 } """, Ref("stick"), ""));
		var graph = Graph(page);
		await ShowAsync(page, "b");
		Assert.Equal("Used by 1 route.", page.All($"{Select} option").Single(static option => option.Text == "Stick")["title"]);

		await page.ChooseAsync(Select, "Stick");
		Assert.StartsWith("Shared, used by 2 routes", page.Text("#uses"), StringComparison.Ordinal);
		Assert.Equal(graph, Graph(page));
		await page.ClickAsync("#undo");
		Assert.Equal("Linear", Chosen(page));
		await page.ClickAsync("#redo");

		var drawn = page.One("main [data-route=a] svg path")["d"];
		await page.EnterAsync("#p-exponent", "3");
		Assert.NotEqual(drawn, page.One("main [data-route=a] svg path")["d"]);
		await ShowAsync(page, "a");
		Assert.Equal("3", page.One("#p-exponent").Value);

		await page.ClickAsync("#uses-show");
		Assert.Equal(["a", "b"], page.All("#uses-list [data-use]").Select(static use => use["data-use"]!));
		// This one is no link.
		Assert.Single(page.All("#uses-list a.q"));
		await page.ClickAsync("#uses-list [data-use=b]");
		Assert.Equal("b", page.One("main [data-route].on")["data-route"]);

		await page.ClickAsync("#make-unique");
		Assert.True(page.Has("#share-modifier"));
		Assert.StartsWith("Used only by this route", page.Text("#uses"), StringComparison.Ordinal);
		await page.UntilAsync(() => Modifier(page, "b") is CurveDto { Exponent: 3.0 });
	}

	[Fact]
	public async Task ItsName_ChangesEverywhere_UnlessItIsTaken()
	{
		await using var page = await OpenAsync(Profile("""  "stick": { "kind": "curve", "name": "Stick", "exponent": 1.6 }, "old": { "kind": "curve", "name": "Pedals" } """, Ref("stick"), Ref("stick")));

		await page.FillAsync("#shared-name", "Pedals");
		Assert.Equal("Another shared modifier is named “Pedals”.", page.Text("#shared-name-problem"));
		await page.PressAsync("Escape");
		Assert.Equal("Stick", page.One("#shared-name").Value);
		Assert.False(page.Has("#shared-name-problem"));

		await page.FillAsync("#shared-name", "Soft stick");
		await page.PressAsync("Enter");
		Assert.Equal("Soft stick", Chosen(page));
		Assert.All(["a", "b"], route => Assert.Contains("Soft stick", Row(page, route), StringComparison.Ordinal));
		await page.ClickAsync("#undo");
		Assert.Equal(("Stick", "Stick", false), (Chosen(page), page.One("#shared-name").Value, CanUndo(page)));
	}

	[Fact]
	public async Task OneThatNothingUses_CanBeRemoved_OrPicked()
	{
		await using var page = await OpenAsync(Profile("""  "stick": { "kind": "curve", "name": "Stick" }, "old": { "kind": "curve", "name": "Pedals" } """, Ref("stick"), ""));
		await ShowAsync(page, "b");

		await page.ClickAsync("#unused-shared");
		Assert.Equal(["Pedals"], page.All(".pick-row").Select(static row => row.One(".nm").Text));
		await page.PressAsync("Enter");
		Assert.False(page.Has("#unused-shared"));
		Assert.Empty(Unused(page));
		await page.ClickAsync("#undo");
		Assert.Equal(["Pedals"], Unused(page));

		await page.FocusAsync(Select);
		await page.ChooseAsync(Select, "Pedals");
		Assert.Empty(Unused(page));
		Assert.Equal(("Pedals", "curve-select"), (Chosen(page), page.FocusedId));
		await page.UntilAsync(() => Modifier(page, "b") is CurveReferenceDto { Curve: "old" });
	}

	[Fact]
	public async Task AnInheritedRoute_HasNothingToPress()
	{
		await using var page = await OpenAsync(Profile("""  "stick": { "kind": "curve", "name": "Stick" } """, Ref("stick"), Own));
		await page.ClickAsync("[data-mode=aim]");

		await ShowAsync(page, "a");
		Assert.All(["#make-unique", "#shared-name", Select], field => Assert.True(page.One(field).IsDisabled));
		await ShowAsync(page, "b");
		Assert.True(page.One("#share-modifier").IsDisabled);
	}

	/// <summary>As an import makes it.</summary>
	[Fact]
	public async Task ASharedBlend_HasItsCurvesInside_WhichCanBeSharedToo()
	{
		await using var page = await OpenAsync(Profile($$""" "auto": { {{Blend}}, "name": "X, Y, Twist", "autoName": true } """, Ref("auto"), Ref("auto"), Ref("auto")));
		Assert.Equal(("X, Y, Twist", "X, Y, Twist", "Linear"), (Chosen(page), page.One("#shared-name").Value, Chosen(page, "#side-select")));
		Assert.Equal(("Shared, used by 3 routes. Changes here apply to all of them.", "Make blend unique", "Blend | Normal | Precision | Remove blend"), (page.One("#uses").Text, page.Text("#make-unique"), page.One("#blend-curves").Parts));
		Assert.All(["#side-select", "#graph"], part => Assert.True(page.Has($".blend-inside {part}")));
		Assert.False(page.Has(".blend-inside .lever"));

		await page.EnterAsync("#p-exponent", "2");
		Assert.Equal("X, Y, Twist", Chosen(page));
		await ShowAsync(page, "c");
		Assert.Equal("2", page.One("#p-exponent").Value);
		await page.FillAsync("#shared-name", "Aim blend");
		await page.PressAsync("Enter");
		Assert.All(["a", "b", "c"], route => Assert.Contains("Aim blend", Row(page, route), StringComparison.Ordinal));
		// Now it is a name that the user has given.
		await page.UntilAsync(() => page.Host.Stored("shared").Curves!["auto"] is { Name: "Aim blend", AutoName: not true });

		await ShareAsync(page, "Middle", "share-side");
		Assert.Equal(("Middle", "Aim blend", "Middle", "side-select", "Make unique"), (Chosen(page, "#side-select"), Chosen(page), page.One("#side-name").Value, page.FocusedId, page.Text("#make-side-unique")));
		Assert.StartsWith("This curve is shared", page.Text("#side-uses"), StringComparison.Ordinal);
		await page.ClickAsync("#make-side-unique");
		Assert.True(page.Has("#share-side"));
		Assert.Equal("Aim blend", Chosen(page));
		Assert.StartsWith("Shared, used by 3", page.Text("#uses"), StringComparison.Ordinal);
		await page.ClickAsync("#undo");

		await page.ClickAsync("#make-unique");
		Assert.Equal(("Middle", "Used only by this route."), (Chosen(page, "#side-select"), page.Text("#uses")));
		await ShowAsync(page, "a");
		Assert.StartsWith("Shared, used by 2", page.Text("#uses"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task ABlendAndAnyOtherKind_CanBeSharedAndUsedAgain()
	{
		await using var page = await OpenAsync(Profile("", $$""", "modifier": { {{Blend}} }""", $$""", "modifier": { {{Blend}} }""",
			""", "modifier": { "kind": "whenPressed", "buttons": [{ "kind": "button", "device": "left", "button": 2 }], "pressed": { "kind": "curve", "max": 0.5 } }""", ""));
		Assert.Equal(("Own blend", "Share…", "Share curve…"), (Chosen(page), page.Text("#share-modifier"), page.Text("#share-side")));

		await ShareAsync(page, "Fast", "share-side");
		Assert.Equal(("Fast", "Own blend"), (Chosen(page, "#side-select"), Chosen(page)));
		await ShareAsync(page, "Aim");
		Assert.Equal(("Aim", "Aim"), (Chosen(page), page.One("#shared-name").Value));
		await ShowAsync(page, "b");
		await page.ChooseAsync(Select, "Aim");
		Assert.StartsWith("Shared, used by 2", page.Text("#uses"), StringComparison.Ordinal);
		// A side can only be a curve.
		string[] sides = [..page.All("#side-select option").Select(static option => option.Text)];
		Assert.Equal(["Linear", "Fast"], sides[..2]);
		Assert.DoesNotContain("Aim", sides);
		await page.ChooseAsync("#side-select", "Linear");
		Assert.Equal(("Linear", "Aim"), (Chosen(page, "#side-select"), Chosen(page)));

		await ShowAsync(page, "d");
		await page.ChooseAsync(Select, "Aim");
		Assert.True(page.Has("#blend-lever-0"));
		await page.ClickAsync("#undo");
		Assert.Equal("Linear", Chosen(page));

		await ShowAsync(page, "c");
		await ShareAsync(page, "Held");
		await ShowAsync(page, "d");
		await page.ChooseAsync(Select, "Held");
		Assert.True(page.Has("#stage-while"));
		Assert.StartsWith("Shared, used by 2", page.Text("#uses"), StringComparison.Ordinal);
		await page.ClickAsync("#make-unique");
		Assert.True(page.Has("#share-modifier"));
	}

	[Fact]
	public async Task OneOfOwnCode_IsEditedForAllThatUseIt()
	{
		const string time = "[data-setting=time] input";
		await using var page = await OpenAsync(Profile("", """, "modifier": { "kind": "custom", "type": "test.smooth", "values": {} }""", ""),
			"""{ "type": "test.smooth", "category": "modifier", "properties": [{ "name": "time", "value": "duration", "required": false, "default": 100, "min": 0 }] }""");
		await page.UntilAsync(() => page.Has(time));

		await ShareAsync(page, "Calm");
		Assert.Equal("Calm", Chosen(page));
		await ShowAsync(page, "b");
		await page.ChooseAsync(Select, "Calm");
		await page.EnterAsync(time, "80");
		await ShowAsync(page, "a");
		Assert.Equal("80", page.One(time).Value);
		Assert.StartsWith("Shared, used by 2", page.Text("#uses"), StringComparison.Ordinal);
		await page.ClickAsync("#make-unique");
		Assert.True(page.Has("#share-modifier"));
		Assert.True(page.Has(".custom-form"));
	}
}