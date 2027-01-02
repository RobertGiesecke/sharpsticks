using System.Collections.Immutable;
using System.Security.Cryptography;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The pictures of a device in the editor: zones of inputs that are parts of one control, and their label.</summary>
public sealed class PicturesPageTests
{
	private const string Tools = "#zone-linked";

	private static PictureZone Zone(string id, int button, double x, double y) => new() { Id = id, X = x, Y = y, Width = 0.06, Height = 0.06, Button = button };

	private static ProfileDocument Profile(DeviceGroupDto? group, params ImmutableArray<PictureZone> zones) => EditorProfiles.Flight with
	{
		Devices = EditorProfiles.Flight.Devices!.SetItem("right", DevicePictures.With(
			EditorProfiles.Flight.Devices!["right"] with { Groups = group is null ? null : ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("castle", group) },
			[new() { Id = "p1", File = new string('a', 64) + ".webp", Name = "Front", Width = 800, Height = 600, Zones = zones }])),
	};

	private static DeviceGroupDto Hat(params (string Part, int Button)[] parts) => new()
	{
		Kind = DeviceGroupKind.Hat, Name = "Castle", Parts = parts.ToImmutableSortedDictionary(static part => part.Part, static part => new GroupPartDto { Button = part.Button }),
	};

	private static readonly DeviceGroupDto Castle = Hat(("up", 16), ("right", 18), ("down", 17), ("left", 19), ("press", 22));

	private static async Task<EditorPage> OpenAsync(ProfileDocument profile)
	{
		var page = await EditorPage.OpenAsync(profile);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		return page;
	}

	private static string[] Zones(EditorPage page) => [..page.All("#pictures .pz").Select(static zone => zone["data-zone"]!)];
	private static string[] Rows(EditorPage page) => [..page.All("#pictures .pz-row").Select(static row => $"{row["data-part"]} {row.Text}")];
	private static string[] Offered(EditorPage page) => [..page.All($"{Tools} button").Where(static button => button["id"] is not "zone-tilt-copy").Select(static button => button.Text)];
	private static string? Selected(EditorPage page) => page.All("#pictures .pz.sel").SingleOrDefault()?["data-zone"];

	[Fact]
	public async Task ZonesAreAddedForTheOtherParts_AndTheSelectedOneStays()
	{
		await using var page = await OpenAsync(Profile(Castle, Zone("z1", 18, 0.5, 0.5)));

		// Alone it has a label as any other.
		Assert.Equal("Hat eastMacro (2 steps)", page.Text("#pictures .pz .pz-label"));
		Assert.False(page.Has("#pictures .pz-rows"));
		await page.ClickAsync("#pic-edit");
		Assert.False(page.Has(Tools));
		await page.ClickAsync("[data-zone=z1]");
		Assert.Equal(["up", "down", "left", "press", "All 4", "One zone for all"], Offered(page));

		await page.ClickAsync("#zone-add-up");
		Assert.Equal(("z1", 2), (Selected(page), Zones(page).Length));
		Assert.Equal(["down", "left", "press", "All 3", "One zone for all"], Offered(page));
		Assert.Equal(["up No route", "right Macro (2 steps)"], Rows(page));
		Assert.Equal("Castle", page.Text("#pictures .pz-rows .pz-name"));

		await page.ClickAsync("#zone-add-all");
		Assert.Equal(("z1", 5), (Selected(page), Zones(page).Length));
		Assert.Equal(["One zone for all", "Split labels"], Offered(page));

		// Each of them is one step.
		await page.ClickAsync("#undo");
		Assert.Equal(2, Zones(page).Length);
		await page.ClickAsync("#undo");
		Assert.Equal(["z1"], Zones(page));
	}

	/// <summary>The symbols are light with a dark edge, and nobody sees that on a white drawing.</summary>
	[Fact]
	public async Task AZone_IsDrawnDark_WhereThePictureIsLight()
	{
		byte[] photo = [.."RIFF"u8, 1, 0, 0, 0, .."WEBPVP8 "u8, 1];
		var profile = Profile(Castle, Zone("dark", 18, 0.1, 0.5), Zone("light", 16, 0.6, 0.5), Zone("clear", 17, 0.9, 0.5));
		var right = profile.Devices!["right"];
		var host = new EditorHost(profile with { Devices = profile.Devices.SetItem("right", DevicePictures.With(right, [DevicePictures.Of(right)[0] with { File = Convert.ToHexStringLower(SHA256.HashData(photo)) + ".webp" }])) });
		host.Pictures.Save(photo);
		await using var page = await EditorPage.OpenAsync(host);
		page.PictureLight = [..Enumerable.Repeat<double[]>([..Enumerable.Repeat(0.2, 20), ..Enumerable.Repeat(0.9, 14), ..Enumerable.Repeat(-1.0, 6)], 30)];
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Right stick"));
		await page.UntilAsync(() => Ground("light") == "on-light");
		Assert.Equal((null, "on-page"), (Ground("dark"), Ground("clear")));

		string? Ground(string zone) => page.One($"#pictures [data-zone={zone}]")["class"]!.Split(' ').SingleOrDefault(static name => name.StartsWith("on-", StringComparison.Ordinal));
	}

	[Fact]
	public async Task OneZoneForAll_HasASymbolAndALineForEachPart()
	{
		await using var page = await OpenAsync(Profile(Castle, Zone("z1", 18, 0.5, 0.5), Zone("z2", 16, 0.4, 0.4), Zone("z3", 1, 0.2, 0.2)));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.ClickAsync("#zone-join");

		Assert.Equal(["z1", "z3"], Zones(page));
		Assert.Equal("z1", Selected(page));
		Assert.Equal(["up", "right", "down", "left", "press"], page.All("[data-zone=z1] .pz-sign").Select(static sign => sign["data-part"]));
		Assert.Equal(["up No route", "right Macro (2 steps)", "down No route", "left No route", "press No route"], Rows(page));
		Assert.Equal(["One zone each"], Offered(page));
		Assert.Equal("Castle", page.One("#zone-name").Value);

		await page.ClickAsync("#zone-split");
		Assert.Equal(("z1", 6), (Selected(page), Zones(page).Length));
		await page.ClickAsync("#undo");
		await page.ClickAsync("#undo");
		Assert.Equal(["z1", "z2", "z3"], Zones(page).Order());
	}

	[Fact]
	public async Task AZoneThatGetsAWholeControl_LooksAtOnceAsAfterSplittingAndJoiningIt()
	{
		await using var page = await OpenAsync(Profile(Castle, Zone("z1", 3, 0.5, 0.5)));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.ClickAsync("#zone-assign");
		await page.ClickAsync(page.All("#pick-list .pick-row").Single(static row => row.Text.Contains("one zone for up, right, down, left", StringComparison.Ordinal)));

		var assigned = page.One("[data-zone=z1]");
		Assert.True(assigned.HasClass("round"));
		Assert.Equal(5, page.All("[data-zone=z1] .pz-sign").Count());
		Assert.Equal(["One zone each"], Offered(page));

		await page.ClickAsync("#undo");
		Assert.False(page.Has("[data-zone=z1] .pz-sign") || page.One("[data-zone=z1]").HasClass("round"));
	}

	[Fact]
	public async Task ZonesThatLieTogether_HaveOneLine_AndEachMarksItsText()
	{
		await using var page = await OpenAsync(Profile(Castle, Zone("z1", 18, 0.26, 0.5), Zone("z2", 16, 0.2, 0.44), Zone("z3", 17, 0.7, 0.9)));

		// The third one lies apart.
		Assert.Equal(["z3"], page.All("#pictures .pz").Where(static zone => zone.Find(".pz-line") is { } line && !line.HasClass("several")).Select(static zone => zone["data-zone"]));
		Assert.Single(page.All("#pictures .pz-line.several"));

		// Pointing at the text marks the zone, and the other way round.
		await page.HoverAsync(".pz-row[data-part=right]");
		Assert.Equal(("z1", "right"), Marked());
		await page.HoverAsync("[data-zone=z3]");
		Assert.Equal(("z3", "down"), Marked());
		await page.HoverAsync((string?)null);
		Assert.False(page.Has(".pz-at") || page.Has(".pz-row.at"));

		(string?, string?) Marked() => (Assert.Single(page.All("#pictures .pz"), static zone => zone.Find(".pz-at") is not null)["data-zone"], Assert.Single(page.All(".pz-row.at"))["data-part"]);
	}

	[Theory]
	[InlineData(0.1, true)]
	[InlineData(0.8, false)]
	public async Task TheLabelOfAGroup_IsMirroredLeftOfThePicture(double x, bool isLeft)
	{
		await using var page = await OpenAsync(Profile(Castle, Zone("z1", 18, x, 0.5), Zone("z2", 16, x, 0.4), Zone("z3", 1, 0.9 - x, 0.2)));
		Assert.Equal(isLeft, page.One("#pictures .pz-rows").HasClass("left"));
	}

	[Fact]
	public async Task PicturesSideBySide_HaveTheirOwnZones_OfTheSameControl()
	{
		var profile = Profile(Castle, Zone("z1", 18, 0.5, 0.5));
		var right = profile.Devices!["right"];
		await using var page = await OpenAsync(profile with
		{
			Devices = profile.Devices.SetItem("right", DevicePictures.With(right, DevicePictures.Of(right).Add(new()
			{
				Id = "p2", File = new string('b', 64) + ".webp", Name = "Back", Width = 800, Height = 600, Zones = [Zone("z1", 16, 0.2, 0.2), Zone("z2", 17, 0.2, 0.4)],
			}))),
		});
		string[] Of(string picture) => [..page.All("#pictures .pz").Select(static zone => zone["id"]!).Where(id => id.StartsWith($"pz-{picture}-", StringComparison.Ordinal))];
		await page.ClickAsync("#pic-edit");

		// What has a zone on the one can still get one on the other.
		await page.ClickAsync("#pz-p2-z1");
		Assert.Equal(["right", "left", "press", "All 3", "One zone for all"], Offered(page));
		await page.ClickAsync("#pz-p1-z1");
		Assert.Equal(["up", "down", "left", "press", "All 4", "One zone for all"], Offered(page));
		await page.ClickAsync("#zone-add-up");
		Assert.Equal((2, 2), (Of("p1").Length, Of("p2").Length));

		await page.ClickAsync("#pz-p2-z1");
		await page.ClickAsync("#zone-join");
		Assert.Equal((2, 1), (Of("p1").Length, Of("p2").Length));
		Assert.Equal(["Castle", "Castle"], page.All("#pictures .pz-rows .pz-name").Select(static name => name.Text));
		await page.ClickAsync("#undo");
		Assert.Equal((2, 2), (Of("p1").Length, Of("p2").Length));
	}

	[Fact]
	public async Task APartWithoutAnInput_AsksForItFirst()
	{
		await using var page = await OpenAsync(Profile(Hat(("right", 18)), Zone("z1", 18, 0.5, 0.5)));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		Assert.Equal(["up…", "down…", "left…", "press…"], Offered(page));

		await page.ClickAsync("#zone-add-down");
		Assert.Equal("Which input is Castle down?", page.One("#picker")["aria-label"]);
		await page.TypeAsync("button 17");
		await page.PressAsync("Enter");
		Assert.Equal(2, Zones(page).Length);
		Assert.Equal(["right Macro (2 steps)", "down No route"], Rows(page));

		// Both are one step.
		await page.ClickAsync("#undo");
		Assert.Equal(["z1"], Zones(page));
		await page.ClickAsync("[data-zone=z1]");
		Assert.Equal(["up…", "down…", "left…", "press…"], Offered(page));
	}

	[Fact]
	public async Task AnInputWithoutAGroup_CanBeLinkedFromItsZone()
	{
		await using var page = await OpenAsync(Profile(null, Zone("z1", 13, 0.5, 0.5)));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		Assert.Equal(["Part of a hat, trigger or wheel…"], Offered(page));

		await page.ClickAsync("#zone-group");
		await page.TypeAsync("scroll wheel, up");
		await page.PressAsync("Enter");
		Assert.Equal(["down…", "press…", "press harder…"], Offered(page));
		Assert.Equal("Wheel", page.Text($"{Tools} b"));
	}

	[Fact]
	public async Task AnAxisWithoutAGroup_CanOnlyBePartOfAStick()
	{
		await using var page = await OpenAsync(Profile(null, Zone("z1", 13, 0.5, 0.5) with { Button = null, Axis = Axis.Rx }));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");

		Assert.Equal(["Part of a stick…"], Offered(page));
		Assert.Equal("Say that this axis is one direction of a stick, or its twist.", page.One("#zone-group")["title"]);
	}

	[Fact]
	public async Task TheNarrowTools_SayThatTheyAdd()
	{
		await using var page = await OpenAsync(Profile(Castle, Zone("z1", 18, 0.5, 0.5)));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");

		Assert.Equal(["Add zone for", "Add"], page.All($"{Tools} span.d").Select(static text => text.Text));
	}

	[Fact]
	public async Task PointingAtAZone_MarksItsLineInTheSharedLabel_AlsoWithoutASymbol()
	{
		await using var page = await OpenAsync(Profile(Castle, Zone("z1", 18, 0.5, 0.5), Zone("z2", 16, 0.4, 0.4) with { Width = 0.01, Height = 0.01 }));
		Assert.True(page.One("[data-zone=z2]").HasClass("no-sign"));
		Assert.Empty(Marked());

		await page.HoverAsync("[data-zone=z2]");
		Assert.Equal(["up"], Marked());
		await page.HoverAsync("[data-zone=z1]");
		Assert.Equal(["right"], Marked());
		await page.HoverAsync((string?)null);
		Assert.Empty(Marked());

		string[] Marked() => [..page.All(".pz-row.at").Select(static row => row["data-part"]!)];
	}

	[Fact]
	public async Task OnlyTheSelectedZone_HasASquareToResizeIt_AndASmallOneHasNoSymbol()
	{
		await using var page = await OpenAsync(Profile(Castle, Zone("z1", 18, 0.5, 0.5), Zone("z2", 16, 0.4, 0.4) with { Width = 0.01, Height = 0.01 }));
		Assert.False(page.One("[data-zone=z1]").HasClass("no-sign"));
		Assert.True(page.One("[data-zone=z2]").HasClass("no-sign"));

		await page.ClickAsync("#pic-edit");
		Assert.False(page.Has(".pz-grip"));
		await page.ClickAsync("[data-zone=z2]");
		Assert.True(page.Has("[data-zone=z2] .pz-grip"));
		Assert.Single(page.All(".pz-grip"));
	}

	[Fact]
	public async Task AClick_SelectsThePart_OfALineAndOfAZone()
	{
		await using var page = await OpenAsync(Profile(Castle, Zone("z1", 18, 0.5, 0.5), Zone("z2", 16, 0.4, 0.4)));

		await page.ClickAsync("#pictures .pz-row[data-part=up]");
		Assert.Equal("Button 16", page.One("#controls .row.ctl.on")["data-control"]);
		Assert.True(page.One("[data-zone=z2]").HasClass("cur") && page.One(".pz-row[data-part=up]").HasClass("cur"));
		Assert.False(page.One("[data-zone=z1]").HasClass("cur"));

		await page.ClickAsync("[data-zone=z1]");
		Assert.Equal("Button 18", page.One("#controls .row.ctl.on")["data-control"]);
	}

	[Fact]
	public async Task TheWholeControl_IsOfferedFirst_ForANewZone()
	{
		await using var page = await OpenAsync(Profile(Castle, Zone("z1", 13, 0.5, 0.5)));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z1]");
		await page.ClickAsync("#zone-assign");

		Assert.StartsWith("Castle", page.All("#pick-list .pick-row")[0].Text);
		await page.TypeAsync("castle");
		await page.PressAsync("Enter");
		Assert.True(page.One("[data-zone=z1]").HasClass("whole"));
		Assert.Equal(5, Rows(page).Length);
	}

	[Fact]
	public async Task WithoutGroups_AZoneIsWhatItWas()
	{
		await using var page = await OpenAsync(Profile(null, Zone("z1", 1, 0.5, 0.5), Zone("z2", 2, 0.4, 0.4) with { Button = null, Hat = 1 }, Zone("z3", 2, 0.1, 0.1) with { Button = null }));

		Assert.Equal(["TriggerFire", "Hat 1No route", "Unassigned"], page.All("#pictures .pz .pz-label").Select(static label => label.Text));
		Assert.False(page.Has("#pictures .pz-block") || page.Has("#pictures .pz-signs"));
		await page.ClickAsync("#pic-edit");
		await page.ClickAsync("[data-zone=z2]");
		Assert.Empty(Offered(page));
		await page.ClickAsync("[data-zone=z3]");
		Assert.Empty(Offered(page));
	}
}
