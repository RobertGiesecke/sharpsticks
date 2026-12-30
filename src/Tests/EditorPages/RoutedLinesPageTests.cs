using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>"With a route": the label of a group of inputs has only its lines with one, and the others come up while they are of use.</summary>
public sealed class RoutedLinesPageTests
{
	private static readonly string[] _Parts = ["up", "right", "down", "left", "press"];

	private static DeviceGroupDto Hat(string name, int first) => new()
	{
		Kind = DeviceGroupKind.Hat, Name = name, Parts = _Parts.Index().ToImmutableSortedDictionary(static part => part.Item, part => new GroupPartDto { Button = first + part.Index }),
	};

	private static ButtonRouteDto Route(int button) => new()
	{
		Id = $"r{button}", Layer = LayerDto.MainId, Source = new DeviceButtonSourceDto { Device = "left", Button = button }, Target = new OutputButtonTargetDto { Output = "vjoy", Button = 40 + button },
	};

	/// <summary>Three hats with five parts: the first has a zone for each and one route, the second one zone for all and one route, the third no route.</summary>
	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(string shown = "With a route")
	{
		var left = Flight.Devices!["left"] with { Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("castle", Hat("Castle", 5)).Add("thumb", Hat("Thumb hat", 14)).Add("side", Hat("Side hat", 24)) };
		ImmutableArray<PictureZone> zones =
		[
			..Enumerable.Range(0, 5).Select(static index => new PictureZone { Id = $"c{index}", X = 0.1 + 0.08 * (index % 3), Y = 0.2 + 0.1 * (index / 3), Width = 0.05, Height = 0.06, Button = 5 + index }),
			new() { Id = "thumb", X = 0.7, Y = 0.2, Width = 0.12, Height = 0.15, Group = "thumb" },
			new() { Id = "side", X = 0.7, Y = 0.7, Width = 0.12, Height = 0.15, Group = "side" },
		];
		left = DevicePictures.With(left, [new() { Id = "p1", File = new string('a', 64) + ".webp", Name = "Front", Width = 800, Height = 600, Zones = zones }]);
		var routes = Flight.Routes!.Value.RemoveAll(static route => route is ButtonRouteDto { Source: DeviceButtonSourceDto { Device: "left" } });
		var host = new EditorHost(Flight with { Devices = Flight.Devices.SetItem("left", left), Routes = [..routes, Route(6), Route(15)] }).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("[data-pic-device='Left stick']");
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		await page.ClickAsync("#pic-edit");
		await page.ChooseAsync("#labels-shown", shown);
		await page.ClickAsync("#pic-edit");
		return (page, run);
	}

	/// <summary>The lines of the labels that are there all the time.</summary>
	private static string[] Shown(EditorPage page, string group) => Lines(page, $".pz-rows.shown[data-group='{group}']");

	/// <summary>Those of the label that is there instead.</summary>
	private static string[] Instead(EditorPage page, string group) => Lines(page, $".pz-rows.loose[data-group='{group}']");

	private static string[] Lines(EditorPage page, string label) => [..page.All($"{label} .pz-row").Select(static row => row["data-part"]!)];
	private static string? Place(EditorPage page) => string.Join('\n', page.All(".pz-label.shown").Select(static label => label["style"]).Prepend(page.One(".pic-box")["style"]));

	[Fact]
	public async Task OnlyLinesWithARoute_AreInTheLabel_InThePaneAndWhileZonesAreEdited()
	{
		var (page, _) = await OpenAsync();
		await using var __ = page;
		Check();
		await page.ClickAsync("#pic-edit");
		Check();

		// Left out by choice, and not for lack of room.
		Assert.Empty(page.All(".pic-hidden"));
		await page.ChooseAsync("#labels-shown", "All");
		Assert.All((string[])["castle", "thumb", "side"], group => Assert.Equal(5, Shown(page, group).Length));

		void Check()
		{
			Assert.Equal(["right"], Shown(page, "castle"));
			Assert.Equal(["right"], Shown(page, "thumb"));
			Assert.Empty(page.All(".pz-rows[data-group='side'].shown"));
			Assert.DoesNotContain(page.All(".pz-label.shown"), static label => label.Text.Contains("No route", StringComparison.Ordinal));
			Assert.All(page.All(".pz-rows.shown"), static label => Assert.Contains("height:28px", label["style"], StringComparison.Ordinal));

			// Only one line leads to the zones of the first hat.
			Assert.Equal(["c1"], page.All(".pz[data-zone^='c']").Where(static zone => zone.Find(".pz-line") is not null).Select(static zone => zone["data-zone"]));
		}
	}

	[Fact]
	public async Task PointedAt_AllLinesAreThere_AndNothingElseMoves()
	{
		var (page, _) = await OpenAsync();
		await using var __ = page;
		var before = Place(page);

		await page.HoverAsync(".pz[data-zone='c3']");
		Assert.Equal(_Parts, Instead(page, "castle"));
		Assert.Empty(Instead(page, "thumb"));
		Assert.Equal(before, Place(page));
		await page.HoverAsync(".pz[data-zone='thumb']");
		Assert.Empty(Instead(page, "castle"));
		Assert.Equal(_Parts, Instead(page, "thumb"));
		await page.HoverAsync((string?)null);
		Assert.Empty(page.All(".pz-rows.loose"));

		await page.ClickAsync("#pic-edit");
		await page.ClickAsync(".pz[data-zone='c0']");
		Assert.Equal(_Parts, Instead(page, "castle"));
		Assert.Equal(before, Place(page));
	}

	[Theory]
	[InlineData("castle", 8, "left")]
	[InlineData("thumb", 18, "press")]
	public async Task APressedLineWithoutARoute_ComesBesideTheOthers_ForTwoSecondsMore(string group, int button, string part)
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		var before = Place(page);

		// One with a route is there already.
		run.Press("left", 6);
		await page.UntilAsync(() => page.One(".pz[data-zone='c1']").HasClass("lit"));
		Assert.Empty(page.All(".pz-rows.loose"));

		run.Press("left", button);
		await page.UntilAsync(() => Instead(page, group).Length > 0);
		Assert.Equal(["right", part], Instead(page, group).Order(StringComparer.Ordinal).OrderBy(line => line == part));
		Assert.Equal(before, Place(page));
		await page.PassAsync(3000);
		Assert.Equal(2, Instead(page, group).Length);
		run.Press("left", button, false);
		await page.PassAsync(1800);
		Assert.Equal(2, Instead(page, group).Length);
		await page.PassAsync(400);
		Assert.Empty(page.All(".pz-rows.loose"));
		Assert.Equal(before, Place(page));
	}

	[Fact]
	public async Task PointedAt_GoesBeforePressed()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		run.Press("left", 8);
		await page.UntilAsync(() => Instead(page, "castle").Length == 2);
		await page.HoverAsync(".pz[data-zone='c1']");
		Assert.Equal(_Parts, Instead(page, "castle"));
		await page.HoverAsync((string?)null);
		Assert.Equal(2, Instead(page, "castle").Length);
	}
}
