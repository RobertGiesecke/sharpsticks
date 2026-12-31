using System.Security.Cryptography;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Cutting a picture of a device in two in the pane.</summary>
public sealed class PictureCutPageTests
{
	private static byte[] WebP(byte last) => [.."RIFF"u8, 0, 0, 0, 0, .."WEBPVP8 "u8, 0, 0, 0, last];
	private static PictureZone Of(string id, int button, double x) => new() { Id = id, Button = button, X = x, Y = 0.4, Width = 0.1, Height = 0.06 };

	private static async Task<EditorPage> OpenAsync()
	{
		var picture = new DevicePicture
		{
			Id = "p1", File = $"{Convert.ToHexStringLower(SHA256.HashData(WebP(1)))}.webp", Name = "Both", Width = 800, Height = 600,
			Zones = [Of("z1", 1, 0.1), Of("z2", 2, 0.2), Of("z3", 3, 0.7)],
		};
		var host = new EditorHost(EditorProfiles.Flight with { Devices = EditorProfiles.Flight.Devices!.SetItem("right", DevicePictures.With(EditorProfiles.Flight.Devices!["right"], [picture])) });
		host.Pictures.Save(WebP(1));
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		await page.ClickAsync("#pic-edit");
		await page.UntilAsync(() => page.Has("#pic-cut-p1"));
		await page.ClickAsync("#pic-cut-p1");
		await page.UntilAsync(() => page.Has("#pic-cutting-p1"));
		return page;
	}

	private static string[] Zones(EditorPage page, string picture) => [..page.All($"#pic-box-{picture} .pz").Select(static zone => zone["data-zone"]!)];

	[Fact]
	public async Task APicture_IsCutAlongTheLine_AndOneStepOfUndoLeadsBack()
	{
		await using var page = await OpenAsync();
		page.PictureCutsTo = (page.Host.Pictures.Save(WebP(2)).Name!, page.Host.Pictures.Save(WebP(3)).Name!);
		Assert.Equal(("pic-cutting-p1-line", "2 zones | 1 zone", "40"), (page.FocusedId, page.One("#cut-zones").Text, page.One("#pic-cutting-p1-line")["aria-valuenow"]));

		// The keys move the line, and what each side gets follows.
		await page.PressAsync("Shift+ArrowLeft", "Shift+ArrowLeft", "Shift+ArrowLeft", "Shift+ArrowLeft");
		Assert.Equal("1 zone | 2 zones", page.One("#cut-zones").Text);
		await page.PressAsync("Shift+ArrowRight", "Shift+ArrowRight", "Shift+ArrowRight", "Shift+ArrowRight", "Enter");
		await page.UntilAsync(() => page.Has("#pic-box-p2"));

		Assert.Equal(["z1", "z2"], Zones(page, "p1"));
		Assert.Equal(["z3"], Zones(page, "p2"));
		Assert.False(page.Has(".pic-cut") || page.Has("#cut-do"));
		await page.ClickAsync("#undo");
		Assert.Equal((false, 3), (page.Has("#pic-box-p2"), Zones(page, "p1").Length));
	}

	[Fact]
	public async Task Escape_LeavesThePictureAsItIs()
	{
		await using var page = await OpenAsync();
		await page.PressAsync("Escape");
		Assert.Equal((false, "pic-cut-p1", 3), (page.Has(".pic-cut"), page.FocusedId, Zones(page, "p1").Length));
	}

	[Fact]
	public async Task TheMenuOfThePicture_StartsACut_AlsoWhileNothingIsEdited()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#pic-edit");
		Assert.Contains("Cut in two…", await page.MenuAsync("#pic-box-p1"));
		await page.ChooseInMenuAsync("Cut in two…");
		await page.UntilAsync(() => page.Has("#pic-cutting-p1") && page.Has("#cut-do"));
	}

	[Fact]
	public async Task ACutThatFails_SaysWhy_AndTheEndOfEditingEndsItToo()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#cut-do");
		await page.UntilAsync(() => page.All(".notice, [role=alert], [role=status]").Any(static notice => notice.Text.Contains("It isn’t here.", StringComparison.Ordinal)));
		Assert.Equal((true, 3), (page.Has(".pic-cut"), Zones(page, "p1").Length));
		await page.ClickAsync("#pic-edit");
		Assert.False(page.Has(".pic-cut"));
	}

	[Fact]
	public async Task TheLine_IsDragged_AndSlantedByItsEnds()
	{
		await using var page = await OpenAsync();
		await page.PlaceAsync("#pic-cutting-p1", 0.0, 300.0, 400.0);
		await page.PointerAsync("#pic-cutting-p1-line", "down", 100.0, x: 160.0);
		await page.PointerAsync("#pic-cutting-p1", "move", 100.0, x: 200.0);
		await page.PointerAsync("#pic-cutting-p1", "up", 100.0, x: 200.0);
		Assert.Equal("50", page.One("#pic-cutting-p1-line")["aria-valuenow"]);

		await page.PointerAsync("#pic-cutting-p1-to", "down", 300.0, x: 200.0);
		await page.PointerAsync("#pic-cutting-p1", "move", 299.0, x: 300.0);
		await page.PointerAsync("#pic-cutting-p1", "up", 299.0, x: 300.0);
		Assert.Equal(("left:50%;top:0%", "left:75%;top:100%"), (page.One("#pic-cutting-p1-from")["style"], page.One("#pic-cutting-p1-to")["style"]));
	}
}
