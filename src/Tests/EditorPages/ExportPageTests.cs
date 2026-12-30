using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>"Export profile…" and the import of such a file. What is in the file is tested in <see cref="ProfileExportTests"/>.</summary>
public sealed class ExportPageTests
{
	private const string Dialog = "#export-dialog";

	private static byte[] WebP(byte fill, int size = 500) => [.."RIFF"u8, 1, 1, 1, 1, .."WEBP"u8, ..Enumerable.Repeat(fill, size)];
	private static string NameOf(byte[] picture) => Convert.ToHexStringLower(SHA256.HashData(picture)) + ".webp";
	private static readonly byte[] Photo = WebP(1, 1_700_000);

	private static readonly ProfileDocument _WithPicture = Flight with
	{
		Devices = Flight.Devices!.SetItem("right", DevicePictures.With(Flight.Devices!["right"],
			[new() { Id = "p1", File = NameOf(Photo), Name = "Front", Width = 800, Height = 600, Zones = [new() { Id = "z1", X = 0.4, Y = 0.4, Width = 0.1, Height = 0.1, Button = 1 }] }])),
	};

	private static async Task ExportAsync(EditorPage page)
	{
		await page.ClickAsync("#profile");
		await page.ClickAsync(page.All("#picker-list .row").Single(static row => row.Text.StartsWith("Export profile…", StringComparison.Ordinal)));
	}

	private static string Notice(EditorPage page, string about) => page.Text($".toast[data-about={about}] .toast-text");
	private static ProfileDocument Read(EditorPage page, out ProfileFile file) => ProfileJson.Parse((file = ProfileExport.Read(Assert.Single(page.Downloads).Content)).Text);

	[Fact]
	public async Task WithNothingToChoose_TheClickDownloads()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("#profile");
		var rows = page.All("#picker-list .row").Select(static row => row.Text).ToList();
		var at = rows.FindIndex(static row => row.StartsWith("Export profile…", StringComparison.Ordinal));
		Assert.Contains("Flight as a file, with its devices", rows[at]);
		Assert.StartsWith("Export as C#…", rows[at + 1]);
		await page.PressAsync("Escape");

		await ExportAsync(page);

		Assert.False(page.Has(Dialog));
		Assert.Equal("Flight.sharpsticks.json", Assert.Single(page.Downloads).Name);
		Assert.Equal(Flight.Routes!.Value.Length, Read(page, out _).Routes!.Value.Length);
		Assert.Equal("Flight.sharpsticks.json is in your downloads.", Notice(page, "export"));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task Pictures_CanBeLeftOut(bool withPictures)
	{
		var host = new EditorHost(_WithPicture);
		host.Pictures.Save(Photo);
		await using var page = await EditorPage.OpenAsync(host);
		await ExportAsync(page);

		Assert.Empty(page.Downloads);
		Assert.Equal("Export “Flight”", page.Text("#export-title"));
		Assert.Equal("With pictures, 2.3 MB", page.Text($"{Dialog} label"));
		Assert.True(page.One("#export-pictures").IsChecked);
		Assert.Equal("export-yes", page.FocusedId);
		if (!withPictures)
		{
			await page.ClickAsync("#export-pictures");
		}

		await page.ClickAsync("#export-yes");
		Assert.False(page.Has(Dialog));
		var picture = Assert.Single(DevicePictures.Of(Read(page, out var file).Devices!["right"]));
		Assert.Equal((NameOf(Photo), 1), (picture.File, picture.Zones.Length));
		Assert.Equal(withPictures ? [Photo] : [], file.Pictures.Values);
		Assert.Equal("Flight.sharpsticks.json is in your downloads.", Notice(page, "export"));
	}

	[Theory]
	[InlineData("#export-no")]
	[InlineData(null)]
	public async Task Cancel_DownloadsNothing(string? button)
	{
		var host = new EditorHost(_WithPicture);
		host.Pictures.Save(Photo);
		await using var page = await EditorPage.OpenAsync(host);
		await ExportAsync(page);

		await (button is null ? page.PressAsync("Escape") : page.ClickAsync(button));

		Assert.False(page.Has(Dialog));
		Assert.Empty(page.Downloads);
	}

	[Fact]
	public async Task APictureThatIsGoneMeanwhile_IsSaid()
	{
		var host = new EditorHost(_WithPicture);
		host.Pictures.Save(Photo);
		await using var page = await EditorPage.OpenAsync(host);
		await ExportAsync(page);
		File.Delete(host.Pictures.Find(NameOf(Photo))!);

		await page.ClickAsync("#export-yes");
		Assert.Equal("Flight.sharpsticks.json is in your downloads, but one picture couldn’t be read and is not in it.", Notice(page, "export"));
	}

	[Fact]
	public async Task TooManyPictures_AreLeftOut_AndSaid()
	{
		var host = new EditorHost(_WithPicture);
		host.Pictures.Save(Photo);
		host.Services = host.Services with { PictureSize = static _ => 60_000_000 };
		await using var page = await EditorPage.OpenAsync(host);
		await ExportAsync(page);

		Assert.Equal("With pictures: 81 MB is too much, a file can have 64 MB.", page.Text($"{Dialog} label"));
		Assert.Equal((false, true), (page.One("#export-pictures").IsChecked, page.One("#export-pictures").IsDisabled));
		await page.ClickAsync("#export-yes");
		Assert.Single(DevicePictures.Of(Read(page, out var file).Devices!["right"]));
		Assert.Empty(file.Pictures);
	}

	private static EditorHost WithPackages() => new(string.Empty,
		"""
		"sources": [ { "package": "Own.Code" } ],
		"packages": [ { "package": "My.Extension", "version": "1.0.2" }, { "package": "Acme.Curves", "version": "1.0.0" } ],
		"online": [ { "package": "Acme.Curves", "versions": [ "1.0.0" ], "by": "acme" } ]
		""",
		[Change("Packed", $$""" "packages": [ { "id": "My.Extension", "version": "1.0.2" }, { "id": "Acme.Curves", "version": "1.0.0" }, { "id": "Own.Code", "version": "{{PackageDto.NothingBuilt}}", "follow": true } ] """)]);

	[Fact]
	public async Task PackagesThatOnlyThisPcHas_AreNamed_AndShown()
	{
		await using var page = await EditorPage.OpenAsync(WithPackages());
		await ExportAsync(page);
		await page.UntilAsync(() => page.Has(Dialog));

		Assert.False(page.Has("#export-pictures"));
		Assert.Equal(
			["My.Extension 1.0.2 is only on this PC and not in the file. Pass on its package too.", "Own.Code is your own code and not in the file. It was never built, so there is no package to pass on yet."],
			page.All($"{Dialog} .ex-package").Select(static line => line.All("span").First().Text));
		var show = Assert.Single(page.All($"{Dialog} .ex-package .b"));
		Assert.Equal("Show package", show.Text);
		await page.ClickAsync(show);
		Assert.Single(page.Host.ShownFolders);
		Assert.False(page.Has("#export-failure"));

		await page.ClickAsync("#export-yes");
		Assert.Equal(["Acme.Curves", "My.Extension", "Own.Code"], Read(page, out _).Packages!.Value.Select(static package => package.Id).Order());
	}

	[Fact]
	public async Task AFolderThatCannotBeShown_IsSaidInTheDialog()
	{
		var host = WithPackages();
		host.Services = host.Services with { ShowFolder = static _ => throw new IOException("No.") };
		await using var page = await EditorPage.OpenAsync(host);
		await ExportAsync(page);
		await page.UntilAsync(() => page.Has(Dialog));

		await page.ClickAsync($"{Dialog} .ex-package .b");
		Assert.Equal("The folder can’t be opened: No.", page.Text("#export-failure"));
	}

	[Fact]
	public async Task WhatIsOnTheScreen_IsExported_AlsoWithProblems()
	{
		// A route to an output that isn't there.
		var broken = Flight with { Outputs = null };
		await using var page = await EditorPage.OpenAsync(broken);
		Assert.True(page.Has("#to-fix"));
		await page.ClickAsync("main [data-route=yaw]");
		await page.PressAsync("Delete");

		await ExportAsync(page);
		Assert.Equal(Flight.Routes!.Value.Length - 1, Read(page, out _).Routes!.Value.Length);
	}

	[Fact]
	public async Task AVersion_IsExportedAsItWas_WithTheProgramsOfNow()
	{
		const string first = "20201220-100000-000";
		var now = Flight with { Activation = new() { Programs = ["now.exe"] } };
		var host = new EditorHost(now).WithVersion(first, now with { Name = "Former", Routes = [now.Routes!.Value[0]], Activation = new() { Programs = ["then.exe"] } });
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has($"#pf-version-{first}"));
		await page.ClickAsync($"#pf-version-{first}");
		await page.UntilAsync(() => page.Has("#ver-export") && !page.One("#ver-export").IsDisabled);

		var buttons = page.All(".ver-buttons .b").Select(static button => button.Text).ToList();
		Assert.Equal(buttons.IndexOf("Export as C#…") - 1, buttons.IndexOf("Export profile…"));
		await page.ClickAsync("#ver-export");

		Assert.Equal("Former.sharpsticks.json", Assert.Single(page.Downloads).Name);
		var exported = Read(page, out _);
		Assert.Single(exported.Routes!.Value);
		Assert.Equal(["now.exe"], exported.Activation!.Programs!.Value);
	}

	[Fact]
	public async Task TheSearch_HasTheSameWords()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("Export profile");
		await page.PressAsync("Enter");

		Assert.Equal("Flight.sharpsticks.json", Assert.Single(page.Downloads).Name);
	}

	// ---- On the other PC -------------------------------------------------------------------------

	private static async Task ImportAsync(EditorPage page, byte[] file)
	{
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("Import a script or");
		await page.PressAsync("Enter");
		await page.GiveFileAsync("Combat.sharpsticks.json", file);
	}

	private static readonly ProfileDocument _Combat = _WithPicture with { Id = "combat", Name = "Combat" };

	private static byte[] FileOf(ProfileDocument profile, params byte[][] pictures) => ProfileExport.Write(ProfileJson.Write(profile), pictures.ToDictionary(NameOf));

	[Fact]
	public async Task AnImport_SaysWhatFollowsTheLibrary_AndKeepsThePictures()
	{
		var host = new EditorHost(Change("Other")).WithLibrary(Flight.Devices!.Remove("left"));
		await using var page = await EditorPage.OpenAsync(host);
		await ImportAsync(page, FileOf(_Combat, Photo));
		await page.UntilAsync(() => page.Has(".toast[data-about=import]"));

		Assert.Equal("“Combat” imported. 2 devices follow the library, 1 is only in this profile.", Notice(page, "import"));
		Assert.False(page.Has("#profile-picker"));
		Assert.StartsWith("Combat", page.Text("#profile"));
		Assert.NotNull(host.Pictures.Find(NameOf(Photo)));
		Assert.Equal(Flight.Devices!.Remove("left").Keys, host.Library.Keys);

		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		Assert.False(page.Has(".pic-missing"));
		Assert.Equal($"blob:{NameOf(Photo)}", page.One("#pictures img")["src"]);
	}

	[Theory]
	[InlineData(0, 0, "“A” imported.")]
	[InlineData(1, 0, "“A” imported. 1 device follows the library.")]
	[InlineData(3, 0, "“A” imported. 3 devices follow the library.")]
	[InlineData(0, 1, "“A” imported. 1 device is only in this profile.")]
	[InlineData(0, 2, "“A” imported. 2 devices are only in this profile.")]
	[InlineData(1, 2, "“A” imported. 1 device follows the library, 2 are only in this profile.")]
	[InlineData(2, 1, "“A” imported. 2 devices follow the library, 1 is only in this profile.")]
	public void TheNotice_FitsTheNumbers(int following, int own, string text) => Assert.Equal(text, Editor.ImportedText("A", following, own));

	[Fact]
	public async Task WhatIsTooLargeForAProfile_IsRefused()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await ImportAsync(page, [..Encoding.UTF8.GetBytes("{ \"formatVersion\": 1, \"name\": \""), ..Enumerable.Repeat((byte)'a', EditorSession.MaxRequestBytes / 2), ..Encoding.UTF8.GetBytes("\" }")]);

		Assert.Equal("“Combat.sharpsticks.json” is too large for a profile.", page.Text("#picker-error"));
	}

	// ---- A picture that isn't here ---------------------------------------------------------------

	private static DevicePicture[] Pictures(EditorPage page) => [..DevicePictures.Of(page.Host.Stored("flight").Devices!["right"])];

	[Fact]
	public async Task AMissingPicture_CanBeChosen_AndItsZonesStay()
	{
		await using var page = await EditorPage.OpenAsync(_WithPicture);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		Assert.Equal("This picture is not on this PC.", page.Text(".pic-lost"));
		Assert.Equal(["z1"], page.All("#pictures .pz").Select(static zone => zone["data-zone"]));

		var (chosen, other) = (page.Host.Pictures.Save(WebP(2)).Name!, page.Host.Pictures.Save(WebP(3)).Name!);
		await page.ClickAsync("#pic-choose-p1");

		// The user has cancelled that and drops a picture, which is a new one.
		await page.GivePictureAsync(other);
		await page.UntilAsync(() => Pictures(page).Length == 2);
		Assert.True(page.Has(".pic-lost"));

		await page.ClickAsync("#pic-choose-p1");
		await page.GivePictureAsync(chosen, isChosen: true);
		await page.UntilAsync(() => Pictures(page)[0].File == chosen);
		Assert.Equal(("p1", "Front", 1), (Pictures(page)[0].Id, Pictures(page)[0].Name, Pictures(page)[0].Zones.Length));
		Assert.Equal(2, Pictures(page).Length);
		Assert.False(page.Has(".pic-missing"));

		// The missing one itself is shown as soon as somebody has it.
		await page.ClickAsync("#undo");
		Assert.True(page.Has(".pic-lost"));
		await page.GivePictureAsync(page.Host.Pictures.Save(Photo).Name!);
		await page.UntilAsync(() => !page.Has(".pic-lost"));
		await page.ClickAsync("#undo");
		await page.ClickAsync("#redo");
		await page.UntilAsync(() => Pictures(page).Length == 3);
	}

	[Fact]
	public async Task AMissingPicture_IsAskedForOnce_UntilItIsShownAgain()
	{
		await using var page = await EditorPage.OpenAsync(_WithPicture);
		Task ShowAsync(string name) => page.ClickAsync(page.All("#pictures [data-pic-device]").Single(device => device.Text == name));
		await page.ClickAsync("#tab-inputs");
		await ShowAsync("Right stick");
		Assert.True(page.Has(".pic-lost"));
		var asked = page.PicturesAsked;

		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-control='Button 6']");
		Assert.Equal(asked, page.PicturesAsked);

		await ShowAsync("Left stick");
		await ShowAsync("Right stick");
		Assert.Equal(asked + 1, page.PicturesAsked);
	}

	[Fact]
	public async Task AnImport_BringsThePictureThatWasMissing()
	{
		await using var page = await EditorPage.OpenAsync(_WithPicture);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		Assert.True(page.Has(".pic-lost"));

		await ImportAsync(page, FileOf(_Combat, Photo));
		await page.UntilAsync(() => page.Has(".toast[data-about=import]"));
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		Assert.False(page.Has(".pic-lost"));
		Assert.True(page.Has("#pictures img"));
	}

	[Fact]
	public async Task AfterAPictureWasChosen_TheNextOneIsNewAgain()
	{
		await using var page = await EditorPage.OpenAsync(_WithPicture);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		await page.ClickAsync("#pic-choose-p1");
		await page.GivePictureAsync(page.Host.Pictures.Save(WebP(2)).Name!, isChosen: true);
		await page.GivePictureAsync(page.Host.Pictures.Save(WebP(4)).Name!, isChosen: true);
		await page.UntilAsync(() => Pictures(page).Length == 2);
	}
}
