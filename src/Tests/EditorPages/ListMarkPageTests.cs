using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The marks of inputs and outputs in pickers and in the search.</summary>
public sealed class ListMarkPageTests
{
	private const string Bar = ".live-bar";
	private const string Dot = ".live-dot";
	private const string Nothing = "nothing";

	private static async Task<(EditorPage Page, LiveInputs Live)> OpenAsync()
	{
		var host = new EditorHost(EditorProfiles.Flight).With(EditorProfiles.Connected);
		var live = new LiveInputs(host.Store);
		live.Move("right", Axis.Z, 0.0);
		host.Services = host.Services with { Telemetry = live };
		return (await EditorPage.OpenAsync(host), live);
	}

	private static PageElement Row(EditorPage page, string list, string name) => page.All($"{list} .row").First(row => row.One(".nm").Text == name);

	/// <summary>The mark that lies over a row. It has to be at the height that the row has with the headings above it.</summary>
	private static PageElement? MarkOf(PageElement row)
	{
		var lines = row.Parent!.Children.Where(static line => line.Matches(".row, .pick-head, .search-head")).ToList();
		var at = lines.FindIndex(line => line.Path == row.Path);
		var headings = lines.Take(at).Count(static line => !line.Matches(".row"));
		return row.Parent.All(".list-mark").SingleOrDefault(mark => mark["style"] == $"top:{(at - headings) * 28 + headings * 27}px");
	}

	private static string Mark(PageElement row) => MarkOf(row) is { } mark ? ((string[])[Bar, Dot]).Single(kind => mark.Find(kind) is not null) : Nothing;

	[Fact]
	public async Task InAPicker_InputsHaveTheirs_AndOtherLinesKeepTheRoom()
	{
		var (page, live) = await OpenAsync();
		await using var _ = page;
		await page.ClickAsync("#route-add");
		await page.TypeAsync("t");

		Assert.Equal((Bar, Dot), (Mark(Row(page, "#pick-list", "Twist")), Mark(Row(page, "#pick-list", "Trigger"))));
		Assert.Equal(Nothing, Mark(page.All("#pick-list .row").First(static row => row.One(".nm").Text.StartsWith("New input", StringComparison.Ordinal))));

		await page.UntilAsync(() => live.GivesControls);
		live.Move("right", Axis.Z, 0.5);
		await page.UntilAsync(() => MarkOf(Row(page, "#pick-list", "Twist"))?.Find($"{Bar} i")?["style"]?.Contains("scaleX(0.25)") == true);

		await page.PressAsync("Escape");
		await page.UntilAsync(() => !live.GivesControls);
	}

	[Fact]
	public async Task OnlyTheRowsInView_HaveThem()
	{
		var (page, _) = await OpenAsync();
		await using var closing = page;
		await page.ClickAsync("#route-add");
		await page.TypeAsync("button");

		var marks = page.All("#pick-list .row").Select(Mark).ToList();
		Assert.True(marks.Count > 45, $"{marks.Count} rows");
		Assert.DoesNotContain(Nothing, marks[..14]);
		Assert.All(marks[40..], static mark => Assert.Equal(Nothing, mark));
	}

	[Fact]
	public async Task Scrolling_MovesThem_AndMakesNothingNew()
	{
		var (page, _) = await OpenAsync();
		await using var closing = page;
		await page.ClickAsync("#route-add");
		await page.TypeAsync("button");
		var made = page.Made.Values.Sum();

		await page.ScrollAsync("#pick-list", 30 * 28.0);
		var marks = page.All("#pick-list .row").Select(Mark).ToList();
		Assert.All(marks[..20], static mark => Assert.Equal(Nothing, mark));
		Assert.All(marks[30..44], static mark => Assert.Equal(Dot, mark));

		await page.ScrollAsync("#pick-list", 0.0);
		Assert.All(page.All("#pick-list .row").Take(14).Select(Mark), static mark => Assert.Equal(Dot, mark));
		Assert.Equal(made, page.Made.Values.Sum());
	}

	[Fact]
	public async Task OutputsHaveThemToo_AndAListWithoutEither_HasNoRoomForThem()
	{
		var (page, _) = await OpenAsync();
		await using var closing = page;
		await page.ClickAsync("main [data-route=yaw]");
		await page.ClickAsync("#origin-out");
		Assert.Equal(Bar, Mark(Row(page, "#pick-list", "Yaw")));
		Assert.True(page.One("#pick-list").HasClass("with-marks"));

		await page.PressAsync("Escape");
		await page.ClickAsync("main [data-route=weapon-group]");
		await page.ClickAsync("#macro-press-add");
		await page.TypeAsync("enter a mode");
		Assert.Equal(Nothing, Mark(page.One("#pick-list .row")));
		await page.PressAsync("Enter");
		Assert.Equal("Main", page.Text("#pick-list .row .nm"));
		Assert.False(page.One("#pick-list").HasClass("with-marks"));
		Assert.False(page.Has("#pick-list .list-marks"));
	}

	[Fact]
	public async Task InTheSearch_InputsAndOutputsHaveThem_AndRoutesDoNot()
	{
		var (page, live) = await OpenAsync();
		await using var _ = page;
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("twist");

		var twist = page.All("#search-list .row").Select(static row => (Mark(row), row.All(".nm").First().Text)).ToList();
		Assert.Contains((Bar, "Twist"), twist);
		Assert.Contains(twist, static row => row.Item1 == Nothing);
		await page.UntilAsync(() => live.GivesControls);
		live.Move("right", Axis.Z, 0.5);
		await page.UntilAsync(() => MarkOf(Row(page, "#search-list", "Twist"))!.Find($"{Bar} i") is not null);
	}
}