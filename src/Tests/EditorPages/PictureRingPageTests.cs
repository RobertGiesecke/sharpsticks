using System.Security.Cryptography;
using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The ring for the view of a picture in the pane.</summary>
public sealed class PictureRingPageTests
{
	private static byte[] WebP(byte last) => [.."RIFF"u8, 0, 0, 0, 0, .."WEBPVP8 "u8, 0, 0, 0, last];

	private static async Task<EditorPage> OpenAsync(bool hasTwist = true)
	{
		var plain = new DevicePicture { Id = "p1", File = $"{Convert.ToHexStringLower(SHA256.HashData(WebP(1)))}.webp", Name = "Front", Width = 800, Height = 600 };
		var picture = plain with
		{
			Zones =
			[
				AxisArcs.Shaped(plain, new() { Id = "z1", Axis = hasTwist ? Axis.Z : Axis.Slider1, X = 0.4, Y = 0.7, Width = 0.2, Height = 0.08 }, AxisZoneShape.Twist),
				new() { Id = "z2", Button = 1, X = 0.45, Y = 0.1, Width = 0.06, Height = 0.06 },
			],
		};
		var host = new EditorHost(EditorProfiles.Flight with { Devices = EditorProfiles.Flight.Devices!.SetItem("right", DevicePictures.With(EditorProfiles.Flight.Devices!["right"], [picture])) });
		host.Pictures.Save(WebP(1));
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("#pic-view-p1");
		return page;
	}

	private static DevicePicture Edited(EditorPage page) => DevicePictures.Of(page.Host.Edited("flight").Devices!["right"])[0];

	[Fact]
	public async Task TheRing_IsOnlyAProposal_UntilItIsMoved_AndUndoTakesTheViewAway()
	{
		await using var page = await OpenAsync();
		Assert.Equal(("pic-ring-p1-place", "true"), (page.FocusedId, page.One("#pic-view-p1")["aria-pressed"]));
		Assert.Contains("align the arrows", page.One("#zone-hint").Text, StringComparison.Ordinal);
		Assert.False(page.Has("#view-remove"));

		await page.PressAsync("ArrowRight", "ArrowRight");
		await page.UntilAsync(() => page.Has("#view-remove"));
		await page.ClickAsync("#undo");
		Assert.False(page.Has("#view-remove"));
		Assert.True(page.Has("#pic-ring-p1-place"));

		await page.FocusAsync("#pic-ring-p1-place");
		await page.PressAsync("Escape");
		Assert.Equal((false, "pic-view-p1"), (page.Has("#pic-ring-p1-place"), page.FocusedId));
	}

	[Fact]
	public async Task TheArrow_IsLaidByTheView_AndFollowsTheRing()
	{
		await using var page = await OpenAsync();
		Assert.Equal("Align arrow to ring", page.One("#view-lay").Text);
		await page.ClickAsync("#view-lay");
		await page.UntilAsync(() => Edited(page) is { View: not null, Zones: [{ Arc.By: AxisWay.Twist }, ..] });
		Assert.False(page.Has("#view-lay"));

		var before = Edited(page);
		await page.PlaceAsync("#pic-box-p1", 0.0, 300.0, 400.0);
		await page.PointerAsync("#pic-ring-p1-place", "down", 200.0, x: 200.0);
		await page.PointerAsync("#pic-ring-p1-place", "move", 180.0, x: 240.0);
		await page.PointerAsync("#pic-ring-p1-place", "up", 180.0, x: 240.0);
		await page.UntilAsync(() => Edited(page).View != before.View);
		var after = Edited(page);
		Assert.Equal((0.1, -0.05), (Math.Round(after.View!.X - before.View!.X, 3), Math.Round(after.View.Y - before.View.Y, 3)));
		Assert.Equal((0.1, -0.05), (Math.Round(after.Zones[0].Arc!.X - before.Zones[0].Arc!.X, 3), Math.Round(after.Zones[0].Arc!.Y - before.Zones[0].Arc!.Y, 3)));
		Assert.Equal(before.Zones[1], after.Zones[1]);

		// The row of the arrow says so, and gives it a tilt of its own.
		await page.PointerAsync("[data-zone=z1]", "down", 0.0);
		await page.PointerAsync("#pic-box-p1", "up", 0.0);
		Assert.False(page.Has("#pic-ring-p1-place"));
		Assert.Equal("true", page.One("#zone-arc-view")["aria-pressed"]);
		await page.ClickAsync("#zone-arc-view");
		await page.UntilAsync(() => Edited(page).Zones[0].Arc!.By is null);
		await page.ClickAsync("#zone-arc-view");
		await page.UntilAsync(() => Edited(page).Zones[0].Arc!.By == AxisWay.Twist);
	}

	[Fact]
	public async Task RemovingTheView_LeavesTheArrowAsItIs()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#view-lay");
		await page.UntilAsync(() => Edited(page).View is not null);
		var before = Edited(page).Zones[0];
		await page.ClickAsync("#view-remove");
		await page.UntilAsync(() => Edited(page).View is null);
		Assert.Equal(before with { Arc = before.Arc! with { By = null } }, Edited(page).Zones[0]);
		Assert.False(page.Has("#pic-ring-p1-place"));
	}

	[Fact]
	public async Task WithoutATwist_TheRingBeginsOnTheBaseOfTheDevice_AndALeverIsNotLaid()
	{
		await using var page = await OpenAsync(hasTwist: false);
		await page.UntilAsync(() => page.One("#pic-ring-p1-place")["aria-valuetext"]!.StartsWith("45%", StringComparison.Ordinal));
		Assert.False(page.Has("#view-lay"));
		Assert.Contains("red dot", page.One("#zone-hint").Text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheMenu_ShowsTheRing()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#pic-edit");
		Assert.False(page.Has("#pic-ring-p1-place"));
		await page.MenuAsync("#pic-box-p1");
		await page.ChooseInMenuAsync("Camera angle…");
		Assert.True(page.Has("#pic-ring-p1-place"));
	}
}
