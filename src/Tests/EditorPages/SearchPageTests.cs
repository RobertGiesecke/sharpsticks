using System.Text.Json;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The search over everything.</summary>
public sealed class SearchPageTests
{
	private static readonly string[] _Groups = ["All", "Inputs", "Outputs", "Routes", "Modes", "Macros", "Modifiers", "Devices", "Extensions", "Profiles", "Actions"];

	private static Task<EditorPage> OpenAsync() => EditorPage.OpenAsync(new EditorHost(Flight, Change("Scroll")).With(Connected));

	private static string OpenTab(EditorPage page) => page.All("button[id^=tab-].on").First().Text;
	private static string OpenGroup(EditorPage page) => page.Text(".search-tabs .on");
	private static string Mode(EditorPage page) => page.Text("#mode-tree .row.on .nm");
	private static IReadOnlyList<PageElement> Rows(EditorPage page) => page.All("#search-list .row");

	private static async Task SearchAsync(EditorPage page, string text, string group = "All")
	{
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync(text);
		await page.PressAsync([..Enumerable.Repeat("Tab", Array.IndexOf(_Groups, group))]);
	}

	[Fact]
	public async Task ShiftTwice_OpensIt_AndEscapeGivesTheFocusBack()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("main [data-route=yaw]");

		await page.PressAsync("Shift", "Shift");
		Assert.True(page.Has("#search"));
		Assert.Equal("search-text", page.FocusedId);

		await page.PressAsync("Escape");
		Assert.False(page.Has("#search"));
		Assert.Equal("routes-list", page.FocusedId);
	}

	[Theory]
	[InlineData("#mode-name")]
	[InlineData("#mode-parent")]
	[InlineData("#p-scale")]
	public async Task ItOpensFromAField_Too(string field)
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("[data-mode=landing]");
		await page.ClickAsync("main [data-route=landing-brake]");
		await page.FocusAsync(field);

		await page.PressAsync("Ctrl+k");
		Assert.True(page.Has("#search"));
		await page.PressAsync("Escape");
		Assert.Equal(field[1..], page.FocusedId);

		await page.PressAsync("Shift", "Shift");
		Assert.True(page.Has("#search"));
	}

	[Fact]
	public async Task ShiftBetweenOtherKeys_OrTooSlow_DoesNotOpenIt()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("main [data-route=yaw]");

		await page.PressAsync("Shift", "S", "Shift");
		Assert.False(page.Has("#search"));

		await page.PressAsync("Escape", "Shift");
		await page.PassAsync(2000);
		await page.PressAsync("Shift");
		Assert.False(page.Has("#search"));
	}

	[Fact]
	public async Task Tab_GoesThroughTheGroups()
	{
		await using var page = await OpenAsync();
		await page.PressAsync("Ctrl+k");

		foreach (var group in _Groups)
		{
			Assert.Equal(group, OpenGroup(page));
			await page.PressAsync("Tab");
		}

		Assert.Equal("All", OpenGroup(page));
		await page.PressAsync("Shift+Tab");
		Assert.Equal("Actions", OpenGroup(page));
	}

	[Fact]
	public async Task TheLettersFound_AreMarked_AndTheArrowsGoAround()
	{
		await using var page = await OpenAsync();
		await SearchAsync(page, "trg");

		Assert.True(page.Has("#search-list mark"));
		await page.PressAsync("ArrowUp");
		Assert.True(Rows(page)[^1].HasClass("on"));
		await page.PressAsync("ArrowDown");
		Assert.True(Rows(page)[0].HasClass("on"));
	}

	[Theory]
	[InlineData("Twist", "Inputs", "Inputs", "Twist")]
	[InlineData("Pinky", "Inputs", "Inputs", "Pinky")]
	[InlineData("Pitch", "Outputs", "Outputs", "Pitch")]
	[InlineData("Yaw", "Routes", "Routes", "Yaw")]
	[InlineData("Pedals", "Devices", "Devices", "Pedals")]
	[InlineData("vjoy", "Devices", "Devices", "vJoy 1")]
	[InlineData("Keyboard", "Devices", "Devices", "Keyboard")]
	public async Task Enter_GoesToWhatWasFound(string text, string group, string tab, string selected)
	{
		await using var page = await OpenAsync();
		await SearchAsync(page, text, group);
		await page.PressAsync("Enter");

		Assert.False(page.Has("#search"));
		Assert.Equal(tab, OpenTab(page));
		Assert.Contains(selected, page.Text(tab switch { "Routes" => ".rt-row.on", "Devices" => "#device-selected", _ => "#control-selected" }), StringComparison.Ordinal);
		if (tab == "Inputs")
		{
			Assert.Equal("controls", page.FocusedId);
		}
	}

	[Fact]
	public async Task ModesMacrosAndModifiers_AreFoundWhereTheyAre()
	{
		await using var page = await OpenAsync();

		await SearchAsync(page, "Landing", "Modes");
		await page.PressAsync("Enter");
		Assert.Equal("Landing", Mode(page));

		await page.ClickAsync("[data-mode=main]");
		await SearchAsync(page, "on entering", "Macros");
		await page.PressAsync("Enter");
		Assert.Equal("Routes", OpenTab(page));
		Assert.Equal("Landing", Mode(page));

		await SearchAsync(page, "", "Modifiers");
		await page.PressAsync("Enter");
		Assert.Equal("Modifiers", OpenTab(page));
		Assert.Equal("Precision", page.One("#shared-name").Value);
	}

	[Fact]
	public async Task AnAction_DoesWhatItsButtonDoes()
	{
		await using var page = await OpenAsync();

		await SearchAsync(page, "Show Profile", "Actions");
		await page.PressAsync("Enter");
		Assert.Equal("Profile", OpenTab(page));

		var theme = page.One("#theme")["data-theme"];
		await SearchAsync(page, "theme", "Actions");
		await page.PressAsync("Enter");
		Assert.NotEqual(theme, page.One("#theme")["data-theme"]);
	}

	/// <summary>A script can't write its setup as JSON by itself, so nothing speaks of an exported file.</summary>
	[Fact]
	public async Task TheImport_IsCalledTheSameInTheSearch()
	{
		await using var page = await OpenAsync();

		await SearchAsync(page, "Import a script", "Actions");
		await page.PressAsync("Enter");
		Assert.Equal(("Import a script or a profile…", "picker-input"), (page.One("#profile-picker [role=dialog]")["aria-label"], page.FocusedId));
		Assert.Equal("Type the path of a C# script, or choose a file", page.One("#picker-input")["placeholder"]);
		Assert.DoesNotContain("export", page.Text("#profile-picker"), StringComparison.OrdinalIgnoreCase);

		await page.PressAsync("Escape");
		await page.ClickAsync("#profile");
		Assert.Contains(page.All("#picker-list .row"), static row => row.Text.Contains("Import…", StringComparison.Ordinal) && row.Text.Contains("a C# script, a profile, or a file of another program", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData("Test mode", "Modes", "#mode-tree .row.on .nm")]
	[InlineData("My curve", "Modifiers", "#curve-select")]
	public async Task ANameThatIsNotThere_CanBeMade_AndUndone(string name, string group, string where)
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("main [data-route=roll]");

		await SearchAsync(page, name, group);
		await page.PressAsync("Enter");
		Assert.Contains(name, page.Text(where), StringComparison.Ordinal);

		await SearchAsync(page, "Undo", "Actions");
		await page.PressAsync("Enter");
		Assert.True(page.One("#undo").IsDisabled);
		Assert.False(page.One("#redo").IsDisabled);
		await page.PressAsync("Ctrl+y");
		Assert.False(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task AnotherProfile_IsOpened_AndBackOpensTheFirstAgain()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("main [data-route=yaw]");
		await page.PassAsync(2000);

		await SearchAsync(page, "scroll", "Profiles");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Text("#profile") == "Scroll");

		await page.ClickAsync("#back");
		await page.UntilAsync(() => page.Text("#profile") == "Flight");
		Assert.Equal("yaw", page.One(".rt-row.on")["data-route"]);
		await page.ClickAsync("#forward");
		await page.UntilAsync(() => page.Text("#profile") == "Scroll");
	}

	[Fact]
	public async Task TheProblems_LeadToTheirPlaces_AndDoNotSayPathsOfTheFile()
	{
		var parts = JsonDocument.Parse(ProfileJson.Write(Flight)).RootElement;
		var broken = Change("Broken",
			$$"""
			"layers": [{ "id": "main" }, { "id": "landing", "name": "Landing", "base": "gone" }, { "id": "gimbals", "name": "Gimbals" }, { "id": "gimbals-fine", "name": "Gimbals fine", "base": "gimbals" }],
			"outputs": {{parts.GetProperty("outputs").GetRawText().Replace("128", "-1", StringComparison.Ordinal)}},
			"curves": { "stick": { "kind": "ref", "curve": "nowhere" }, "precision": { "kind": "curve" } },
			"layerControls": [{ "kind": "hold", "id": "hold", "source": { "kind": "button", "device": "left", "button": 0 }, "layer": "gimbals" }]
			""");
		await using var page = await EditorPage.OpenAsync(broken);
		await page.ClickAsync("#to-fix");
		var paths = page.All(".problem").Select(static problem => problem["data-path"]!).ToArray();
		Assert.All(page.All(".problem"), static problem => Assert.False(problem.Text.Contains('[') || problem.Text.Contains("layers", StringComparison.Ordinal), problem.Text));

		var kinds = paths.DistinctBy(static path => path.Split('.', '[')[0]).ToArray();
		Assert.Superset(new HashSet<string> { "outputs", "layers", "curves", "layerControls" }, kinds.Select(static path => path.Split('.', '[')[0]).ToHashSet());
		foreach (var path in kinds)
		{
			if (!page.Has(".problem"))
			{
				await page.ClickAsync("#to-fix");
			}

			await page.ClickAsync(page.All(".problem").First(problem => problem["data-path"] == path));
			Assert.Equal(path.StartsWith("outputs", StringComparison.Ordinal) ? "Devices" : path.StartsWith("curves", StringComparison.Ordinal) ? "Modifiers" : "Routes", OpenTab(page));
		}
	}
}
