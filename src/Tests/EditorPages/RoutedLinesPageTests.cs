using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>"With a route": nothing without a route has a label, whatever is done with its zone. The label of a group of inputs has only its lines with one.</summary>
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

	/// <summary>
	/// Three hats with five parts: the first has a zone for each and one route, the second one zone for all and one route, the third no route.
	/// And two single buttons, of which one has a route.
	/// </summary>
	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(string shown = "With a route", bool isTwice = false)
	{
		var left = Flight.Devices!["left"] with { Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("castle", Hat("Castle", 5)).Add("thumb", Hat("Thumb hat", 14)).Add("side", Hat("Side hat", 24)) };
		ImmutableArray<PictureZone> zones =
		[
			..Enumerable.Range(0, 5).Select(static index => new PictureZone { Id = $"c{index}", X = 0.1 + 0.08 * (index % 3), Y = 0.2 + 0.1 * (index / 3), Width = 0.05, Height = 0.06, Button = 5 + index }),
			new() { Id = "thumb", X = 0.7, Y = 0.2, Width = 0.12, Height = 0.15, Group = "thumb" },
			new() { Id = "side", X = 0.7, Y = 0.7, Width = 0.12, Height = 0.15, Group = "side" },
			new() { Id = "b30", X = 0.4, Y = 0.7, Width = 0.05, Height = 0.06, Button = 30 },
			new() { Id = "b31", X = 0.2, Y = 0.7, Width = 0.05, Height = 0.06, Button = 31 },
		];
		if (isTwice)
		{
			// The picture shows the first hat from two sides, and nothing else.
			zones = [..zones.Take(5), ..zones.Take(5).Select(static zone => zone with { Id = $"d{zone.Id[1..]}", X = zone.X + 0.5 })];
		}

		left = DevicePictures.With(left, [new() { Id = "p1", File = new string('a', 64) + ".webp", Name = "Front", Width = 800, Height = 600, Zones = zones }]);
		var routes = Flight.Routes!.Value.RemoveAll(static route => route is ButtonRouteDto { Source: DeviceButtonSourceDto { Device: "left" } });
		var host = new EditorHost(Flight with { Devices = Flight.Devices.SetItem("left", left), Routes = [..routes, Route(6), Route(15), Route(31)] }).With(Connected);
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

	private static string[] Lines(EditorPage page, string label) => [..page.All($"{label} .pz-row").Select(static row => row["data-part"]!)];

	/// <summary>All labels that can be seen at any time, with their places and lines, and the picture.</summary>
	private static string Labels(EditorPage page) => string.Join('\n', page.All(".pz-label").Select(static label => $"{label["style"]} {label.HasClass("shown")} {label.Text}")
		.Concat(page.All(".pz").Select(static zone => $"{zone["data-zone"]} {zone.All(".pz-line").Count()}")).Prepend(page.One(".pic-box")["style"]));

	private static void AssertNothingSaysNoRoute(EditorPage page) => Assert.DoesNotContain("no route", page.One("#pictures").Text, StringComparison.OrdinalIgnoreCase);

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
		Assert.All((string[])["castle", "thumb"], group => Assert.Equal(5, Shown(page, group).Length));

		// Of one that has no route at all, one line says so.
		Assert.Empty(Shown(page, "side"));
		Assert.Equal("Side hatNo route", page.Text(".pz-rows.shown[data-group='side']"));

		void Check()
		{
			Assert.Equal(["right"], Shown(page, "castle"));
			Assert.Equal(["right"], Shown(page, "thumb"));
			Assert.Empty(page.All(".pz-rows[data-group='side']"));
			Assert.Empty(page.All(".pz[data-zone='b30'] > *:is(.pz-label, .pz-line)"));
			Assert.True(page.One(".pz[data-zone='b31'] > .pz-label").HasClass("shown"));
			AssertNothingSaysNoRoute(page);
			Assert.All(page.All(".pz-rows.shown"), static label => Assert.Contains("height:28px", label["style"], StringComparison.Ordinal));

			// Only one line leads to the zones of the first hat, and means all of it.
			Assert.True(Assert.Single(page.All(".pz[data-zone^='c'] > .pz-line")).HasClass("several"));
		}
	}

	/// <summary>A part of a hat, a whole hat and a single button.</summary>
	[Theory]
	[InlineData("c3", 8)]
	[InlineData("side", 24)]
	[InlineData("b30", 30)]
	public async Task WithoutARoute_NoLabelComes_WhetherPointedAtPressedOrSelected(string zone, int button)
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		var at = $".pz[data-zone='{zone}']";
		var before = Labels(page);

		await page.HoverAsync(at);
		Check();
		await page.HoverAsync((string?)null);
		await page.FocusAsync(at);
		Check();

		run.Press("left", button);
		await page.UntilAsync(() => page.One(at).HasClass("lit") || page.Has($"{at} .live"));
		Check();
		run.Press("left", button, false);
		await page.PassAsync(3000);
		Check();

		await page.ClickAsync("#pic-edit");
		before = Labels(page);
		await page.ClickAsync(at);
		Assert.True(page.One(at).HasClass("sel"));
		Check();
		await page.HoverAsync(at);
		Check();

		// Then it is there again, with the words.
		await page.ChooseAsync("#labels-shown", "When pointed at");
		Assert.Contains("No route", page.One("#pictures").Text, StringComparison.Ordinal);

		void Check()
		{
			Assert.Equal(before, Labels(page));
			AssertNothingSaysNoRoute(page);
			Assert.False(page.Has(".pic-hidden"));
			Assert.False(page.Has(".pz-now"));
		}
	}

	[Fact]
	public async Task WithoutRoom_OnlyLabelsWithARouteCount_AndOnlyTheirInputsAreSaid()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		await page.ResizePicturesAsync(130.0, 90.0);
		var before = page.Text(".pic-hidden");
		Assert.Contains("No room for labels", before, StringComparison.Ordinal);
		foreach (var button in (int[])[8, 24, 30])
		{
			run.Press("left", button);
			await page.PassAsync(300);
			Assert.Equal(before, page.Text(".pic-hidden"));
			Assert.False(page.Has(".pz-now"));
			run.Press("left", button, false);
			await page.PassAsync(300);
		}

		run.Press("left", 31);
		await page.UntilAsync(() => page.Has("#pic-used") || page.Has(".pz[data-zone='b31'] > .pz-now"));
	}

	[Fact]
	public async Task AHatThatThePictureShowsTwice_HasALabelOnEachSide_WithEachLineOnce()
	{
		var (page, _) = await OpenAsync(isTwice: true);
		await using var __ = page;
		Assert.Equal([["right"], ["right"]], Labels());
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync(".pz[data-zone='c1']");
		await page.HoverAsync((string?)null);
		Assert.Equal([["right"], ["right"]], Labels());
		await page.ChooseAsync("#labels-shown", "All");
		Assert.Equal([_Parts, _Parts], Labels());

		string[][] Labels() => [..page.All(".pz-rows.shown").Select(static label => label.All(".pz-row").Select(static row => row["data-part"]!).ToArray())];
	}
}
