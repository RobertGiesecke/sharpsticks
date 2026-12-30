using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Routes and states whose device is there but doesn't have the input that they read.</summary>
public sealed class LackingInputPageTests
{
	private const string TwistAxis = """{ "kind": "axis", "device": "right", "axis": "z" }""";
	private const string Button17 = """{ "kind": "button", "device": "right", "button": 17 }""";
	private const string Lever = """{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" } }""";

	private static string Press(string id, string source, int button) =>
		$$"""{ "kind": "button", "id": "{{id}}", "layer": "main", "source": {{source}}, "target": { "kind": "outputButton", "output": "vjoy", "button": {{button}} } }""";

	private static string State(string id) => $$"""{ "kind": "computed", "source": "{{id}}" }""";
	private static string Zone(string name, string axis) => $$"""{ "type": "axisZone", "name": "{{name}}", "settings": { "axis": {{axis}}, "min": 0.2, "max": 1 } }""";
	private static string Button(string name, string how, string button) => $$"""{ "type": "buttonState", "name": "{{name}}", "settings": { "button": {{button}}, "how": "{{how}}" } }""";

	private static readonly ProfileDocument _Lacks = Change("Lacks",
		$$"""
		"computed": {
		  "high": {{Zone("Twisted right", TwistAxis)}}, "on-high": {{Button("On top of it", "held", State("high"))}}, "switch": {{Button("Switched", "toggle", Button17)}},
		  "seesaw-high": {{Zone("Seesaw high", """{ "kind": "axis", "device": "pedals", "axis": "z" }""")}}
		}
		""",
		string.Join(", ",
			Press("r-high", State("high"), 30), Press("r-on-high", State("on-high"), 31), Press("r-switch", State("switch"), 32), Press("r-seesaw", State("seesaw-high"), 33),
			Press("r-hat", """{ "kind": "hat", "device": "right", "hat": 1, "direction": "up" }""", 41), Press("r-17", Button17, 42),
			AxisRoute("blend", "right", "x", "ry", more: $$""", "modifier": { "kind": "blended", "normal": { "kind": "ref", "curve": "stick" }, "precision": { "kind": "ref", "curve": "precision" }, "factors": [{{Lever}}] }""")));

	private sealed class Source : IDeviceSource
	{
		public required DeviceList List { get; set; }
		public Task<DeviceList> ReadAsync() => Task.FromResult(List);
	}

	private static DeviceList With(Func<ConnectedDevice, ConnectedDevice?> change) => Connected with { Devices = [..Connected.Devices!.Value.Select(change).OfType<ConnectedDevice>()] };

	/// <summary>The right stick has no Z, no hat and 16 buttons, the left one no slider, and the pedals are not there.</summary>
	private static readonly DeviceList _Less = With(static device => device.ProductName switch
	{
		"Right" => device with { Axes = device.Axes!.Value.Remove(Axis.Z), ButtonCount = 16, HatCount = 0 },
		"Left" => device with { Axes = device.Axes!.Value.Remove(Axis.Slider1) },
		_ => null,
	});

	private static Task<EditorPage> OpenAsync(DeviceList devices) => OpenAsync(new Source { List = devices });

	private static async Task<EditorPage> OpenAsync(Source source)
	{
		var host = new EditorHost(_Lacks);
		host.Services = host.Services with { Devices = source };
		var page = await EditorPage.OpenAsync(host);
		// The devices come a moment after the page.
		await page.PassAsync(500);
		return page;
	}

	private static PageElement Note(EditorPage page, string route) => page.One($"main [data-route={route}] .rt-note");
	private static Task SelectAsync(EditorPage page, string route) => page.ClickAsync($"main [data-route={route}]");
	private static string? Says(EditorPage page, string what = "route") => page.Has($"#{what}-waits") ? page.Text($"#{what}-waits span") : null;
	private static string[] Stages(EditorPage page) => [..page.All("#stages .m").Select(static stage => stage.Text)];

	[Fact]
	public async Task ARoute_SaysWhatItsDeviceLacks_InItsRowAndInItsDetails()
	{
		await using var page = await OpenAsync(_Less);
		foreach (var (route, note, sentence) in new[]
		{
			("yaw", "no input", "Right stick has no Z."), ("r-17", "no input", "Right stick has no Button 17."), ("r-hat", "no input", "Right stick has no Hat 1."),
			("r-high", "no input", "Right stick has no Z."), ("r-on-high", "no input", "Right stick has no Z."), ("r-switch", "no input", "Right stick has no Button 17."),
			("r-seesaw", "no device", "Pedals is not connected."),
		})
		{
			Assert.Equal((route, note), (route, Note(page, route).Text));
			Assert.True(Note(page, route).HasClass("bad"));
			await SelectAsync(page, route);
			Assert.Equal((route, sentence), (route, Says(page)));
		}

		Assert.Contains("Right stick has no Z.", Note(page, "yaw")["title"], StringComparison.Ordinal);
		Assert.Empty(Note(page, "roll").Text);
	}

	[Fact]
	public async Task ItsNumbers_AreThereOnlyWhileTheInputIsSimulated()
	{
		await using var page = await OpenAsync(_Less);
		await SelectAsync(page, "yaw");
		Assert.All(Stages(page), static stage => Assert.Equal("–", stage));
		await page.FillAsync("#sim", "50");
		Assert.StartsWith("0.5", Stages(page)[0], StringComparison.Ordinal);
		Assert.DoesNotContain("–", Stages(page));
	}

	[Fact]
	public async Task ItsDevice_ListsWhatItLacks_AndNotAmongWhatItHas()
	{
		var devices = new Source { List = _Less };
		await using var page = await OpenAsync(devices);
		await SelectAsync(page, "yaw");
		Assert.Equal("Show device", page.Text("#show-device"));
		await page.ClickAsync("#show-device");
		Assert.Equal("Right stick", page.One("#device-name").Value);
		Assert.Contains("Hat 1 up", page.Text("#device-lacks"), StringComparison.Ordinal);
		Assert.False(page.Has("#device-hats"));
		Assert.False(page.Has(".dv-axis[data-axis=Z]"));

		devices.List = Connected;
		await page.ClickAsync("#devices-refresh");
		await page.ClickAsync("#tab-routes");
		await page.UntilAsync(() => Note(page, "yaw").Text != "no input");
		Assert.Null(Says(page));
	}

	[Fact]
	public async Task AState_SaysIt_AlsoOneOnTopOfAnother()
	{
		await using var page = await OpenAsync(_Less);
		await page.ClickAsync("#tab-states");
		PageElement Row(string state) => page.One($"main .row.ctl[data-control={state}]");
		foreach (var (state, note, sentence) in new[]
		{
			("HIGH", "no input", "Right stick has no Z."), ("ON-HIGH", "no input", "Right stick has no Z."), ("SWITCH", "no input", "Right stick has no Button 17."), ("SEESAW-HIGH", "no device", "Pedals is not connected."),
		})
		{
			Assert.Equal((state, note), (state, Row(state).One(".right").Text));
			await page.ClickAsync(Row(state));
			Assert.Equal((state, sentence), (state, Says(page, "state")));
		}
	}

	/// <summary>Without its lever a route goes on, so its row has no mark.</summary>
	[Theory]
	[InlineData(false, "Left stick has no Slider 1. It is the lever, so this route works as if the lever were let go.")]
	[InlineData(true, "Left stick is not connected. It has the lever, so until it is back this route works as if the lever were let go.")]
	public async Task ALeverThatIsMissing_IsSaidInTheDetailsOnly(bool isDeviceGone, string sentence)
	{
		await using var page = await OpenAsync(With(device => device.ProductName != "Left" ? device : isDeviceGone ? null : device with { Axes = device.Axes!.Value.Remove(Axis.Slider1) }));
		await SelectAsync(page, "blend");
		Assert.DoesNotContain(Note(page, "blend").Text, new[] { "no input", "no device" });
		Assert.Equal(sentence, Says(page));
		Assert.DoesNotContain("–", Stages(page));

		// Its lever can still be simulated.
		await page.FillAsync("#sim", "62");
		var before = Stages(page)[3];
		await page.FillAsync("#blend-lever-0", "100");
		Assert.NotEqual(before, Stages(page)[3]);
	}
}
