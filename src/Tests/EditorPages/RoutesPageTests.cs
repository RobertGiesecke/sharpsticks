using Microsoft.AspNetCore.Components.Web;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The list of routes in the editor: selecting, filtering, deleting and overriding with the mouse and the keys.</summary>
public sealed class RoutesPageTests
{
	private static string[] Rows(EditorPage page) => [..page.All("#routes-scroll .rt-row").Select(static row => row["data-route"]!)];
	private static string? Selected(EditorPage page) => page.All("#routes-scroll .rt-row.on").SingleOrDefault()?["data-route"];
	private static string Row(string route) => $"[data-route={route}]";

	private static async Task<EditorPage> OpenLandingAsync()
	{
		var page = await EditorPage.OpenAsync(EditorProfiles.Flight);
		await page.ClickAsync("[data-mode=landing]");
		return page;
	}

	[Fact]
	public async Task TheFirstPage_ShowsTheRoutesOfMain_AndTakesTheKeys()
	{
		await using var page = await EditorPage.OpenAsync(EditorProfiles.Flight);

		Assert.Equal("Main", page.Text("#routes-mode"));
		Assert.Equal("11 routes", page.Text("#routes-count"));
		Assert.Equal(11, Rows(page).Length);
		Assert.Equal("routes-list", page.FocusedId);
	}

	[Fact]
	public async Task AMode_ShowsItsOwnRoutesAndTheInheritedOnes()
	{
		await using var page = await OpenLandingAsync();

		Assert.Equal("Landing", page.Text("#routes-mode"));
		Assert.Equal(["landing-brake", "landing-fire", "landing-yaw"], page.All("#routes-scroll .rt-row:not(.inh)").Select(static row => row["data-route"]).Order());
		Assert.Contains("replaced from Main", page.Text(Row("landing-yaw")), StringComparison.Ordinal);
		Assert.True(page.One(Row("roll")).HasClass("inh"));
		Assert.False(page.Has(Row("yaw")));
	}

	[Fact]
	public async Task AClick_SelectsTheRoute_AndTheArrowsGoOnFromThere()
	{
		await using var page = await OpenLandingAsync();

		await page.ClickAsync(Row("landing-yaw"));
		Assert.Equal("landing-yaw", Selected(page));
		Assert.Equal("routes-list", page.FocusedId);

		await page.PressAsync("ArrowDown");
		Assert.NotEqual("landing-yaw", Selected(page));
		await page.PressAsync("ArrowUp");
		Assert.Equal("landing-yaw", Selected(page));
	}

	[Fact]
	public async Task TheArrows_GoAroundAtBothEnds()
	{
		await using var page = await OpenLandingAsync();
		await page.ClickAsync(Row("landing-yaw"));

		await page.PressAsync("Home");
		Assert.Equal(Rows(page)[0], Selected(page));
		await page.PressAsync("ArrowUp");
		Assert.Equal(Rows(page)[^1], Selected(page));
		await page.PressAsync("ArrowDown");
		Assert.Equal(Rows(page)[0], Selected(page));
	}

	[Fact]
	public async Task Typing_FiltersTheRoutes_AndBackspaceAndEscapeTakeItBack()
	{
		await using var page = await OpenLandingAsync();
		await page.ClickAsync(Row("landing-yaw"));
		var all = Rows(page);

		await page.TypeAsync("yaw");
		Assert.Equal("Filter: yaw", page.Text("#routes-filter"));
		Assert.Equal(["landing-yaw"], Rows(page));
		await page.PressAsync("Backspace");
		Assert.Equal("Filter: ya", page.Text("#routes-filter"));
		await page.PressAsync("Escape");
		Assert.False(page.Has("#routes-filter"));
		Assert.Equal(all, Rows(page));
	}

	[Fact]
	public async Task TheFilter_MarksTheLettersItHasFound_AndClearShowsAllAgain()
	{
		await using var page = await OpenLandingAsync();
		await page.ClickAsync(Row("landing-yaw"));
		var all = Rows(page);

		await page.TypeAsync("twya");
		Assert.Equal(["landing-yaw"], Rows(page));
		Assert.Equal("TwYa", string.Concat(page.All("#routes-scroll mark").Select(static mark => mark.Text)), ignoreCase: true);
		await page.ClickAsync("#routes-clear");
		Assert.Equal(all, Rows(page));
		Assert.Equal("routes-list", page.FocusedId);
	}

	[Fact]
	public async Task AFilterThatFindsNothing_SaysSo()
	{
		await using var page = await OpenLandingAsync();
		await page.ClickAsync(Row("landing-yaw"));

		await page.TypeAsync("zzz");

		Assert.Empty(Rows(page));
		Assert.Equal("Nothing contains “zzz”. Esc clears the filter.", page.Text("#routes-none"));
	}

	[Fact]
	public async Task Delete_OfAnOwnRoute_BringsBackTheInheritedOne_AndUndoTheOwn()
	{
		await using var page = await OpenLandingAsync();
		await page.ClickAsync(Row("landing-yaw"));

		await page.PressAsync("Delete");
		Assert.Equal("yaw", Selected(page));
		Assert.False(page.Has(Row("landing-yaw")));
		await page.PressAsync(new KeyboardEventArgs { Key = "z", Code = "KeyZ", CtrlKey = true });
		Assert.True(page.Has(Row("landing-yaw")));
	}

	[Fact]
	public async Task Delete_DoesNothingToAnInheritedRoute()
	{
		await using var page = await OpenLandingAsync();
		var all = Rows(page);

		await page.ClickAsync(Row("seesaw"));
		await page.PressAsync("Delete");

		Assert.Equal(all, Rows(page));
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task F2_GoesToTheNameOfTheInput()
	{
		await using var page = await OpenLandingAsync();

		await page.ClickAsync(Row("seesaw"));
		await page.PressAsync("F2");

		Assert.Equal("input", page.One("aside :focus")["data-r"]);
	}

	[Fact]
	public async Task F2_WithoutASelection_DoesNothing()
	{
		await using var page = await EditorPage.OpenAsync(EditorProfiles.WithButtons(200));

		await page.PressAsync("F2");

		Assert.Null(Selected(page));
		Assert.Equal("routes-list", page.FocusedId);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task EnterAndADoubleClick_OverrideAnInheritedRouteInThisMode(bool isDoubleClick)
	{
		await using var page = await OpenLandingAsync();

		if (isDoubleClick)
		{
			await page.DoubleClickAsync(Row("roll"));
		}
		else
		{
			await page.ClickAsync(Row("roll"));
			await page.PressAsync("Enter");
		}

		Assert.Equal("Landing", page.Text("#routes-mode"));
		Assert.False(page.Has(Row("roll")));
		var own = page.One("#routes-scroll .rt-row.on");
		Assert.False(own.HasClass("inh"));
		Assert.Contains("replaced from Main", own.Text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ABlockedInput_SaysOnlyWhere_AndTheRestInItsTooltip()
	{
		await using var page = await EditorPage.OpenAsync(EditorProfiles.Flight with
		{
			Name = "Blocked",
			Layers = [..EditorProfiles.Flight.Layers!.Value.Select(static layer => layer.Id == "gimbals" ? layer with { Blocks = [new() { Axis = new DeviceAxisSourceDto { Device = "right", Axis = Axis.Z } }] } : layer)],
		});
		await page.ClickAsync("[data-mode=gimbals]");

		var note = page.One($"{Row("yaw")} .rt-note");
		Assert.Contains("Blocked", page.Text(Row("yaw")), StringComparison.Ordinal);
		Assert.Equal(("in Gimbals", "The input is blocked in Gimbals"), (note.Text, note["title"]));
		Assert.Equal("The input is blocked in Gimbals", note.One("a")["aria-label"]);
	}

	[Fact]
	public async Task NamesThatBeginTheSame_LeaveThatOut_AlsoInAFilteredList()
	{
		await using var page = await EditorPage.OpenAsync(EditorProfiles.Flight);
		await page.ClickAsync("[data-mode=gimbals]");

		Assert.Equal(["Gimbal X", "Gimbal Y", "Mouse X", "Mouse Y", "Thumb horizontal", "Thumb vertical"], Cuts());

		// The other one is hidden, and the name looks as before.
		await page.PressAsync([.."horizontal".Select(static letter => letter.ToString())]);
		Assert.Contains("Thumb horizontal", Cuts());

		IEnumerable<string> Cuts() => page.All("#routes-scroll .cut").Select(static cut => cut.Text).Order(StringComparer.Ordinal);
	}

	[Fact]
	public async Task TheKeys_ReachEveryRowOfALongList()
	{
		await using var page = await EditorPage.OpenAsync(EditorProfiles.WithButtons(200));

		await page.PressAsync("End");
		Assert.Equal("b199", Selected(page));
		await page.PressAsync("ArrowDown");
		Assert.Equal("b0", Selected(page));
		await page.PressAsync([..Enumerable.Repeat("ArrowDown", 30)]);
		Assert.Equal("b30", Selected(page));
		await page.PressAsync("PageDown");
		Assert.Equal("b40", Selected(page));
	}
}
