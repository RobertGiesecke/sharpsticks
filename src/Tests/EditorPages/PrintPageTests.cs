using System.Security.Cryptography;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The sheet for printing.</summary>
public sealed class PrintPageTests
{
	private static readonly byte[] _Photo = [.."RIFF"u8, 0, 0, 0, 0, .."WEBPVP8 "u8, 0, 0, 0, 1];

	private static ProfileDocument WithPicture(ProfileDocument profile, string alias, params PictureZone[] zones) => profile with
	{
		Devices = profile.Devices!.SetItem(alias, DevicePictures.With(profile.Devices[alias],
			[new() { Id = "p1", File = $"{Convert.ToHexStringLower(SHA256.HashData(_Photo))}.webp", Name = "Front", Width = 800, Height = 600, Zones = [..zones] }])),
	};

	private static readonly ProfileDocument _Profile = WithPicture(WithPicture(Flight, "right",
		new() { Id = "z1", Button = 1, X = 0.4, Y = 0.2, Width = 0.05, Height = 0.07 },
		new() { Id = "z2", Button = 9, X = 0.5, Y = 0.5, Width = 0.05, Height = 0.07 },
		new() { Id = "z3", Axis = Axis.Z, X = 0.3, Y = 0.7, Width = 0.2, Height = 0.1 }), "left",
		new PictureZone { Id = "z1", Button = 2, X = 0.4, Y = 0.2, Width = 0.05, Height = 0.07 });

	private static async Task<EditorPage> OpenAsync(ProfileDocument profile)
	{
		var host = new EditorHost(profile);
		host.Pictures.Save(_Photo);
		var page = await EditorPage.OpenAsync(host);
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("cheat sheet");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has("#print") && !page.One("#print-go").IsDisabled);
		return page;
	}

	private static string[] Labels(EditorPage page) => [..page.All("#print .print-label").Select(static label => label.Parts).Order(StringComparer.Ordinal)];
	private static string[] Titles(EditorPage page) => [..page.All("#print figcaption").Select(static title => title.Text)];

	[Fact]
	public async Task ThePictures_HaveWhatTheControlsDo_InTheModeThatIsChosen()
	{
		await using var page = await OpenAsync(_Profile);
		Assert.Equal(["Left stick, Front, mode Main", "Right stick, Front, mode Main"], Titles(page).Order(StringComparer.Ordinal));
		Assert.Equal(["Gimbal button | mode Gimbals", "Trigger | Fire", "Twist | Yaw"], Labels(page));
		Assert.Equal(2, page.All("#print image").Count);

		await page.ClickAsync("#print-all");
		Assert.Contains("Button 9", Labels(page));
		await page.ClickAsync("#print-all");
		await page.ChooseAsync("#print-mode", "of Landing");
		Assert.Contains("Trigger | Fire 2", Labels(page));
		await page.ChooseAsync("#print-mode", "of each mode");
		Assert.Equal(8, Titles(page).Length);
		await page.ChooseAsync("#print-mode", "none");
		Assert.Empty(Titles(page));
	}

	[Fact]
	public async Task EachMode_HasItsList_AndSaysHowOneGetsThere()
	{
		await using var page = await OpenAsync(_Profile);
		var modes = page.All("#print .print-mode");
		Assert.Equal(["main", "gimbals", "gimbals-fine", "landing"], modes.Select(static mode => mode["data-mode"]));
		Assert.Contains("Trigger", modes[0].Text, StringComparison.Ordinal);
		Assert.Contains("while Gimbal button is held", modes[1].Text, StringComparison.Ordinal);
		Assert.Contains("Everything else as in Gimbals.", modes[2].Text, StringComparison.Ordinal);

		// A macro is said by its steps, and the steps by the names of the outputs.
		Assert.Contains("Hat east", modes[0].Text, StringComparison.Ordinal);
		Assert.DoesNotContain("2 steps", modes[0].Text, StringComparison.Ordinal);

		await page.ClickAsync("#print-go");
		Assert.Equal(1, page.Prints);
		await page.ClickAsync("#print-close");
		Assert.False(page.Has("#print"));
	}

	[Fact]
	public async Task WithoutPictures_ItSaysSo_AndTheListsAreThere()
	{
		await using var page = await OpenAsync(Flight);
		Assert.True(page.Has("#print-no-pictures"));
		Assert.Equal(4, page.All("#print .print-mode").Count);
	}
}