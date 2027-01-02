using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Arrows of axes on a picture, zones that lie at an angle, and a picture without its background.</summary>
public sealed class AxisArrowPageTests
{
	private static byte[] WebP(byte last) => [.."RIFF"u8, 0, 0, 0, 0, .."WEBPVP8 "u8, 0, 0, 0, last];

	private static PictureZone Of(string id, Axis axis, double x, double y) => new() { Id = id, Axis = axis, X = x, Y = y, Width = 0.1, Height = 0.08 };
	private static PictureZone Of(string id, int button, double x, double y) => new() { Id = id, Button = button, X = x, Y = y, Width = 0.1, Height = 0.06 };

	private static Task<EditorPage> OpenAsync(params ImmutableArray<PictureZone> zones) => OpenAsync("right", zones);

	private static async Task<EditorPage> OpenAsync(string alias, ImmutableArray<PictureZone> zones)
	{
		// The name of a picture is made of its content, so this says it before there is a host.
		var file = $"{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(WebP(1)))}.webp";
		var host = new EditorHost(EditorProfiles.Flight with
		{
			Devices = EditorProfiles.Flight.Devices!.SetItem(alias, DevicePictures.With(EditorProfiles.Flight.Devices![alias], [new() { Id = "p1", File = file, Name = "Front", Width = 800, Height = 600, Zones = zones }])),
		});
		Assert.Equal(file, host.Pictures.Save(WebP(1)).Name);
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(device => device.Text == (alias == "right" ? "Right stick" : "Left stick")));
		return page;
	}

	private static bool IsTilted(EditorPage page, string id) => page.One($"[data-zone={id}]").HasClass("tilted");
	private static string? Lean(EditorPage page) => page.One("#zone-pin")["aria-valuenow"];

	[Fact]
	public async Task AnAxis_GetsAnArrow_WithHandlesOfItsOwn_AndOneStepOfUndoLeadsBack()
	{
		await using var page = await OpenAsync(Of("z1", Axis.Z, 0.45, 0.6), Of("z2", 1, 0.1, 0.1));
		Assert.False(page.Has(".pz-arc"));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		Assert.False(page.Has("#arc-from") || page.Has("#zone-arc-swap"));

		await page.ChooseAsync("#zone-shape", "Twist");
		Assert.True(page.One("[data-zone=z1]").HasClass("arc"));
		Assert.True(page.Has("#arc-from") && page.Has("#arc-to") && page.Has("#arc-size"));
		Assert.Equal("true", page.One("#zone-arc-behind")["aria-pressed"]);

		// As flat as the zone was drawn. It has a pin as any zone, but no upper side.
		await page.ClickAsync("#zone-tilt");
		Assert.Equal(("53", false, false), (Lean(page), page.Has("#zone-up"), page.Has("#arc-from")));
		await page.ClickAsync("#zone-tilt");

		// The keys move the ends, and Delete on a handle would be the zone's own.
		var before = page.One("#arc-to")["style"];
		await page.ClickAsync("#zone-arc-swap");
		Assert.NotEqual(before, page.One("#arc-to")["style"]);
		await page.ClickAsync("#zone-arc-swap");
		Assert.Equal(before, page.One("#arc-to")["style"]);
		await page.FocusAsync("#arc-to");
		await page.PressAsync("ArrowLeft");
		Assert.NotEqual(before, page.One("#arc-to")["style"]);
		await page.ClickAsync("#undo");
		await page.ClickAsync("#zone-arc-behind");
		Assert.Equal("false", page.One("#zone-arc-behind")["aria-pressed"]);

		await page.ChooseAsync("#zone-shape", "Rectangle");
		Assert.False(page.Has(".pz-arc") || page.One("[data-zone=z1]").HasClass("arc") || IsTilted(page, "z1"));
	}

	[Fact]
	public async Task AnArrow_IsSplit_AndJoined_AndItsInnerEndsHaveHandles()
	{
		await using var page = await OpenAsync(AxisArcs.Shaped(new() { Id = "p1", File = $"{1:x64}.webp", Width = 800, Height = 600 }, Of("z1", Axis.X, 0.45, 0.2), AxisZoneShape.Sides));
		await page.ClickAsync("#pic-edit");
		await page.PointerAsync("[data-zone=z1]", "down", 0.0);
		await page.PointerAsync("#pic-box-p1", "up", 0.0);
		Assert.Equal(("Split", false), (page.One("#zone-arc-split").Text, page.Has("#arc-gap-from")));

		var whole = page.One("[data-zone=z1] .arc-body")["d"];
		await page.ClickAsync("#zone-arc-split");
		Assert.Equal(("Join", true, true), (page.One("#zone-arc-split").Text, page.Has("#arc-gap-from"), page.Has("#arc-gap-to")));
		Assert.NotEqual(whole, page.One("[data-zone=z1] .arc-body")["d"]);

		var (from, to) = (page.One("#arc-gap-from")["style"], page.One("#arc-gap-to")["style"]);
		await page.FocusAsync("#arc-gap-to");
		await page.PressAsync("ArrowRight");
		Assert.Equal((from, false), (page.One("#arc-gap-from")["style"], page.One("#arc-gap-to")["style"] == to));
		await page.PressAsync("Shift+ArrowRight");
		Assert.NotEqual(from, page.One("#arc-gap-from")["style"]);

		await page.ClickAsync("#zone-arc-split");
		Assert.Equal(("Split", whole), (page.One("#zone-arc-split").Text, page.One("[data-zone=z1] .arc-body")["d"]));
	}

	[Fact]
	public async Task AnArrowOfALever_HasOneHead_AndBothAgainWhileItRestsInTheMiddle()
	{
		await using var page = await OpenAsync("left", [Of("z1", Axis.Slider1, 0.45, 0.2), Of("z2", Axis.X, 0.2, 0.5)]);
		await page.ClickAsync("#pic-edit");
		await Select("z1");
		await page.ChooseAsync("#zone-shape", "Side to side");
		Assert.Equal(("true", true), (page.One("#zone-arc-one")["aria-pressed"], page.One("#zone-arc-split").IsDisabled));
		var one = Drawing();

		await page.ClickAsync("#zone-arc-one");
		Assert.Equal(("false", false), (page.One("#zone-arc-one")["aria-pressed"], page.One("#zone-arc-split").IsDisabled));
		var both = Drawing();
		Assert.True(both.Signs!.Length > one.Signs!.Length && both.Body!.Length > one.Body!.Length);

		await page.ClickAsync("#zone-arc-split");
		Assert.True(page.One("#zone-arc-one").IsDisabled);
		await page.ClickAsync("#zone-arc-split");
		await page.ClickAsync("#zone-arc-one");
		Assert.Equal(one, Drawing());
		await page.UntilAsync(() => DevicePictures.Of(page.Host.Stored("flight").Devices!["left"])[0].Zones[0].Arc is { OneHead: true });

		// Somebody says in Devices that it rests in the middle. It is kept in case that is changed back.
		page.Host.ChangeFile(page.Host.Stored("flight") with { Devices = page.Host.Stored("flight").Devices!.SetItem("left", Resting(page.Host.Stored("flight").Devices!["left"])) });
		await page.UntilAsync(() => Drawing() == both);
		await Select("z1");
		Assert.False(page.Has("#zone-arc-one"));

		// An axis that rests in the middle isn't asked.
		await Select("z2");
		await page.ChooseAsync("#zone-shape", "Side to side");
		Assert.True(!page.Has("#zone-arc-one") && !page.One("#zone-arc-split").IsDisabled);

		(string? Body, string? Signs) Drawing() => (page.One("[data-zone=z1] .arc-body")["d"], page.One("[data-arc-signs=z1] .arc-sign")["d"]);

		async Task Select(string zone)
		{
			await page.PointerAsync($"[data-zone={zone}]", "down", 0.0);
			await page.PointerAsync("#pic-box-p1", "up", 0.0);
		}

		static DeviceDto Resting(DeviceDto device) => device with { Axes = device.Axes!.SetItem("slider1", device.Axes["slider1"] with { Neutral = new() { Kind = NeutralKind.Center } }) };
	}

	[Fact]
	public async Task PointingAtAZone_HighlightsTheOthersOfTheSameInput_AndNoMore()
	{
		await using var page = await OpenAsync(Of("z1", 1, 0.1, 0.1), Of("z2", 1, 0.6, 0.6), Of("z3", 2, 0.4, 0.4));
		await page.HoverAsync("[data-zone=z2]");
		Assert.Equal((true, true, false), (page.Has("[data-zone=z1] .pz-at"), page.Has("[data-zone=z2] .pz-at"), page.Has("[data-zone=z3] .pz-at")));
	}

	[Fact]
	public async Task OnlyAnAxis_CanBeAnArrow()
	{
		await using var page = await OpenAsync(Of("z1", 1, 0.45, 0.6));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		Assert.Equal("button", page.One("#zone-shape").Tag);
	}

	[Fact]
	public async Task TheFarHalf_IsBehindThePicture_OnlyIfThatIsTransparent()
	{
		var twist = AxisArcs.Shaped(new() { Id = "p1", File = $"{1:x64}.webp", Width = 800, Height = 600 }, Of("z1", Axis.Z, 0.45, 0.6), AxisZoneShape.Twist);
		await using var page = await OpenAsync(twist);
		await page.UntilAsync(() => page.PicturesAsked > 0);

		// It would be hidden by a picture without a transparent background.
		Assert.False(page.Has(".pz-arc.back"));

		await page.ClickAsync("#pic-edit");
		await page.UntilAsync(() => page.Has("#pic-clear-p1"));
		page.PictureClearsTo = page.Host.Pictures.Save(WebP(2)).Name;
		await page.ClickAsync("#pic-clear-p1");
		Assert.Single(page.All(".pz-arc.back"));
		Assert.Single(page.All("[data-zone=z1]"));
	}

	[Fact]
	public async Task AZone_LeansWithTheKeys_AndLiesFlatAgain()
	{
		await using var page = await OpenAsync(Of("z1", 1, 0.4, 0.4));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		Assert.False(page.Has("#zone-pin") || page.Has("#zone-flat"));
		Assert.True(page.Has("[data-zone=z1] .pz-grip"));

		// The handles for the tilt are there in place of the one for the size.
		await page.ClickAsync("#zone-tilt");
		Assert.Equal(("0", false, "true"), (Lean(page), IsTilted(page, "z1"), page.One("#zone-tilt")["aria-pressed"]));
		Assert.False(page.Has("[data-zone=z1] .pz-grip"));
		Assert.NotNull(page.One("#zone-flat")["disabled"]);

		await page.FocusAsync("#zone-pin");
		await page.PressAsync("Shift+ArrowUp", "Shift+ArrowUp");
		Assert.Equal(("30", true), (Lean(page), IsTilted(page, "z1")));
		Assert.Contains("the top", page.One("#zone-pin")["aria-valuetext"], StringComparison.Ordinal);
		Assert.Contains("matrix(", page.One("[data-zone=z1] .pz-face")["style"], StringComparison.Ordinal);

		await page.ClickAsync("#zone-flat");
		Assert.False(IsTilted(page, "z1"));
		await page.ClickAsync("#undo");
		Assert.True(IsTilted(page, "z1"));

		// All presses in a row are one step.
		await page.ClickAsync("#undo");
		Assert.False(IsTilted(page, "z1"));
	}

	[Fact]
	public async Task TheMarkForUp_TurnsTheZone()
	{
		await using var page = await OpenAsync(Of("z1", 1, 0.4, 0.4), Of("z2", 2, 0.1, 0.1) with { Width = 0.06, Height = 0.08, Shape = PictureZoneShape.Ellipse });
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.ClickAsync("#zone-tilt");
		await page.FocusAsync("#zone-up");
		await page.PressAsync("Shift+ArrowRight");
		Assert.True(IsTilted(page, "z1"));
		Assert.Contains("matrix(0.9659,0.2588,-0.2588,0.9659", page.One("[data-zone=z1] .pz-face")["style"], StringComparison.Ordinal);
		Assert.Equal("0", Lean(page));

		// With Ctrl on the zone itself too.
		await page.FocusAsync("[data-zone=z1]");
		await page.PressAsync("Ctrl+Shift+ArrowLeft");
		Assert.False(IsTilted(page, "z1"));

		// A plain circle looks the same however it is turned. The handles are there for the next zone at once.
		await page.PointerAsync("[data-zone=z2]", "down", 0.0);
		await page.PointerAsync("#pic-box-p1", "up", 0.0);
		Assert.Equal((true, false), (page.Has("#zone-pin"), page.Has("#zone-up")));

		await page.FocusAsync("[data-zone=z2]");
		await page.PressAsync("Escape");
		Assert.Equal(("z2", false), (page.One("#pictures .pz.sel")["data-zone"], page.Has("#zone-pin")));
	}

	[Fact]
	public async Task EachZoneThatIsClicked_GetsTheTiltOfTheSelectedOne_UntilEscape()
	{
		var tilt = new ZoneTilt { Lean = 50.0, Towards = -90.0, Turn = 20.0 };
		await using var page = await OpenAsync(Of("z1", 1, 0.4, 0.4) with { Tilt = tilt }, Of("z2", 2, 0.1, 0.1), Of("z3", 3, 0.7, 0.1), Of("z4", 4, 0.7, 0.7));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.ClickAsync("#zone-tilt-copy");
		Assert.Equal("true", page.One("#zone-tilt-copy")["aria-pressed"]);
		await page.PointerAsync("[data-zone=z2]", "down", 0.0);
		await page.PointerAsync("[data-zone=z3]", "down", 0.0);
		await page.PointerAsync("#pic-box-p1", "down", 0.0);

		Assert.Equal("z1", page.One("#pictures .pz.sel")["data-zone"]);
		Assert.All(["z2", "z3"], id => Assert.Equal(page.One("[data-zone=z1] .pz-face")["style"], page.One($"[data-zone={id}] .pz-face")["style"]));

		await page.FocusAsync("[data-zone=z3]");
		await page.PressAsync("Escape");
		Assert.Equal("false", page.One("#zone-tilt-copy")["aria-pressed"]);
		await page.PointerAsync("[data-zone=z4]", "down", 0.0);
		await page.PointerAsync("#pic-box-p1", "up", 0.0);
		Assert.Equal(("z4", false), (page.One("#pictures .pz.sel")["data-zone"], IsTilted(page, "z4")));

		// Each zone is a step of its own.
		await page.ClickAsync("#undo");
		Assert.Equal((true, false), (IsTilted(page, "z2"), IsTilted(page, "z3")));
	}

	[Fact]
	public async Task ADragOnTheZone_TiltsIt_AndMovesItAgain_OnceThatIsOver()
	{
		await using var page = await OpenAsync(Of("z1", 1, 0.4, 0.4));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		var place = page.One("[data-zone=z1]")["style"];
		await page.ClickAsync("#zone-tilt");
		await Drag();
		Assert.Equal((true, place), (IsTilted(page, "z1"), page.One("[data-zone=z1]")["style"]));
		Assert.Contains("the bottom", page.One("#zone-pin")["aria-valuetext"], StringComparison.Ordinal);
		await page.ClickAsync("#undo");
		Assert.False(IsTilted(page, "z1"));

		await page.ClickAsync("#zone-tilt");
		await Drag();
		Assert.Equal((false, false), (IsTilted(page, "z1"), page.One("[data-zone=z1]")["style"] == place));

		async Task Drag()
		{
			await page.PlaceAsync("#pic-box-p1", 0.0, 300.0, 400.0);
			await page.PointerAsync("[data-zone=z1]", "down", 0.0);
			await page.PointerAsync("#pic-box-p1", "move", 20.0);
			await page.PointerAsync("#pic-box-p1", "up", 20.0);
		}
	}

	[Fact]
	public async Task ANewZone_LiesAsTheOneThatWasSelectedBefore()
	{
		await using var page = await OpenAsync(Of("z1", 2, 0.4, 0.4) with { Tilt = new() { Lean = 50.0, Towards = -90.0 } });
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.ClickAsync(page.All("#pic-unplaced .pic-un").First());

		var added = page.All("#pictures .pz").Single(static zone => zone["data-zone"] != "z1");
		Assert.True(added.HasClass("tilted"));
	}

	[Fact]
	public async Task TheBackground_IsRemovedInOneStepOfUndo_AndOnlyOffered_IfThereIsOne()
	{
		await using var page = await OpenAsync(Of("z1", 1, 0.4, 0.4));
		await page.ClickAsync("#pic-edit");
		await page.UntilAsync(() => page.Has("#pic-clear-p1"));

		// It can't be done: the picture stays, and the reason is shown.
		await page.ClickAsync("#pic-clear-p1");
		Assert.True(page.Has("#pic-clear-p1"));
		Assert.Contains(page.All(".notice, [role=alert], [role=status]"), static notice => notice.Text.Contains("isn’t of one color", StringComparison.Ordinal));

		page.PictureClearsTo = page.Host.Pictures.Save(WebP(2)).Name;
		await page.ClickAsync("#pic-clear-p1");
		Assert.False(page.Has("#pic-clear-p1"));
		Assert.Single(page.All("#pictures .pz"));
		await page.ClickAsync("#undo");
		Assert.True(page.Has("#pic-clear-p1"));
	}
}
