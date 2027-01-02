using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Hats of virtual sticks: where an output is chosen, a whole hat at once, and how many there are.</summary>
public sealed class OutputHatPageTests
{
	private const string Axes = """ "axes": ["x", "y", "z", "rx", "ry", "rz", "slider1", "slider2"] """;

	/// <summary>The left stick has a hat as well.</summary>
	internal static ProfileDocument Profile(string vjoy = """ "hatCount": 1 """, string more = "", string second = "")
	{
		var profile = Change("hats", $$""" "outputs": { "vjoy": { "deviceId": 1, "name": "vJoy 1", {{Axes}}, "buttonCount": 128, {{vjoy}} }{{second}} } """, more);
		var left = profile.Devices!["left"];
		return profile with { Devices = profile.Devices.SetItem("left", left with { Identities = left.Identities!.SetItem("windows", left.Identities["windows"] with { HatCount = 1 }) }) };
	}

	internal static string Pushed(string id, int button, string direction, int hat = 1, string layer = "main") =>
		$$"""{ "kind": "button", "id": "{{id}}", "layer": "{{layer}}", "source": { "kind": "button", "device": "left", "button": {{button}} }, "target": { "kind": "outputHat", "output": "vjoy", "hat": {{hat}}, "direction": "{{direction}}" } }""";

	/// <summary>vJoy has this many hats, and the left stick has one.</summary>
	internal static DeviceList With(int hats, int? fourWay = null) => Connected with
	{
		Devices = [..Connected.Devices!.Value.Select(static (device, index) => index == 0 ? device with { HatCount = 1 } : device)],
		Outputs = [Connected.Outputs!.Value[0] with { HatCount = hats, FourWayHatCount = fourWay }],
	};

	private static ProfileDocument Edited(EditorPage page) => page.Host.Edited("hats");
	private static string[] Rows(EditorPage page) => [..page.All("#pick-list .pick-row").Select(static row => row.Find(".nm")!.Text)];
	private static string Chosen(EditorPage page) => page.One("#pick-list .pick-row[aria-selected=true]").Text;

	private static async Task AskAsync(EditorPage page, string input)
	{
		await page.ClickAsync("#route-add");
		await page.FillAsync("#picker-text", input);
		await page.PressAsync("Enter");
	}

	[Fact]
	public async Task AButton_CanPushADirection()
	{
		await using var page = await EditorPage.OpenAsync(Profile());
		await AskAsync(page, "Button 21");
		await page.FillAsync("#picker-text", "hat 1 up right");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Edited(page).Routes!.Value[^1] is ButtonRouteDto { Target: OutputHatTargetDto { Output: "vjoy", Hat: 1, Direction: HatDirection.UpRight } });
		Assert.Contains("Hat 1 up right", page.Text("#routes-list"), StringComparison.OrdinalIgnoreCase);
	}

	[Fact]
	public async Task NextFree_HasHatsAfterButtons_AndFirstForADirectionOfAHat()
	{
		await using var page = await EditorPage.OpenAsync(Profile(more: Pushed("up", 20, "up")));
		await AskAsync(page, "Button 21");
		Assert.StartsWith("Button ", Chosen(page), StringComparison.Ordinal);
		await page.PressAsync("Escape");

		await AskAsync(page, "Hat 1 down");
		Assert.StartsWith("Hat 1 right", Chosen(page), StringComparison.Ordinal);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Edited(page).Routes!.Value[^1] is ButtonRouteDto { Source: HatSourceDto { Direction: HatDirection.Down }, Target: OutputHatTargetDto { Hat: 1, Direction: HatDirection.Right } });
	}

	/// <summary>Four routes in one step, and a hat more if the profile has none that is free.</summary>
	[Fact]
	public async Task AWholeHat_MakesItsFourRoutes_InOneStep()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Profile(more: Pushed("up", 20, "up"))).With(With(2)));
		var before = Edited(page);
		await page.ClickAsync("#route-add");
		await page.FillAsync("#picker-text", "Hat 1");

		// "Hat east, Button 18" only has the words of it.
		Assert.StartsWith("Hat 1, all directions", Chosen(page), StringComparison.Ordinal);
		Assert.Equal("Hat 1, all directions", Rows(page)[0]);
		Assert.Contains("Hat east", Rows(page)[9..]);
		await page.PressAsync("Enter");
		Assert.Equal(["Hat 2", "Hat 1"], Rows(page));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Edited(page).Routes!.Value.Length == before.Routes!.Value.Length + 4);

		var edited = Edited(page);
		Assert.Equal(2, edited.Outputs!["vjoy"].HatCount);
		Assert.All(edited.Routes!.Value[^4..].Cast<ButtonRouteDto>(), static route => Assert.Equal(("left", 2, ((HatSourceDto)route.Source).Direction), (((HatSourceDto)route.Source).Device, ((OutputHatTargetDto)route.Target).Hat, ((OutputHatTargetDto)route.Target).Direction)));
		Assert.Equal([HatDirection.Up, HatDirection.Right, HatDirection.Down, HatDirection.Left], edited.Routes!.Value[^4..].Select(static route => ((HatSourceDto)((ButtonRouteDto)route).Source).Direction));

		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Edited(page).Routes!.Value.Length == before.Routes!.Value.Length);
		Assert.Equal(1, Edited(page).Outputs!["vjoy"].HatCount);
	}

	[Fact]
	public async Task ADirection_OffersAllOfItsHat()
	{
		await using var page = await EditorPage.OpenAsync(Profile());
		await AskAsync(page, "Hat 1 down");
		await page.ClickAsync(page.All("#pick-list .pick-row").Single(static row => row.Text.Contains("The whole hat…", StringComparison.Ordinal)));
		Assert.Equal(["Hat 1", "Hat 2"], Rows(page));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Edited(page).Routes!.Value[^1] is ButtonRouteDto { Target: OutputHatTargetDto { Hat: 1, Direction: HatDirection.Left } });
	}

	[Theory]
	[InlineData(0, null, "set “POV Hat Switch” to “Continuous” and “POVs” to 1 or more")]
	[InlineData(0, 2, "Its hats only have four directions")]
	[InlineData(1, null, null)]
	public async Task TheDetailsOfVJoy_SayWhatItLacks(int hats, int? fourWay, string? expected)
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Profile(more: Pushed("up", 20, "up"))).With(With(hats, fourWay)));
		await page.ClickAsync("#tab-devices");
		await page.ClickAsync(page.All("#devices-list [data-device]").First(static row => row.Text.Contains("vJoy 1", StringComparison.Ordinal)));
		await page.UntilAsync(() => page.Has("#device-hat-count"));
		if (expected is null)
		{
			Assert.False(page.Has("#device-hats-missing"));
		}
		else
		{
			Assert.Contains(expected, page.Text("#device-hats-missing"), StringComparison.Ordinal);
			Assert.Contains("Configure vJoy", page.Text("#device-hats-missing"), StringComparison.Ordinal);
		}
	}

	[Fact]
	public async Task TheNumberOfHats_IsASetting_AndOutputsListsThem()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Profile()).With(With(4)));
		await page.ClickAsync("#tab-devices");
		await page.ClickAsync(page.All("#devices-list [data-device]").First(static row => row.Text.Contains("vJoy 1", StringComparison.Ordinal)));
		await page.UntilAsync(() => page.Has("#device-hat-count"));
		await page.EnterAsync("#device-hat-count", "3");
		await page.UntilAsync(() => Edited(page).Outputs!["vjoy"].HatCount == 3);

		await page.ClickAsync("#tab-outputs");
		await page.UntilAsync(() => page.All("#controls .row.ctl").Count(static row => row.Text.Contains("Hat 3", StringComparison.Ordinal)) == 4);
		await page.ClickAsync(page.All("#controls .row.ctl").First(static row => row.Text.Contains("Hat 3", StringComparison.Ordinal)));
		await page.UntilAsync(() => page.Has("#output-send"));
	}
}
