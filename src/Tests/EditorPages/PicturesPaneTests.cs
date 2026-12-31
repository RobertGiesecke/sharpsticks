using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The pane with the pictures of the devices: zones and pictures as the buttons and keys change them, and what the pane says.</summary>
public sealed class PicturesPaneTests
{
	private static readonly ImmutableArray<PictureZone> _Zones =
	[
		new() { Id = "z1", X = 0.1, Y = 0.1, Width = 0.05, Height = 0.05, Button = 12 },
		new() { Id = "z2", X = 0.3, Y = 0.1, Width = 0.05, Height = 0.05, Button = 2 },
		new() { Id = "z3", X = 0.7, Y = 0.1, Width = 0.05, Height = 0.05, Button = 13 },
		new() { Id = "z4", X = 0.7, Y = 0.5, Width = 0.05, Height = 0.05, Axis = Axis.Slider1, LabelX = 1.1, LabelY = 0.6 },
	];

	/// <summary>The profile with pictures of the left stick, each with the same zones.</summary>
	private static ProfileDocument WithPictures(int count, ImmutableArray<PictureZone> zones)
	{
		var devices = EditorProfiles.Flight.Devices!;
		var pictures = Enumerable.Range(1, count).Select(number => new DevicePicture
		{
			Id = $"p{number}", File = $"{number:x64}.webp", Name = $"Side {number}", Width = 800, Height = 600, Zones = zones,
		});
		return EditorProfiles.Flight with { Devices = devices.SetItem("left", DevicePictures.With(devices["left"], [..pictures])) };
	}

	private static string Zone(string id, string picture = "p1") => $"#pz-{picture}-{id}";
	private static string[] Names(EditorPage page) => [..page.All(".pic-view .pic-name").Select(static name => name.Tag == "input" ? name.Value : name.Text)];
	private static string? Tip(EditorPage page, string selector) => page.One(selector)["title"];

	/// <summary>The device of the pictures is shown, on the Inputs tab.</summary>
	private static async Task<EditorPage> OpenAsync(int pictures = 1, ImmutableArray<PictureZone>? zones = null)
	{
		var page = await EditorPage.OpenAsync(WithPictures(pictures, zones ?? _Zones));
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-pic-device='Left stick']");
		return page;
	}

	private static async Task<EditorPage> EditAsync(string zone)
	{
		var page = await OpenAsync();
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync(Zone(zone));
		return page;
	}

	[Fact]
	public async Task EachDeviceHasAButton_AndThePaneSaysWhatThereIsNoPictureOf()
	{
		await using var page = await OpenAsync();
		Assert.Equal(["Left stick", "Right stick", "Pedals"], page.All("[data-pic-device]").Select(static button => button.Text).OrderBy(static name => name == "Pedals").ThenBy(static name => name));

		await page.ClickAsync("[data-pic-device='Pedals']");
		Assert.Equal("No picture of Pedals yet.", page.Text("#pic-empty"));
		Assert.Contains("pedals", page.One("#pic-details")["href"], StringComparison.OrdinalIgnoreCase);

		await page.ClickAsync("#tab-profile");
		Assert.False(page.Has("#pictures"));
	}

	[Fact]
	public async Task HiddenLabels_AreCountedOnceForAllPictures()
	{
		// More than one column can hold. The moved label of each picture is still there.
		await using var page = await OpenAsync(3, [.._Zones, ..Enumerable.Range(0, 60).Select(static index => new PictureZone { Id = $"m{index}", X = 0.015 * index, Y = 0.8, Width = 0.03, Height = 0.03, Button = 20 + index })]);
		var left = page.All(".pz").Count - page.All(".pz-label.shown").Count;

		Assert.True(left > 100);
		Assert.Equal($"{left} labels hidden, point at a zone to see its label", Assert.Single(page.All(".pic-hidden")).Text);

		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("#labels-arrange");
		Assert.Equal("No room for labels, point at a zone to see its label", page.Text(".pic-hidden"));

		await page.ChooseAsync("#labels-shown", "When pointed at");
		Assert.Empty(page.All(".pic-hidden"));
		Assert.Empty(page.All(".pz-label.shown"));
	}

	[Fact]
	public async Task AShortenedLabel_SaysAllOfItsText_WhenPointedAt()
	{
		// Beside three pictures there is no room for the device of an output.
		var trigger = EditorProfiles.Flight.Devices!["right"] with { Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("trigger", new()
		{
			Kind = DeviceGroupKind.Stages, Name = "Stages", Parts = ImmutableSortedDictionary<string, GroupPartDto>.Empty.Add("1", new() { Button = 13 }).Add("2", new() { Button = 14 }),
		}) };
		ImmutableArray<PictureZone> zones = [_Zones[2], _Zones[2] with { Id = "z5", Y = 0.2, Button = 14 }];
		var pictures = Enumerable.Range(1, 3).Select(number => new DevicePicture { Id = $"p{number}", File = $"{number:x64}.webp", Name = "Side", Width = 800, Height = 600, Zones = zones });
		var route = new ButtonRouteDto { Id = "r-long", Layer = "main", Source = new DeviceButtonSourceDto { Device = "right", Button = 14 }, Target = new OutputButtonTargetDto { Output = "vjoy", Button = 50 } };
		await using var page = await EditorPage.OpenAsync(EditorProfiles.Flight with { Devices = EditorProfiles.Flight.Devices.SetItem("right", DevicePictures.With(trigger, [..pictures])), Routes = [..EditorProfiles.Flight.Routes!, route] });
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-pic-device='Right stick']");
		var row = page.All(".pz-row[data-part='2']")[0];
		Assert.Equal("2Button 50", row.Text);

		// The card of the input has it.
		await page.HoverAsync(row);
		await page.PassAsync(500);
		Assert.Contains("· Button 50", page.Text("#control-card-uses"), StringComparison.Ordinal);
		await page.HoverAsync((string?)null);

		// There is none while zones are edited.
		await page.ClickAsync("#pic-edit");
		Assert.Contains("· Button 50\nDrag it", page.All(".pz-row[data-part='2']")[0]["title"], StringComparison.Ordinal);
		Assert.StartsWith("Drag it", page.All(".pz-rows")[0]["title"], StringComparison.Ordinal);
	}

	[Fact]
	public async Task NamesThatBeginTheSame_CanLeaveThatOut()
	{
		await using var page = await OpenAsync();

		Assert.Equal(["Button 12", "Gimbal button", "Button 13", "Brake lever"], page.All(".pz-label .pz-name").Select(static name => name.Text));
		Assert.Equal(["Button 12", "Button 13"], page.All(".pz-label .pz-name .cut").Select(static cut => cut.Text));
	}

	[Fact]
	public async Task AMovedLabel_CanPlaceItselfAgain_AloneAndWithAllOthers()
	{
		await using var page = await EditAsync("z1");
		Assert.True(page.One("#zone-label-free").IsDisabled);
		Assert.Equal("This label was not moved.", Tip(page, "#zone-label-free"));
		Assert.Equal("Let all labels of this device place themselves", Tip(page, "#labels-arrange"));

		await page.ClickAsync(Zone("z4"));
		Assert.Equal(("Let the label of this zone place itself", "Let the label of this zone place itself"), (Tip(page, "#zone-label-free"), page.One("#zone-label-free")["aria-label"]));
		await page.ClickAsync("#zone-label-free");
		Assert.True(page.One("#zone-label-free").IsDisabled);
		Assert.Equal("No label was moved.", Tip(page, "#labels-arrange"));

		await page.ClickAsync("#undo");
		await page.ClickAsync("#labels-arrange");
		Assert.True(page.One("#labels-arrange").IsDisabled);
	}

	[Fact]
	public async Task ThePlaceOfALabel_IsInTheProfile_AndOneUndoBringsItBack()
	{
		await using var page = await EditAsync("z4");
		Assert.Equal((1.1, 0.6), Stored());

		foreach (var button in (string[])["#zone-label-free", "#labels-arrange"])
		{
			await page.ClickAsync(button);
			await page.UntilAsync(() => Stored() == (null, null));
			await page.ClickAsync("#undo");
			await page.UntilAsync(() => Stored() == (1.1, 0.6));
		}

		(double?, double?) Stored()
		{
			var zone = DevicePictures.Of(page.Host.Stored("flight").Devices!["left"])[0].Zones.Single(static zone => zone.Id == "z4");
			return (zone.LabelX, zone.LabelY);
		}
	}

	[Fact]
	public async Task WhichLabelsAreShown_IsRememberedOnThisPc_AndNotInTheProfile()
	{
		await using var page = await OpenAsync();
		var stored = page.Host.Store.Read("flight");
		Assert.Equal(4, Shown().Length);

		// Also a label that was moved is only there with a route.
		await page.ClickAsync("#pic-edit");
		await page.ChooseAsync("#labels-shown", "With a route");
		Assert.NotEmpty(Shown());
		Assert.True(Shown().Length < 4);
		Assert.DoesNotContain(Shown(), static text => text.Contains("No route", StringComparison.Ordinal));

		await page.ChooseAsync("#labels-shown", "When pointed at");
		Assert.Empty(Shown());
		await page.ReloadAsync();
		await page.UntilAsync(() => page.Has(Zone("z1")));
		Assert.Empty(Shown());
		Assert.Equal(stored, page.Host.Store.Read("flight"));

		string[] Shown() => [..page.All(".pz-label.shown").Select(static label => label.Text)];
	}

	[Fact]
	public async Task TheToolsOfAZone_ChangeIt()
	{
		await using var page = await EditAsync("z2");
		Assert.True(page.One(Zone("z2")).HasClass("sel"));
		Assert.Equal("Gimbal button", page.One("#zone-name").Value);

		await page.ClickAsync("#zone-shape");
		Assert.True(page.One(Zone("z2")).HasClass("round"));
		Assert.Equal("Rectangle", page.Text("#zone-shape"));

		await page.ClickAsync("#zone-delete");
		Assert.False(page.Has(Zone("z2")));
		await page.ClickAsync("#undo");
		Assert.True(page.Has(Zone("z2")));

		await page.FocusAsync(Zone("z1"));
		await page.PressAsync("Delete");
		Assert.False(page.Has(Zone("z1")));
	}

	[Fact]
	public async Task Pictures_AreMovedAndRemoved()
	{
		await using var page = await OpenAsync(3);
		await page.ClickAsync("#pic-edit");

		await page.ClickAsync(page.All("[aria-label='Move left']")[^1]);
		Assert.Equal(["Side 1", "Side 3", "Side 2"], Names(page));
		await page.ClickAsync(page.All("[aria-label='Remove picture']")[1]);
		Assert.Equal(["Side 1", "Side 2"], Names(page));
		await page.ClickAsync("#undo");
		Assert.Equal(["Side 1", "Side 3", "Side 2"], Names(page));

		await page.ClickAsync("#pic-edit");
		Assert.Empty(page.All(".pz-grip"));
	}

	[Fact]
	public async Task AClickOnAZone_SelectsItsInput_AndADoubleClickGoesToItsName()
	{
		await using var page = await OpenAsync();

		await page.ClickAsync(Zone("z2"));
		Assert.Equal("Button 2", page.One("#control-selected")["data-control"]);
		Assert.True(page.One(Zone("z2")).HasClass("cur"));

		await page.DoubleClickAsync(Zone("z2"));
		Assert.Equal("true", page.One("#pic-edit")["aria-pressed"]);
		Assert.Equal("zone-name", page.FocusedId);
	}

	[Fact]
	public async Task ThePane_CanBeFoldedAway()
	{
		await using var page = await OpenAsync();

		await page.ClickAsync("#pic-hide");
		Assert.Empty(page.All(".pic-view"));
		Assert.Equal("Show pictures", page.Text("#pic-hide"));
		await page.ClickAsync("#pic-hide");
		Assert.Single(page.All(".pic-view"));
	}

	[Fact]
	public async Task APictureWhoseFileIsMissing_SaysSo_AndIsNotAskedForAgainAndAgain()
	{
		await using var page = await OpenAsync();
		await page.UntilAsync(() => page.Has(".pic-missing"));
		var asked = page.PicturesAsked;

		await Task.Delay(50);
		Assert.InRange(page.PicturesAsked, asked, asked + 1);
	}

	[Fact]
	public async Task ANewPictureAndADeletedZone_AreSeenInAnotherWindow_WhichKeepsItsPlace()
	{
		await using var windows = await TwoWindows.OpenAsync(new(WithPictures(1, _Zones)));
		var (here, there) = windows;
		await windows.DoAsync(static async page =>
		{
			await page.ClickAsync("#tab-inputs");
			await page.ClickAsync("[data-pic-device='Left stick']");
		});

		await here.GivePictureAsync($"{9:x64}.webp");
		await windows.UntilAsync(() => there.All(".pic-view").Count == 2);

		await there.ClickAsync("[data-pic-device='Right stick']");
		await here.ClickAsync("#pic-edit");
		await here.MenuAsync(Zone("z1"));
		await here.ChooseInMenuAsync("Delete zone");
		await windows.UntilAsync(() => DevicePictures.Of(here.Host.Stored("flight").Devices!["left"])[0].Zones.Length == _Zones.Length - 1);
		Assert.Equal("No picture of Right stick yet.", there.Text("#pic-empty"));
		await there.ClickAsync("[data-pic-device='Left stick']");
		Assert.False(there.Has(Zone("z1")));
		Assert.True(there.Has(Zone("z2")));
	}
}
