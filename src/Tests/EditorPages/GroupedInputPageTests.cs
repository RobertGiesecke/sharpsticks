using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What the page says about an input that is a part of a wheel or a hat: which button it is, and what the other parts are.</summary>
public sealed class GroupedInputPageTests
{
	private static ImmutableSortedDictionary<string, GroupPartDto> Parts(params (string Key, GroupPartDto Part)[] parts) => parts.ToImmutableSortedDictionary(static part => part.Key, static part => part.Part);

	/// <summary>The right stick has a wheel, one part of which has a name of its own, and a hat that is reported as buttons too.</summary>
	private static ProfileDocument Profile(GroupShownAs? wheelAs = null, params PictureZone[] zones)
	{
		var right = EditorProfiles.Flight.Devices!["right"];
		right = right with
		{
			Buttons = right.Buttons!.Add("15", new() { Name = "Zoom out" }),
			Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty
				.Add("wheel", new()
				{
					Kind = DeviceGroupKind.Wheel, Name = "Wheel", ShowAs = wheelAs,
					Parts = Parts(("up", new() { Button = 14 }), ("down", new() { Button = 15 }), ("press", new() { Button = 19 }), ("pressHarder", new() { Button = 13 })),
				})
				.Add("hat", new()
				{
					Kind = DeviceGroupKind.Hat, Name = "Castle",
					Parts = Parts(("up", new() { Button = 26, Hat = 2, Direction = HatDirection.Up }), ("down", new() { Button = 27, Hat = 2, Direction = HatDirection.Down }), ("press", new() { Button = 30 })),
				}),
		};
		if (zones.Length > 0)
		{
			right = DevicePictures.With(right, [new() { Id = "p1", File = $"{1:x64}.webp", Name = "Side", Width = 800, Height = 600, Zones = [..zones] }]);
		}

		return EditorProfiles.Flight with { Devices = EditorProfiles.Flight.Devices.SetItem("right", right) };
	}

	private static async Task<EditorPage> OpenAsync(ProfileDocument profile)
	{
		var page = await EditorPage.OpenAsync(profile);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All(".ctl-devices button").Single(static button => button.Text == "Right stick"));
		return page;
	}

	private static PageElement Row(EditorPage page, string control) => page.All(".row.ctl").Single(row => row["data-control"] == control);

	/// <summary>The list of the whole control in the open card, with a star at each part that the card is about.</summary>
	private static string[] Pieces(EditorPage page) =>
		[..page.All("#control-card .card-piece").Select(static piece => $"{(piece["aria-current"] == "true" ? "*" : null)}{string.Join(' ', piece.All("span:not(.part-sign)").Select(static text => text.Text))}")];

	private static string? Line(EditorPage page, string label) => page.All($"#control-card [data-line={label}]").SingleOrDefault()?.Text;

	[Fact]
	public async Task TheSymbolsOfAGroupInDevices_HaveTheCardsOfTheirInputs_AndItsNameThatOfTheWhole()
	{
		await using var page = await OpenAsync(Profile());
		await page.ClickAsync("#tab-devices");
		await page.ClickAsync("[data-device='device/right']");
		var symbols = page.All("[data-group=wheel] .gr-row .carded.gr-part-sign");
		Assert.Equal(4, symbols.Count);

		Assert.StartsWith("Zoom out", await page.CardAsync(symbols[1]), StringComparison.Ordinal);
		Assert.Equal(["up Button 14", "*down Button 15", "press Button 19", "press harder Button 13"], Pieces(page));
		Assert.StartsWith("Wheel press", await page.CardAsync(symbols[2]), StringComparison.Ordinal);

		Assert.StartsWith("Wheel", await page.CardAsync("[data-group=wheel] .gr-row b .carded"), StringComparison.Ordinal);
		Assert.Equal(["up Button 14", "down Button 15", "press Button 19", "press harder Button 13"], Pieces(page));

		// A click on a symbol is one on the row.
		await page.ClickAsync(page.All("[data-group=wheel] .gr-row .carded.gr-part-sign")[0]);
		Assert.Equal("true", page.One("[data-group=wheel] .gr-row")["aria-expanded"]);
	}

	/// <summary>With a space between them, and once for a wheel that is called that.</summary>
	[Fact]
	public async Task AGroupInDevices_HasItsKindBehindItsName()
	{
		var profile = Profile();
		var right = profile.Devices!["right"];
		var trigger = new DeviceGroupDto { Kind = DeviceGroupKind.Stages, Name = "Trigger", Parts = Parts(("1", new() { Button = 1 }), ("2", new() { Button = 2 })) };
		await using var page = await OpenAsync(profile with { Devices = profile.Devices.SetItem("right", right with { Groups = right.Groups!.Add("trigger", trigger) }) });
		await page.ClickAsync("#tab-devices");
		await page.ClickAsync("[data-device='device/right']");

		Assert.Equal(["Castle hat switch", "Trigger button with stages", "Wheel"], page.All("[data-group] .gr-row > .nm").Select(static name => name.Text).Order());
	}

	[Fact]
	public async Task TheListOfInputs_HasWhatTheDeviceCallsAPart_DimBehindIt()
	{
		await using var page = await OpenAsync(Profile());

		Assert.Equal(("Wheel up", "Button 14"), (Row(page, "Button 14").One(".with-hw > .nm").Text, Row(page, "Button 14").One(".with-hw > .hw").Text));
		Assert.Equal(("Castle down", "Button 27, Hat 2 down"), (Row(page, "Button 27").One(".with-hw > .nm").Text, Row(page, "Button 27").One(".with-hw > .hw").Text));
		Assert.Empty(Row(page, "Button 5").All(".hw"));

		// With a name of its own, all three are there.
		Assert.Contains("Wheel down", Row(page, "Button 15").Text, StringComparison.Ordinal);
		Assert.Contains("Button 15", Row(page, "Button 15").Text, StringComparison.Ordinal);
		Assert.Contains("Zoom out", Row(page, "Button 15").Text, StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheCardOfAPart_SaysItsButton_AndListsTheWholeControl()
	{
		await using var page = await OpenAsync(Profile());

		await page.CardAsync(Row(page, "Button 14").One(".carded"));
		Assert.Equal("reported as Button 14", Line(page, "Input"));
		Assert.Equal(["*up Button 14", "down Button 15", "press Button 19", "press harder Button 13"], Pieces(page));

		await page.CardAsync(Row(page, "Button 15").One(".carded"));
		Assert.Equal("Wheel down, reported as Button 15", Line(page, "Input"));

		// Reported twice: both, and in the list too.
		await page.CardAsync(Row(page, "Button 27").One(".carded"));
		Assert.Equal("reported as Button 27 and Hat 2 down", Line(page, "Input"));
		Assert.Equal(["up Button 26, Hat 2 up", "*down Button 27, Hat 2 down", "press Button 30"], Pieces(page));

		// Without a group there is no such list.
		await page.CardAsync(Row(page, "Button 5").One(".carded"));
		Assert.Empty(Pieces(page));
	}

	[Fact]
	public async Task AnotherPartInTheCard_LeadsToItsLine()
	{
		await using var page = await OpenAsync(Profile());
		await page.CardAsync(Row(page, "Button 14").One(".carded"));

		await page.ClickAsync("#control-card a[data-part=press]");

		Assert.Equal("Button 19", page.One("#control-selected")["data-control"]);
	}

	[Fact]
	public async Task ShownAsItsButtons_TheCardSaysThePart()
	{
		await using var page = await OpenAsync(Profile(GroupShownAs.Input));
		Assert.Empty(Row(page, "Button 14").All(".hw"));

		await page.CardAsync(Row(page, "Button 14").One(".carded"));

		Assert.Equal("Wheel up, reported as Button 14", Line(page, "Input"));
		Assert.Equal("*up Button 14", Pieces(page)[0]);
	}

	[Theory]
	[InlineData("b14", "Button 14")]
	[InlineData("button 14", "Button 14")]
	[InlineData("h2 down", "Button 27")]
	public async Task TheListAndTheSearch_FindAPartByItsShortName(string typed, string control)
	{
		await using var page = await OpenAsync(Profile());
		await page.FocusAsync("#controls");
		await page.TypeAsync(typed);
		Assert.Contains(page.All(".row.ctl"), row => row["data-control"] == control && row.All("mark").Any());

		var name = control == "Button 14" ? "Wheel up" : "Castle down";
		await page.ClickAsync("#search-open");
		await page.TypeAsync(typed);
		Assert.Contains(page.All("#search-list .row"), row => row.All(".nm").First().Text == name);
	}

	[Fact]
	public async Task InAPicker_TheInputWithExactlyThatName_ComesFirst()
	{
		await using var page = await OpenAsync(Profile());
		await page.ClickAsync("#tab-routes");
		await page.ClickAsync("#route-add");
		await page.TypeAsync("h2 down");

		var rows = page.All("#pick-list .pick-row");
		Assert.Equal("Castle down", rows[0].One(".with-hw > .nm").Text);
		Assert.Contains(rows, static row => row.All(".nm").First().Text == "Hat 2 down left");
	}

	[Fact]
	public async Task AZoneForTheWholeControl_AndTheNameOnItsLabel_HaveTheCardOfIt()
	{
		// With a route its label has a line for each part.
		var profile = Profile(null, new PictureZone { Id = "z1", X = 0.3, Y = 0.3, Width = 0.2, Height = 0.2, Group = "wheel" });
		var route = new ButtonRouteDto { Id = "r-19", Layer = "main", Source = new DeviceButtonSourceDto { Device = "right", Button = 19 }, Target = new OutputButtonTargetDto { Output = "vjoy", Button = 50 } };
		await using var page = await OpenAsync(profile with { Routes = [..profile.Routes!, route] });

		foreach (var place in (string[])[".pz.whole", ".pz-rows .pz-name"])
		{
			Assert.StartsWith("Wheel", await page.CardAsync(place), StringComparison.Ordinal);
			Assert.Equal(["up Button 14", "down Button 15", "press Button 19", "press harder Button 13"], Pieces(page));
		}

		await page.CardAsync(".pz-row[data-part=down]");
		Assert.Equal("*down Button 15", Pieces(page)[1]);
	}
}
