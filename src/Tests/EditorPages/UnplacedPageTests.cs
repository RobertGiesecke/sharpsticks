using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What the profile uses of a device is at its picture, also if nobody has drawn a zone for it.</summary>
public sealed class UnplacedPageTests
{
	private static readonly PictureLight Three = new("contoso.light", "Contoso.Stick", """{"light":3}""");

	private static PictureZone Zone(string id, double x, int? button = null, PictureLight? light = null) => new() { Id = id, X = x, Y = 0.1, Width = 0.06, Height = 0.06, Button = button, Light = light };

	/// <summary>The left stick has a light with two rules. Button 1 is in one of them.</summary>
	private static async Task<EditorPage> OpenAsync(ImmutableArray<PictureZone>? zones, string routes = "", Func<DeviceDto, DeviceDto>? change = null)
	{
		var gear = ValueOutputPageTests.Gear();
		var left = change?.Invoke(gear.Devices!["left"]) ?? gear.Devices!["left"];
		if (zones is { } drawn)
		{
			left = DevicePictures.With(left, [new() { Id = "p1", File = new string('a', 64) + ".webp", Name = "Front", Width = 800, Height = 600, Zones = drawn }]);
		}

		var profile = gear with { Devices = gear.Devices!.SetItem("left", left), Routes = EditorProfiles.Change("x", $$""" "routes": [{{routes}}] """).Routes };
		var page = await EditorPage.OpenAsync(new EditorHost(ValueOutputPageTests.Kinds, profile).With(EditorProfiles.Connected));
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync(page.All("#pictures [data-pic-device]").Single(static device => device.Text == "Left stick"));
		return page;
	}

	private static string Route(string id, int button, string layer = "main") =>
		$$"""{ "kind": "button", "id": "{{id}}", "layer": "{{layer}}", "source": { "kind": "button", "device": "left", "button": {{button}} }, "target": { "kind": "key", "key": "F5" } }""";

	private static string[] Unplaced(EditorPage page) => [..page.All("#pic-unplaced .pic-un").Select(static control => string.Join(" | ", control.All(".pz-name, .pz-use").Select(static part => part.Text)))];
	private static PictureZone[] Stored(EditorPage page) => [..DevicePictures.Of(page.Host.Edited("lights").Devices!["left"]).Single().Zones];
	private static Task PickAsync(EditorPage page, string name) => page.ClickAsync(page.All("#pic-unplaced .pic-un").Single(control => control.One(".pz-name").Text == name));

	[Fact]
	public async Task ALightAndItsButton_AreThere_AndLeadToWhatTheyAre()
	{
		await using var page = await OpenAsync([]);
		Assert.StartsWith("Not on the picture:", page.One("#pic-unplaced").Text, StringComparison.Ordinal);
		var unplaced = Unplaced(page);
		Assert.Equal("Stick light 3 | Left trigger, mode Gimbals", unplaced[0]);
		Assert.Contains(unplaced, static text => text.StartsWith("Left trigger | ", StringComparison.Ordinal));
		Assert.DoesNotContain(unplaced, static text => text.Contains("No route", StringComparison.Ordinal));

		await PickAsync(page, "Left trigger");
		Assert.Equal("Button 1", page.One("#control-selected")["data-control"]);
		await PickAsync(page, "Stick light 3");
		Assert.True(page.One("#tab-outputs").HasClass("on"));
		Assert.True(page.Has("#value-rules"));
	}

	[Fact]
	public async Task WhatHasAZone_IsNotThere_OneByOne()
	{
		await using var page = await OpenAsync([Zone("z1", 0.1, 1)], Route("r5", 5));
		var unplaced = Unplaced(page);
		Assert.Contains("Stick light 3 | Left trigger, mode Gimbals", unplaced);
		Assert.DoesNotContain(unplaced, static text => text.StartsWith("Left trigger", StringComparison.Ordinal));
		Assert.Contains(unplaced, static text => text.StartsWith("Button 5 | ", StringComparison.Ordinal) && text.Contains("F5", StringComparison.Ordinal));
		Assert.DoesNotContain(unplaced, static text => text.StartsWith("Button 6", StringComparison.Ordinal));
	}

	[Fact]
	public async Task WhileEditing_AClickAddsTheZone_AndUndoTakesItAway()
	{
		await using var page = await OpenAsync([Zone("z1", 0.1, 1)], Route("r5", 5));
		await page.ClickAsync("#pic-edit");
		Assert.StartsWith("Not on the picture, click to add:", page.One("#pic-unplaced").Text, StringComparison.Ordinal);
		await PickAsync(page, "Stick light 3");
		await PickAsync(page, "Button 5");
		Assert.True(page.One("[data-zone=z3]").HasClass("sel"));

		await page.UntilAsync(() => Stored(page).Length == 3);
		var (light, button) = (Stored(page)[1], Stored(page)[2]);
		Assert.Equal((Three, (int?)null), (light.Light, light.Button));
		Assert.Equal((null, 5), (button.Light, button.Button));
		Assert.InRange(light.X + light.Width / 2.0, 0.49, 0.51);
		Assert.False(ZoneCover.Overlap(light, button));
		Assert.DoesNotContain(Unplaced(page), static text => text.StartsWith("Stick light", StringComparison.Ordinal) || text.StartsWith("Button 5", StringComparison.Ordinal));

		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Stored(page).Length == 2);
		Assert.Contains(Unplaced(page), static text => text.StartsWith("Button 5", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task GroupedInputs_AreOne_AndOneZoneOfThemIsEnough(bool hasZone)
	{
		await using var page = await OpenAsync(hasZone ? [Zone("z1", 0.1, 16)] : [], $"{Route("up", 16)}, {Route("down", 17)}", static left => left with
		{
			Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("castle", new()
			{
				Kind = DeviceGroupKind.Hat, Name = "Castle",
				Parts = ImmutableSortedDictionary<string, GroupPartDto>.Empty.Add("up", new() { Button = 16 }).Add("down", new() { Button = 17 }).Add("left", new() { Button = 19 }),
			}),
		});
		Assert.Equal(hasZone ? 0 : 1, Unplaced(page).Count(static text => text.StartsWith("Castle", StringComparison.Ordinal)));
		Assert.DoesNotContain(Unplaced(page), static text => text.StartsWith("Button 1", StringComparison.Ordinal));
		if (!hasZone)
		{
			await page.ClickAsync("#pic-edit");
			await PickAsync(page, "Castle");
			await page.UntilAsync(() => Stored(page) is [{ Group: "castle" }]);
		}
	}

	[Fact]
	public async Task OfAnotherMode_ItSaysWhich_AndWithoutAPictureItIsThereToo()
	{
		await using var page = await OpenAsync(null, Route("r5", 5, "gimbals"));
		Assert.StartsWith("Used by this profile:", page.One("#pic-unplaced").Text, StringComparison.Ordinal);
		Assert.Contains(Unplaced(page), static text => text.StartsWith("Button 5 | Gimbals: ", StringComparison.Ordinal));
		await PickAsync(page, "Button 5");
		Assert.Equal("Button 5", page.One("#control-selected")["data-control"]);
	}

	[Fact]
	public async Task Many_TakeTwoLines_AndTheRestIsBehindAButton()
	{
		await using var page = await OpenAsync([], string.Join(", ", Enumerable.Range(3, 28).Select(static button => Route($"r{button}", button))));
		var few = Unplaced(page).Length;
		Assert.InRange(few, 3, 25);
		var rest = page.One("#unplaced-more").Text;
		await page.ClickAsync("#unplaced-more");
		var all = Unplaced(page).Length;
		Assert.Equal($"and {all - few} more", rest);
		Assert.True(all >= 29);
		await page.ClickAsync("#unplaced-more");
		Assert.Equal(few, Unplaced(page).Length);
	}

	[Theory]
	[InlineData(400, 3, 3, 1)]
	[InlineData(400, 7, 7, 2)]
	[InlineData(400, 8, 6, 2)]
	[InlineData(60, 5, 0, 1)]
	public void TwoLines_HoldWhatFits_WithRoomForTheButton(double width, int count, int fits, int lines) =>
		Assert.Equal((fits, lines), UnplacedControls.Fit(width, 80.0, count, static _ => 96.0));
}
