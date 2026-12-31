using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Labels of a picture that have no place beside it: which one is there while inputs are used, pointed at or selected.</summary>
public sealed class LooseLabelsPageTests
{
	private static PictureZone Button(int number, double x, double y, double size = 0.03) => new() { Id = $"b{number}", X = x, Y = y, Width = size, Height = size, Button = number };

	/// <summary>More labels than both columns can hold, and two axes.</summary>
	private static readonly ImmutableArray<PictureZone> _Many =
	[
		new() { Id = "slider", X = 0.45, Y = 0.05, Width = 0.05, Height = 0.05, Axis = Axis.Slider1 },
		..Enumerable.Range(0, 28).Select(static index => Button(2 + index, 0.03 + 0.13 * (index % 7), 0.2 + 0.2 * (index / 7))),
		new() { Id = "x", X = 0.6, Y = 0.05, Width = 0.05, Height = 0.05, Axis = Axis.X },
	];

	/// <param name="isRouted">Every button has a route. A label that is short and has none stays so while its button is used.</param>
	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(ImmutableArray<PictureZone>? zones = null, string device = "Left stick", bool isRouted = true)
	{
		ImmutableArray<RouteDto> routes = isRouted
			? [..Enumerable.Range(3, 27).Select(static button => new ButtonRouteDto { Id = $"r{button}", Layer = LayerDto.MainId, Source = new DeviceButtonSourceDto { Device = "left", Button = button }, Target = new OutputButtonTargetDto { Output = "vjoy", Button = button } })]
			: [];
		var left = DevicePictures.With(Flight.Devices!["left"], [new() { Id = "p1", File = new string('a', 64) + ".webp", Name = "Front", Width = 800, Height = 600, Zones = zones ?? _Many }]);
		var host = new EditorHost(Flight with { Devices = Flight.Devices.SetItem("left", left), Routes = [..Flight.Routes!, ..routes] }).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync($"[data-pic-device='{device}']");
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);

		// Where they are at first is no move.
		run.Move("left", Axis.X, 0.0);
		run.Move("left", Axis.Slider1, 0.0);
		return (page, run);
	}

	private static string[] Loose(EditorPage page) => [..page.All(".pz").Where(static zone => zone.Find(".pz-label.loose") is not null).Select(static zone => zone["data-zone"]!)];

	/// <summary>The zones whose label without a place of its own is there now.</summary>
	private static string[] There(EditorPage page) => [..page.All(".pz").Where(static zone => zone.Find(".pz-now") is not null).Select(static zone => zone["data-zone"]!)];

	private static bool IsLit(EditorPage page, string zone) => page.One($".pz[data-zone='{zone}']").HasClass("lit");
	private static int NumberOf(string zone) => int.Parse(zone[1..], System.Globalization.CultureInfo.InvariantCulture);
	private static int[] LooseButtons(EditorPage page) => [..Loose(page).Where(static zone => zone[0] == 'b').Select(NumberOf)];

	[Fact]
	public async Task OnlyTheLastPressedButton_ShowsItsLabel_WhileItIsHeldAndTwoSecondsAfter()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		var (first, second) = (LooseButtons(page)[0], LooseButtons(page)[1]);
		Assert.Empty(There(page));

		run.Press("left", first);
		await page.UntilAsync(() => There(page) is [var there] && there == $"b{first}");
		run.Press("left", second);
		await page.UntilAsync(() => There(page) is [var there] && there == $"b{second}");
		Assert.True(IsLit(page, $"b{first}") && IsLit(page, $"b{second}"));

		await page.PassAsync(5000);
		Assert.Equal([$"b{second}"], There(page));
		run.Press("left", second, false);
		await page.PassAsync(1800);
		Assert.Equal([$"b{second}"], There(page));
		Assert.False(IsLit(page, $"b{second}"));
		await page.PassAsync(400);
		Assert.Empty(There(page));
	}

	[Fact]
	public async Task ALabelWithItsOwnPlace_TakesNoOtherAway()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		var loose = LooseButtons(page)[0];
		var own = page.All(".pz").First(static zone => zone["data-zone"]![0] == 'b' && zone.Find(".pz-label.loose") is null)["data-zone"]!;

		run.Press("left", loose);
		run.Press("left", NumberOf(own));
		await page.UntilAsync(() => IsLit(page, own));
		Assert.Equal([$"b{loose}"], There(page));
	}

	[Fact]
	public async Task AnAxis_CountsOnceItMovesClearly_AndNeverTakesTheLabelOfAButton()
	{
		// Without columns no label has a place of its own.
		var (page, run) = await OpenAsync();
		await using var _ = page;
		await page.ResizePicturesAsync(180.0, 420.0);
		var axis = Loose(page).First(static zone => zone[0] != 'b');
		var moved = axis == "x" ? Axis.X : Axis.Slider1;
		var button = LooseButtons(page)[0];

		run.Move("left", moved, 0.03);
		await page.PassAsync(300);
		Assert.Empty(There(page));
		run.Move("left", moved, 0.05);
		await page.UntilAsync(() => There(page) is [var there] && there == axis);

		run.Press("left", button);
		await page.UntilAsync(() => There(page) is [var there] && there == $"b{button}");
		run.Move("left", moved, 0.5);
		await page.UntilAsync(() => IsLit(page, axis));
		Assert.Equal([$"b{button}"], There(page));

		run.Press("left", button, false);
		await page.PassAsync(2200);
		Assert.Empty(There(page));
		run.Move("left", moved, 0.8);
		await page.UntilAsync(() => There(page) is [var there] && there == axis);
		await page.PassAsync(2200);
		Assert.Empty(There(page));
	}

	[Fact]
	public async Task ThePointer_AndTheKeyboard_ShowALabelToo()
	{
		var (page, _) = await OpenAsync();
		await using var __ = page;
		var (first, second) = ($"b{LooseButtons(page)[0]}", $"b{LooseButtons(page)[1]}");

		await page.HoverAsync($".pz[data-zone='{first}']");
		Assert.Equal([first], There(page));
		await page.HoverAsync($".pz[data-zone='{second}']");
		Assert.Equal([second], There(page));
		await page.HoverAsync((string?)null);
		Assert.Empty(There(page));

		await page.FocusAsync($".pz[data-zone='{first}']");
		await page.UntilAsync(() => There(page) is [var there] && there == first);
		await page.FocusAsync("#pic-hide");
		await page.UntilAsync(() => There(page).Length == 0);
	}

	/// <summary>The zones fill the picture, and the pane is hardly larger.</summary>
	[Fact]
	public async Task ALabelWithoutAnyPlace_IsSaidInTheLineAbove()
	{
		ImmutableArray<PictureZone> zones = [..Enumerable.Range(0, 30).Select(static index => Button(2 + index, 0.166 * (index % 6), 0.2 * (index / 6), 0.16))];
		var (page, run) = await OpenAsync(zones, isRouted: false);
		await using var _ = page;
		await page.ResizePicturesAsync(160.0, 90.0);
		var without = page.All(".pz").Where(static zone => zone.Find(".pz-label") is null).Select(static zone => zone["data-zone"]!).ToArray();
		Assert.Contains("b2", without);
		var unused = without.First(zone => page.One($".pz[data-zone='{zone}']")["aria-label"]!.EndsWith("No route", StringComparison.Ordinal));
		var before = page.Text(".pic-hidden");
		Assert.Contains("point at a zone to see its label", before, StringComparison.Ordinal);

		run.Press("left", 2);
		await page.UntilAsync(() => page.Has("#pic-used"));
		Assert.Equal("Pressed: Gimbal button → mode Gimbals", page.Text(".pic-hidden"));
		run.Press("left", NumberOf(unused));
		await page.UntilAsync(() => page.Text(".pic-hidden") == $"Pressed: Button {NumberOf(unused)}, no route");
		Assert.Empty(There(page));
		run.Press("left", NumberOf(unused), false);
		await page.PassAsync(2200);
		Assert.Equal(before, page.Text(".pic-hidden"));
	}

	[Fact]
	public async Task AnotherDevice_ChangesNothing()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;
		var button = LooseButtons(page)[0];

		run.Press("right", button);
		await page.PassAsync(300);
		Assert.Empty(There(page));
		run.Press("left", button);
		await page.UntilAsync(() => There(page).Length == 1);
	}

	[Fact]
	public void WhatIsPointedAtOrSelected_GoesFirst_OnlyWhereItNeedsTheSamePlace()
	{
		var loose = new LooseLabels();
		ImmutableArray<LooseLabel> all = [At("pointed", 0.0), At("selected", 50.0, isSelected: true), At("pressed", 20.0)];

		loose.Use("pressed");
		Assert.Equal(["selected"], There());
		all = [all[0], all[1] with { IsSelected = false }, all[2]];
		Assert.Equal(["pressed"], There());
		loose.Point("pointed", true);
		Assert.Equal(["pointed"], There());
		loose.Point("pointed", false);
		Assert.Equal(["pressed"], There());
		loose.Focus("pointed", true);
		Assert.Equal(["pointed"], There());

		// Beside each other all of them have room.
		all = [At("pointed", 0.0), At("selected", 100.0, isSelected: true), At("pressed", 200.0)];
		Assert.Equal(["pointed", "selected", "pressed"], There());

		string[] There() => [..all.Where(label => loose.IsThere(label.Id, all)).Select(static label => label.Id)];
		static LooseLabel At(string id, double x, bool isSelected = false) =>
			new(id, new PlacedLabel { Rect = new(x, 0.0, 40.0, 20.0), HasOwn = false, HasPlace = true }, isSelected, [(id, id, null)]);
	}
}
