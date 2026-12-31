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

	private static async Task<EditorPage> OpenAsync(params ImmutableArray<PictureZone> zones)
	{
		// The name of a picture is made of its content, so this says it before there is a host.
		var file = $"{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(WebP(1)))}.webp";
		var host = new EditorHost(EditorProfiles.Flight with
		{
			Devices = EditorProfiles.Flight.Devices!.SetItem("right", DevicePictures.With(EditorProfiles.Flight.Devices!["right"], [new() { Id = "p1", File = file, Name = "Front", Width = 800, Height = 600, Zones = zones }])),
		});
		Assert.Equal(file, host.Pictures.Save(WebP(1)).Name);
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		return page;
	}

	private static bool IsTilted(EditorPage page, string id) => page.One($"[data-zone={id}]").HasClass("tilted");
	private static string? Lean(EditorPage page) => page.One("#zone-tilt")["aria-valuenow"];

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
		Assert.False(page.Has("#zone-turn") || page.Has("#zone-flat"));
		// As flat as the zone was drawn.
		Assert.Equal(("53", "true"), (Lean(page), page.One("#zone-arc-behind")["aria-pressed"]));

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
	public async Task AZone_LeansWithTheKeysOfTheBall_AndLiesFlatAgain()
	{
		await using var page = await OpenAsync(Of("z1", 1, 0.4, 0.4));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		Assert.Equal(("0", false), (Lean(page), IsTilted(page, "z1")));
		Assert.NotNull(page.One("#zone-flat")["disabled"]);

		await page.FocusAsync("#zone-tilt");
		await page.PressAsync("Shift+ArrowUp", "Shift+ArrowUp");
		Assert.Equal(("30", true), (Lean(page), IsTilted(page, "z1")));
		Assert.Contains("the top", page.One("#zone-tilt")["aria-valuetext"], StringComparison.Ordinal);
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
	public async Task TheHandleOutside_TurnsTheZone()
	{
		await using var page = await OpenAsync(Of("z1", 1, 0.4, 0.4), Of("z2", 2, 0.1, 0.1) with { Width = 0.06, Height = 0.08, Shape = PictureZoneShape.Ellipse });
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.FocusAsync("#zone-turn");
		await page.PressAsync("Shift+ArrowRight");
		Assert.True(IsTilted(page, "z1"));
		Assert.Contains("matrix(0.9659,0.2588,-0.2588,0.9659", page.One("[data-zone=z1] .pz-face")["style"], StringComparison.Ordinal);
		Assert.Equal("0", Lean(page));

		// A plain circle looks the same however it is turned.
		await page.ClickAsync("[data-zone=z2]");
		Assert.False(page.Has("#zone-turn"));
	}

	[Fact]
	public async Task TiltLike_TakesTheTiltOfTheZoneThatIsClicked_AndTheSelectedOneStays()
	{
		var tilt = new ZoneTilt { Lean = 50.0, Towards = -90.0, Turn = 20.0 };
		await using var page = await OpenAsync(Of("z1", 1, 0.4, 0.4), Of("z2", 2, 0.1, 0.1) with { Tilt = tilt });
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.ClickAsync("#zone-tilt-like");
		Assert.Equal("true", page.One("#zone-tilt-like")["aria-pressed"]);
		await page.PointerAsync("[data-zone=z2]", "down", 0.0);

		Assert.Equal(("z1", "50", "false"), (page.One("#pictures .pz.sel")["data-zone"], Lean(page), page.One("#zone-tilt-like")["aria-pressed"]));
		Assert.Equal(page.One("[data-zone=z2] .pz-face")["style"], page.One("[data-zone=z1] .pz-face")["style"]);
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
