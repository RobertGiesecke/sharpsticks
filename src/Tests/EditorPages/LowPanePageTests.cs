using System.Collections.Immutable;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A pane that is too low for all labels: names alone, and all of their text when they are pointed at or used. And how high the pane is.</summary>
public sealed class LowPanePageTests
{
	private const string StoredHeight = "sharpsticks.pictures";

	private static DeviceGroupDto Hat(int first) => new()
	{
		Kind = DeviceGroupKind.Hat, Name = $"Hat {first}",
		Parts = ((string[])["up", "right", "down", "left", "press"]).Index().ToImmutableSortedDictionary(static part => part.Item, part => new GroupPartDto { Button = first + part.Index }),
	};

	/// <summary>Four hats on the left side of the picture, each with a route and a label that was put there by hand, and a button.</summary>
	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(double height = 260.0, double width = 560.0, bool isRouted = true)
	{
		int[] hats = [8, 14, 20, 26];
		var left = Flight.Devices!["left"] with { Groups = hats.ToImmutableSortedDictionary(static first => $"hat{first}", Hat) };
		ImmutableArray<PictureZone> zones =
		[
			..hats.Index().Select(static hat => new PictureZone { Id = $"h{hat.Item}", X = 0.1, Y = 0.05 + 0.24 * hat.Index, Width = 0.1, Height = 0.12, Group = $"hat{hat.Item}", LabelX = -0.3, LabelY = 0.24 * hat.Index }),
			new() { Id = "b2", X = 0.8, Y = 0.1, Width = 0.05, Height = 0.06, Button = 2 },
		];
		left = DevicePictures.With(left, [new() { Id = "p1", File = new string('a', 64) + ".webp", Name = "Front", Width = 800, Height = 600, Zones = zones }]);
		var routes = hats.Where(_ => isRouted).Select(static first => new ButtonRouteDto { Id = $"r{first}", Layer = LayerDto.MainId, Source = new DeviceButtonSourceDto { Device = "left", Button = first }, Target = new OutputButtonTargetDto { Output = "vjoy", Button = first } });
		var host = new EditorHost(Flight with { Devices = Flight.Devices.SetItem("left", left), Routes = [..Flight.Routes!, ..routes] }).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("[data-pic-device='Left stick']");
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		await page.ResizePicturesAsync(width, height);
		return (page, run);
	}

	private static string[] Short(EditorPage page) => [..page.All(".pz-label.short").Select(static label => label.Text)];

	/// <summary>The hats whose whole label has come up.</summary>
	private static string[] There(EditorPage page) => [..page.All(".pz-block").Where(static block => block.Find(".pz-now") is not null).Select(static block => block.Find(".pz-rows:not(.short)")!["data-group"]!)];

	[Fact]
	public async Task WithoutRoomForAllLines_TheNamesStay_AndPointingBringsTheRest()
	{
		var (page, run) = await OpenAsync(600.0, 1100.0);
		await using var _ = page;
		Assert.Empty(Short(page));
		Assert.Equal(4, page.All(".pz-rows.shown").Count);

		await page.ResizePicturesAsync(440.0, 300.0);
		var names = Short(page);
		Assert.NotEmpty(names);
		Assert.All(names, static name => Assert.StartsWith("Hat", name, StringComparison.Ordinal));
		Assert.Empty(page.All(".pic-hidden"));
		Assert.Empty(There(page));
		var before = Places();

		// The highest of them comes first, and it is the last one of those that are as high.
		var hat = int.Parse(names[^1][4..], System.Globalization.CultureInfo.InvariantCulture);
		await page.HoverAsync($".pz[data-zone='h{hat}']");
		Assert.Equal([$"hat{hat}"], There(page));
		Assert.Equal(before, Places());
		await page.HoverAsync((string?)null);
		Assert.Empty(There(page));

		// The same while an input is used, and two seconds after.
		run.Press("left", hat + 2);
		await page.UntilAsync(() => There(page) is [var there] && there == $"hat{hat}");
		Assert.Equal(before, Places());
		run.Press("left", hat + 2, false);
		await page.PassAsync(2500);
		Assert.Empty(There(page));

		// With more room nothing is left of it.
		await page.ResizePicturesAsync(1100.0, 600.0);
		Assert.Empty(Short(page));

		string[] Places() => [..page.All(".pz-label.shown").Select(static label => label["style"]!), page.One(".pic-box")["style"]!];
	}

	[Fact]
	public async Task ANameWithoutARoute_StaysAlone_WhileItsInputIsUsed()
	{
		var (page, run) = await OpenAsync(200.0, 320.0, isRouted: false);
		await using var _ = page;

		// The profile has a route for a button of hat 8 and of hat 20.
		const int hat = 26;
		Assert.Contains($"Hat {hat}", Short(page));

		run.Press("left", hat + 2);
		await page.UntilAsync(() => page.Has($".pz[data-zone='h{hat}'] .gr-sign.live"));
		Assert.Empty(There(page));
		Assert.Empty(page.All("#pic-used"));
		run.Press("left", hat + 2, false);

		await page.HoverAsync($".pz[data-zone='h{hat}']");
		Assert.Equal([$"hat{hat}"], There(page));
		Assert.Contains("No route", page.One($".pz-rows:not(.short)[data-group='hat{hat}']").Text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task WhileALabelIsDragged_TheOthersHoldStill_AndItStartsWhereItIs()
	{
		var (page, _) = await OpenAsync(260.0);
		await using var __ = page;
		await page.ClickAsync("#pic-edit");
		await page.PlaceAsync("#pic-box-p1", 0.0, 200.0, 260.0);
		var others = Others();
		var start = page.One(".pz-rows:not(.short)[data-group='hat8']")["style"]!;

		await page.PointerAsync(".pz-rows:not(.short)[data-group='hat8']", "down", 20.0, x: 20.0);
		await page.PointerAsync("#pic-box-p1", "move", 120.0, x: 24.0);
		Assert.Equal(others, Others());
		var dragged = page.One(".pz-rows:not(.short)[data-group='hat8']");
		Assert.True(dragged.HasClass("shown"));
		Assert.NotEqual(start, dragged["style"]);
		await page.PointerAsync("#pic-box-p1", "up", 120.0, x: 24.0);
		await page.UntilAsync(() => DevicePictures.Of(page.Host.Stored("flight").Devices!["left"])[0].Zones[0].LabelY > 0.1);

		string[] Others() => [..page.All(".pz-label.shown").Where(static label => label["data-group"] != "hat8" && !label.Text.StartsWith("Hat 8", StringComparison.Ordinal)).Select(static label => label["style"]!)];
	}

	[Fact]
	public async Task UntilItsEdgeIsDragged_ThePaneHasAShareOfTheWindow()
	{
		var (page, _) = await OpenAsync();
		await using var __ = page;
		Assert.Contains("max(280px, 40vh)", page.One("#pictures")["style"], StringComparison.Ordinal);

		// Folding it away changes nothing about that.
		await page.ClickAsync("#pic-hide");
		Assert.Equal("-auto", page.Local(StoredHeight));
		await page.ReloadAsync();
		Assert.True(page.One("#pictures").HasClass("hidden"));
		await page.ClickAsync("#pic-hide");
		Assert.Equal("auto", page.Local(StoredHeight));
		Assert.Contains("40vh", page.One("#pictures")["style"], StringComparison.Ordinal);

		// It starts from the height that it has.
		await page.PlaceAsync("#pictures", 400.0, 480.0, 800.0);
		await page.PointerAsync("#pictures-split", "down", 400.0);
		await page.PointerAsync("#pictures-split", "move", 380.0);
		await page.PointerAsync("#pictures-split", "up", 380.0);
		// The line with the controls that have no zone comes on top of it.
		Assert.Equal("476", page.Local(StoredHeight));
		Assert.Contains("height:500px", page.One("#pictures")["style"], StringComparison.Ordinal);
		await page.ReloadAsync();
		Assert.Contains("height:500px", page.One("#pictures")["style"], StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheDetails_CanBeMadeWider_AsFarAsTheListsKeepTheirRoom()
	{
		const string Split = "#details-split", Pane = "#details-pane", Stored = "sharpsticks.detailsWidth";
		var (page, _) = await OpenAsync();
		await using var __ = page;
		await PlaceAsync(412.0);
		await page.PointerAsync(Split, "down", 0.0, x: 1000.0);
		await page.PointerAsync(Split, "up", 0.0, x: 1000.0);
		Assert.Null(page.Local(Stored));

		await page.PointerAsync(Split, "down", 0.0, x: 1000.0);
		await page.PointerAsync(Split, "move", 0.0, x: 900.0);
		Assert.Equal("--details: 512px", page.One(Pane)["style"]);
		await page.PointerAsync(Split, "move", 0.0, x: 100.0);
		await page.PointerAsync(Split, "up", 0.0, x: 100.0);
		Assert.Equal("632", page.Local(Stored));
		await page.ReloadAsync();
		Assert.Equal("--details: 632px", page.One(Pane)["style"]);

		await PlaceAsync(412.0);
		await page.FocusAsync(Split);
		await page.PressAsync("ArrowRight");
		Assert.Equal("388", page.Local(Stored));
		Assert.True(page.One(Pane).Has("data-narrow"));
		await page.PressAsync("ArrowLeft");
		Assert.Equal("436", page.Local(Stored));
		Assert.False(page.One(Pane).Has("data-narrow"));
		await page.DoubleClickAsync(Split);
		Assert.Equal("auto", page.Local(Stored));
		Assert.Null(page.One(Pane)["style"]);

		async Task PlaceAsync(double width)
		{
			await page.PlaceAsync("#page-body", 0.0, 900.0, 1400.0);
			await page.PlaceAsync("#modes-pane", 0.0, 900.0, 288.0);
			await page.PlaceAsync(Pane, 0.0, 900.0, width, 1400.0 - width);
		}
	}
}
