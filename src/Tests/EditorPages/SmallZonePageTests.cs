using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A zone for a whole control without room for all of its symbols: it shows the one of the part that is used, or that the pointer is on, or that is selected.</summary>
public sealed class SmallZonePageTests
{
	private const string Sign = "[data-zone=z1] .pz-only .pz-sign";

	private static readonly PictureZone _Zone = new() { Id = "z1", X = 0.5, Y = 0.5, Width = 0.05, Height = 0.05, Group = "castle" };

	private static DeviceGroupDto Buttons(DeviceGroupKind kind, params (string Part, int Button)[] parts) => new()
	{
		Kind = kind, Name = "Castle", Parts = parts.ToImmutableSortedDictionary(static part => part.Part, static part => new GroupPartDto { Button = part.Button }),
	};

	private static readonly DeviceGroupDto _Hat = Buttons(DeviceGroupKind.Hat, ("up", 16), ("right", 18), ("down", 17), ("left", 19), ("press", 22));

	private static readonly DeviceGroupDto _Stick = new()
	{
		Kind = DeviceGroupKind.Thumbstick, Name = "Stick",
		Parts = ImmutableSortedDictionary<string, GroupPartDto>.Empty
			.Add("x", new() { Axis = Axis.X }).Add("y", new() { Axis = Axis.Y }).Add("twist", new() { Axis = Axis.Z }).Add("press", new() { Button = 22 }),
	};

	/// <summary>Opens the page with one zone.</summary>
	/// <param name="side">How many pixels the zone is wide and high.</param>
	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(DeviceGroupDto group, double side = 14.0)
	{
		var right = Flight.Devices!["right"] with { Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("castle", group) };
		var picture = new DevicePicture { Id = "p1", File = new string('a', 64) + ".webp", Name = "Front", Width = 600, Height = 600, Zones = [_Zone] };
		var host = new EditorHost(Flight with { Devices = Flight.Devices.SetItem("right", DevicePictures.With(right, [picture])) }).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		await page.UntilAsync(() => page.Has(".pz.whole") && run.Asked is [.., { Controls: true }]);

		// The label has its place beside the picture, so how large that gets is found by trying.
		var pane = side / _Zone.Width;
		for (var size = pane; size < 4.0 * pane; size += 1.0)
		{
			await page.ResizePicturesAsync(size + 400.0, size);
			if (SideOf(page) >= side)
			{
				break;
			}
		}

		Assert.Equal(side, SideOf(page), 0.2);
		return (page, run);
	}

	private static double SideOf(EditorPage page)
	{
		var style = page.One(".pic-box")["style"]!;
		var width = style[(style.IndexOf("width:", StringComparison.Ordinal) + 6)..];
		return double.Parse(width[..width.IndexOf("px", StringComparison.Ordinal)], CultureInfo.InvariantCulture) * _Zone.Width;
	}

	/// <summary>The symbol that is there, and whether it is for a press, for the pointer or for what is selected.</summary>
	private static string? Shown(EditorPage page) => page.All(Sign) is [var sign] ? $"{sign["data-part"]} {(sign.HasClass("live") ? "live" : sign.HasClass("at") ? "at" : sign.HasClass("cur") ? "cur" : null)}" : null;

	[Fact]
	public async Task AtRest_ItIsEmpty_AndTheLastPressedPart_ShowsItsSymbol()
	{
		var (page, run) = await OpenAsync(_Hat);
		await using var _ = page;
		Assert.True(page.One("[data-zone=z1]").HasClass("no-sign"));
		Assert.Null(Shown(page));

		run.Press("right", 18);
		await page.UntilAsync(() => Shown(page) == "right live");
		run.Press("right", 16);
		await page.UntilAsync(() => Shown(page) == "up live");

		// The one before is still held.
		run.Press("right", 16, false);
		await page.UntilAsync(() => Shown(page) == "right live");
		run.Press("right", 22);
		await page.UntilAsync(() => Shown(page) == "press live");
		run.Press("right", 18, false);
		run.Press("right", 22, false);
		await page.UntilAsync(() => Shown(page) is null);
	}

	[Fact]
	public async Task AShortPress_CanBeSeen_AlsoWhileAnotherPartIsHeld()
	{
		var (page, run) = await OpenAsync(_Hat);
		await using var _ = page;

		run.Press("right", 18);
		await page.UntilAsync(() => Shown(page) == "right live");
		run.Press("right", 16);
		run.Press("right", 16, false);
		await page.UntilAsync(() => Shown(page) == "up live");
		await page.UntilAsync(() => Shown(page) == "right live");
	}

	[Theory]
	[InlineData(7.0, 1.0, "up")]
	[InlineData(13.0, 7.0, "right")]
	[InlineData(7.0, 13.0, "down")]
	[InlineData(1.0, 7.0, "left")]
	[InlineData(7.0, 7.0, "press")]
	public async Task ThePointer_ShowsThePart_ThatAClickTakes(double x, double y, string part)
	{
		var (page, _) = await OpenAsync(_Hat);
		await using var _ = page;
		await page.PlaceAsync("[data-zone=z1]", 0.0, 14.0, 14.0);

		await page.PointAtAsync("[data-zone=z1]", x, y);
		Assert.Equal($"{part} at", Shown(page));
		await page.ClickAtAsync("[data-zone=z1]", x, y);
		Assert.Equal($"Button {_Hat.Parts![part].Button}", page.One("#controls .row.ctl.on")["data-control"]);
	}

	[Fact]
	public async Task APress_GoesBeforeThePointer_WhichHasNoPartWhileZonesAreEdited()
	{
		var (page, run) = await OpenAsync(_Hat);
		await using var _ = page;
		await page.PlaceAsync("[data-zone=z1]", 0.0, 14.0, 14.0);
		await page.HoverAsync("[data-zone=z1]");
		await page.PointAtAsync("[data-zone=z1]", 7.0, 1.0);
		Assert.Equal("up at", Shown(page));

		run.Press("right", 19);
		await page.UntilAsync(() => Shown(page) == "left live");
		run.Press("right", 19, false);
		await page.UntilAsync(() => Shown(page) == "up at");
		await page.HoverAsync((string?)null);
		Assert.Null(Shown(page));

		// A click selects the whole zone then.
		await page.ClickAsync("#pic-edit");
		await page.PointAtAsync("[data-zone=z1]", 7.0, 1.0);
		Assert.Null(Shown(page));
	}

	[Fact]
	public async Task TheSelectedPart_IsShown_WhileNothingIsPressedOrPointedAt()
	{
		var (page, run) = await OpenAsync(_Hat);
		await using var _ = page;
		await page.PlaceAsync("[data-zone=z1]", 0.0, 14.0, 14.0);
		await page.HoverAsync("[data-zone=z1]");
		await page.PointAtAsync("[data-zone=z1]", 13.0, 7.0);
		await page.ClickAtAsync("[data-zone=z1]", 13.0, 7.0);
		Assert.Equal("right at", Shown(page));
		await page.PointAtAsync("[data-zone=z1]", 7.0, 13.0);
		Assert.Equal("down at", Shown(page));
		run.Press("right", 19);
		await page.UntilAsync(() => Shown(page) == "left live");
		run.Press("right", 19, false);
		await page.UntilAsync(() => Shown(page) == "down at");
		await page.HoverAsync((string?)null);
		Assert.Equal("right cur", Shown(page));

		// Then the whole zone is what is selected.
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		Assert.True(page.One("[data-zone=z1]").HasClass("sel"));
		Assert.Null(Shown(page));
	}

	[Theory]
	[InlineData(14.0)]
	[InlineData(40.0)]
	public async Task PointingAtAPart_MarksItsRowAndTheZone_AlsoInALargeOne(double side)
	{
		var (page, _) = await OpenAsync(_Hat, side);
		await using var _ = page;
		await page.PlaceAsync("[data-zone=z1]", 0.0, side, side);
		Assert.Equal((string.Empty, false), Marked());

		await page.HoverAsync("[data-zone=z1]");
		await page.PointAtAsync("[data-zone=z1]", side / 2.0, side - 1.0);
		Assert.Equal(("down", true), Marked());
		await page.PointAtAsync("[data-zone=z1]", side - 1.0, side / 2.0);
		Assert.Equal(("right", true), Marked());

		// The other way round.
		await page.HoverAsync(".pz-row[data-part=left]");
		Assert.Equal(("left", true), Marked());
		Assert.Equal(side < 20.0 ? "left at" : null, Shown(page));
		await page.HoverAsync((string?)null);
		Assert.Equal((string.Empty, false), Marked());

		(string, bool) Marked() => (string.Join(' ', page.All(".pz-row.at").Select(static row => row["data-part"])), page.Has("[data-zone=z1] .pz-at"));
	}

	[Fact]
	public async Task InALargeZone_TheSymbolThatIsPointedAt_IsMarked_AndAPressGoesFirst()
	{
		var (page, run) = await OpenAsync(_Hat, 40.0);
		await using var _ = page;
		await page.PlaceAsync("[data-zone=z1]", 0.0, 40.0, 40.0);
		int[] others = [Id("#pictures"), Id("[data-zone=z1]"), Id(".pz-rows"), Id(SignOf("up"))];
		page.Rendered.Clear();

		await page.HoverAsync(".pz-row[data-part=right]");
		Assert.Equal("right at", Marked());
		await page.PointAtAsync("[data-zone=z1]", 20.0, 39.0);
		Assert.Equal("down at", Marked());
		Assert.Contains(Id(SignOf("down")), page.Rendered);
		Assert.Empty(others.Intersect(page.Rendered));

		run.Press("right", 17);
		await page.UntilAsync(() => Marked() == "down live");
		run.Press("right", 17, false);
		await page.UntilAsync(() => Marked() == "down at");
		await page.HoverAsync((string?)null);
		await page.ClickAsync("#pic-edit");
		await page.HoverAsync(".pz-row[data-part=right]");
		Assert.Empty(Marked());

		static string SignOf(string part) => $"[data-zone=z1] .pz-sign[data-part={part}] .gr-sign";
		int Id(string selector) => page.One(selector).ComponentId;
		string Marked() => string.Join(' ', page.All("[data-zone=z1] .pz-sign").Where(static sign => sign.All(".at, .live").Any()).Select(static sign => $"{sign["data-part"]} {(sign.All(".live").Any() ? "live" : "at")}"));
	}

	[Fact]
	public async Task OnlyThePartThatIsUsed_IsSolid()
	{
		var (page, run) = await OpenAsync(_Hat, 60.0);
		await using var _ = page;
		Assert.Empty(Solid());

		run.Press("right", 18);
		await page.UntilAsync(() => Solid() is ["right"]);
		run.Press("right", 18, false);
		await page.UntilAsync(() => Solid() is []);

		string[] Solid() => [..page.All("[data-zone=z1] .pz-sign").Where(static sign => sign.All(".part-sign.solid").Any()).Select(static sign => sign["data-part"]!)];
	}

	[Fact]
	public async Task PressAndSecondPress_CanBeSwapped_InTheRowAndInTheMenu()
	{
		var (page, _) = await OpenAsync(Buttons(DeviceGroupKind.Wheel, ("up", 9), ("down", 10), ("press", 11), ("pressHarder", 12)), 60.0);
		await using var _1 = page;
		Assert.Equal((true, false), (IsLeft("press"), IsLeft("pressHarder")));

		Assert.Contains("Swap presses", await page.MenuAsync("[data-zone=z1]"));
		await page.ChooseInMenuAsync("Swap presses");
		Assert.Equal((false, true), (IsLeft("press"), IsLeft("pressHarder")));

		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.ClickAsync("#zone-presses");
		Assert.Equal((true, false), (IsLeft("press"), IsLeft("pressHarder")));
		await page.ClickAsync("#undo");
		Assert.True(IsLeft("pressHarder"));

		bool IsLeft(string part) => page.One($"[data-zone=z1] .pz-sign[data-part={part}]")["style"]!.Contains("left:26%", StringComparison.Ordinal);
	}

	[Fact]
	public async Task AStage_ShowsItsNumber()
	{
		var (page, run) = await OpenAsync(Buttons(DeviceGroupKind.Stages, ("1", 1), ("2", 2)));
		await using var _ = page;

		run.Press("right", 1);
		await page.UntilAsync(() => page.Has(Sign) && page.Text(Sign) == "1");
		run.Press("right", 2);
		await page.UntilAsync(() => page.Text(Sign) == "2");
	}

	[Theory]
	[InlineData(11.0, false)]
	[InlineData(12.0, true)]
	[InlineData(23.0, true)]
	[InlineData(25.0, false)]
	public async Task ItIsForZones_WithRoomForOneSymbol_ButNotForAll(double side, bool isShown)
	{
		var (page, run) = await OpenAsync(_Hat, side);
		await using var _ = page;

		run.Press("right", 18);

		// What the frame lights up by is always there.
		await page.UntilAsync(() => page.Has("[data-zone=z1] [data-part=right] .gr-sign.live"));
		Assert.Equal(isShown ? "right live" : null, Shown(page));
	}

	[Fact]
	public async Task TheDotOfAStick_MovesInIt_UntilAnotherPartIsUsed()
	{
		var (page, run) = await OpenAsync(_Stick, 12.0);
		await using var _ = page;
		foreach (var axis in (Axis[])[Axis.X, Axis.Y, Axis.Z])
		{
			run.Move("right", axis, 0.0);
		}

		const string Dot = "[data-zone=z1] .pz-only .pz-dot.small";
		run.Move("right", Axis.X, 1.0);
		await page.UntilAsync(() => page.Has(Dot) && page.One(Dot)["style"] == "left:9px;top:6px");
		run.Move("right", Axis.Y, -1.0);
		await page.UntilAsync(() => page.One(Dot)["style"] == "left:9px;top:3px");
		Assert.Null(Shown(page));

		run.Press("right", 22);
		await page.UntilAsync(() => Shown(page) == "press live" && !page.Has(Dot));
		run.Press("right", 22, false);
		await page.UntilAsync(() => page.Has(Dot));
		run.Move("right", Axis.X, 0.0);
		run.Move("right", Axis.Y, 0.0);
		run.Move("right", Axis.Z, 1.0);
		await page.UntilAsync(() => Shown(page) == "twist live" && !page.Has(Dot));
	}

	[Fact]
	public async Task APressAndThePointer_RenderOnlyTheSymbolAndTheRow()
	{
		var (page, run) = await OpenAsync(_Hat);
		await using var _ = page;
		var (only, up) = (Id("[data-zone=z1] .pz-only"), Id(".pz-row[data-part=up]"));
		int[] others = [Id("#pictures"), Id("[data-zone=z1]"), Id(".pz-rows"), Id(".pz-row[data-part=down]")];
		await page.PlaceAsync("[data-zone=z1]", 0.0, 14.0, 14.0);

		page.Rendered.Clear();
		run.Press("right", 18);
		await page.UntilAsync(() => Shown(page) == "right live");
		run.Press("right", 18, false);
		await page.UntilAsync(() => Shown(page) is null);
		Assert.Contains(only, page.Rendered);
		Assert.DoesNotContain(up, page.Rendered);
		Assert.Empty(others.Intersect(page.Rendered));

		page.Rendered.Clear();
		await page.PointAtAsync("[data-zone=z1]", 7.0, 1.0);
		Assert.Contains(only, page.Rendered);
		Assert.Contains(up, page.Rendered);
		Assert.Empty(others.Intersect(page.Rendered));

		int Id(string selector) => page.One(selector).ComponentId;
	}
}