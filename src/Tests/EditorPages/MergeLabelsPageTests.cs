using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>One label for several zones of the same input: by dragging a label onto another one, and by the menu.</summary>
public sealed class MergeLabelsPageTests
{
	private static readonly ImmutableArray<PictureZone> _Zones =
	[
		new() { Id = "z1", X = 0.1, Y = 0.1, Width = 0.05, Height = 0.05, Button = 12 },
		new() { Id = "z2", X = 0.8, Y = 0.1, Width = 0.05, Height = 0.05, Button = 12 },
		new() { Id = "z3", X = 0.8, Y = 0.6, Width = 0.05, Height = 0.05, Button = 13 },
	];

	private static async Task<EditorPage> EditAsync(ImmutableArray<PictureZone>? zones = null)
	{
		var devices = EditorProfiles.Flight.Devices!;
		var picture = new DevicePicture { Id = "p1", File = $"{1:x64}.webp", Name = "Side", Width = 800, Height = 600, Zones = zones ?? _Zones };
		var page = await EditorPage.OpenAsync(EditorProfiles.Flight with { Devices = devices.SetItem("left", DevicePictures.With(devices["left"], [picture])) });
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-pic-device='Left stick']");
		await page.ClickAsync("#pic-edit");
		return page;
	}

	private static ImmutableArray<PictureZone> Stored(EditorPage page) => DevicePictures.Of(page.Host.Stored("flight").Devices!["left"])[0].Zones;
	private static int LabelsOn(EditorPage page) => page.All(".pz-label").Count;

	/// <summary>Drags the label of one zone to the middle of that of another one, without letting go.</summary>
	private static async Task DragAsync(EditorPage page, string from, string to)
	{
		// The box counts in shares of the picture, so the pointer is told as if that began at the corner of the window.
		var (_, _, width, height) = Numbers(page.One("#pic-box-p1")["style"]!);
		var (start, end) = (Middle(from), Middle(to));
		await page.PlaceAsync("#pic-box-p1", 0.0, height, width);
		await page.PointerAsync($"[data-zone={from}] .pz-label", "down", start.Y, x: start.X);
		await page.PointerAsync("#pic-box-p1", "move", (start.Y + end.Y) / 2.0, x: (start.X + end.X) / 2.0);
		await page.PointerAsync("#pic-box-p1", "move", end.Y, x: end.X);

		// The label counts from its zone.
		(double X, double Y) Middle(string id) => (Numbers(page.One($"[data-zone={id}] .pz-label")["style"]!), Stored(page).Single(zone => zone.Id == id)) is var ((x, y, wide, high), zone)
			? (zone.X * width + x + wide / 2.0, zone.Y * height + y + high / 2.0) : default;
	}

	/// <summary>The place and size in a style, whatever the properties are called.</summary>
	private static (double X, double Y, double Width, double Height) Numbers(string style)
	{
		var numbers = System.Text.RegularExpressions.Regex.Matches(style, @"-?\d+(\.\d+)?(?=px)").Select(static match => double.Parse(match.Value, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
		return (numbers[0], numbers[1], numbers[2], numbers[3]);
	}

	[Fact]
	public async Task ALabelThatIsDraggedOntoOneOfTheSameInput_IsMergedWithIt()
	{
		await using var page = await EditAsync();
		var before = page.One("[data-zone=z2] .pz-label")["style"];

		await DragAsync(page, "z1", "z2");
		Assert.Equal("Merge", page.Text(".pic-merge"));
		Assert.True(page.One("[data-zone=z2] .pz-label").HasClass("onto"));
		Assert.True(page.One("[data-zone=z1] .pz-label").HasClass("over"));

		// It holds still under the pointer.
		Assert.Equal(before, page.One("[data-zone=z2] .pz-label")["style"]);

		await page.PointerAsync("#pic-box-p1", "up", 0.0);
		Assert.Equal((2, false), (LabelsOn(page), page.Has(".pic-merge")));
		await page.UntilAsync(() => Stored(page)[0].Label is not null);
		Assert.Equal(Stored(page)[0].Label, Stored(page)[1].Label);
		Assert.True(Stored(page) is [{ LabelX: null }, { LabelX: > 0.8 }, { Label: null }]);
		Assert.Equal(3, page.All(".pz-line").Count);

		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Stored(page)[0].Label is null);
		Assert.Equal(3, LabelsOn(page));
	}

	[Fact]
	public async Task OverAnotherInput_OrAfterEscape_NothingIsMerged()
	{
		await using var page = await EditAsync();
		await DragAsync(page, "z1", "z3");
		Assert.False(page.Has(".pic-merge") || page.Has(".onto"));
		await page.PointerAsync("#pic-box-p1", "up", 0.0);
		await page.UntilAsync(() => Stored(page)[0].LabelX is not null);
		Assert.All(Stored(page), static zone => Assert.Null(zone.Label));
		await page.ClickAsync("#undo");

		await DragAsync(page, "z1", "z2");
		await page.FocusAsync("[data-zone=z1]");
		await page.PressAsync("Escape");
		Assert.False(page.Has(".pic-merge"));
		Assert.Equal(3, LabelsOn(page));
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task TheMenu_MergesAndSplits_AndOnlyOffersWhatDoesSomething()
	{
		await using var page = await EditAsync();
		await page.ClickAsync("[data-zone=z3]");
		Assert.False(page.Has("[data-menu=labels-merge]") || page.Has("[data-menu=labels-split]"));

		await page.MenuAsync("[data-zone=z1]");
		await page.ChooseInMenuAsync("Merge labels");
		Assert.Equal(2, LabelsOn(page));
		Assert.False(page.Has("[data-menu=labels-merge]"));

		// Also while nothing is edited.
		await page.ClickAsync("#pic-edit");
		await page.MenuAsync("[data-zone=z2]");
		await page.ChooseInMenuAsync("Split labels");
		Assert.Equal(3, LabelsOn(page));
	}

	[Fact]
	public async Task OneLabelForBothSidesOfAControl_HasEachLineOnce()
	{
		var parts = ImmutableSortedDictionary<string, GroupPartDto>.Empty.Add("1", new() { Button = 13 }).Add("2", new() { Button = 14 });
		var devices = EditorProfiles.Flight.Devices!;
		PictureZone[] zones = [_Zones[0] with { Button = 13 }, _Zones[0] with { Id = "z2", Y = 0.2, Button = 14 }, _Zones[1] with { Id = "z3", Button = 13 }, _Zones[1] with { Id = "z4", Y = 0.2, Button = 14 }];
		var device = devices["left"] with { Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("trigger", new() { Kind = DeviceGroupKind.Stages, Name = "Stages", Parts = parts }) };
		var picture = new DevicePicture { Id = "p1", File = $"{1:x64}.webp", Name = "Side", Width = 800, Height = 600, Zones = [..zones] };

		// Without any route one line would say it for both.
		var route = new ButtonRouteDto { Id = "r-13", Layer = "main", Source = new DeviceButtonSourceDto { Device = "left", Button = 13 }, Target = new OutputButtonTargetDto { Output = "vjoy", Button = 50 } };
		await using var page = await EditorPage.OpenAsync(EditorProfiles.Flight with { Devices = devices.SetItem("left", DevicePictures.With(device, [picture])), Routes = [..EditorProfiles.Flight.Routes!, route] });
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-pic-device='Left stick']");
		await page.ClickAsync("#pic-edit");
		Assert.Equal((2, 4), (page.All(".pz-rows").Count, page.All(".pz-row").Count));

		await page.ClickAsync("[data-zone=z4]");
		await page.ClickAsync("#labels-merge");
		Assert.Equal((1, 2), (page.All(".pz-rows").Count, page.All(".pz-row").Count));

		// Either side marks the line, and the line both of them.
		await page.ClickAsync("#pic-edit");
		await page.HoverAsync("[data-zone=z4]");
		Assert.True(page.One(".pz-row[data-part='2']").HasClass("at"));
		await page.HoverAsync(".pz-row[data-part='1']");
		Assert.Equal((true, false, true, false), (page.Has("[data-zone=z1] .pz-at"), page.Has("[data-zone=z2] .pz-at"), page.Has("[data-zone=z3] .pz-at"), page.Has("[data-zone=z4] .pz-at")));

		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.ClickAsync("#labels-split");
		Assert.Equal((0, 4), (page.All(".pz-rows").Count, LabelsOn(page)));
		Assert.All(page.All(".pz-label .pz-name"), static name => Assert.StartsWith("Stages", name.Text, StringComparison.Ordinal));
	}
}
