using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The Devices tab: what is connected, names, ranges, and which hardware stands for which device of the profile.</summary>
public sealed class DevicesPageTests
{
	private const string Left = "device/left";
	private const string Right = "device/right";
	private const string Pedals = "device/pedals";

	private static readonly ConnectedDevice _Pedals = Connected.Devices!.Value.Single(static device => device.ProductName == "Pedals") with { Number = 4 };

	/// <summary>
	/// The left stick is another one of the same model, the pedals are not there, and instead there is a rudder that the profile
	/// doesn't know. Two output devices are set up.
	/// </summary>
	private static readonly DeviceList _Now = Connected with
	{
		Devices =
		[
			..Connected.Devices.Value.Where(static device => device.ProductName != "Pedals")
				.Select(static device => device.ProductName == "Left" ? device with { InstanceGuid = new("00000001-0000-0000-0000-000000000009") } : device),
			new() { ProductName = "vJoy Device", ProductGuid = new("bead1234-0000-0000-0000-504944564944"), Axes = [Axis.X, Axis.Y], ButtonCount = 128, Number = 2, VirtualOutput = true },
			new() { ProductName = "Rudder", ProductGuid = new("00000004-0000-0000-0000-504944564944"), InstanceGuid = new("00000004-0000-0000-0000-000000000001"), Axes = [Axis.X, Axis.Y, Axis.Z], ButtonCount = 0, Number = 3 },
		],
		Outputs = [..Connected.Outputs!.Value, new() { DeviceId = 2, Status = OutputSlotStatus.Free, Axes = [Axis.X, Axis.Y, Axis.Z], ButtonCount = 32 }],
	};

	private sealed class Source : IDeviceSource
	{
		/// <summary>Null when it can't be read.</summary>
		public DeviceList? List { get; set; } = _Now;

		public Task<DeviceList> ReadAsync() => List is { } list ? Task.FromResult(list) : Task.FromException<DeviceList>(new IOException("Nonsense"));
	}

	private static async Task<EditorPage> OpenAsync(Source? source = null, ProfileDocument? profile = null)
	{
		var host = new EditorHost(profile ?? Flight);
		host.Services = host.Services with { Devices = source ?? new() };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-devices");
		await page.UntilAsync(() => Row(page, Right).Contains("Connected", StringComparison.Ordinal));
		return page;
	}

	private static string Row(EditorPage page, string device) => page.One($"#devices-list [data-device='{device}']").Parts;
	private static Task SelectAsync(EditorPage page, string device) => page.ClickAsync($"#devices-list [data-device='{device}']");
	private static ProfileDocument Stored(EditorPage page) => page.Host.Stored("flight");
	private static bool CanUndo(EditorPage page) => !page.One("#undo").IsDisabled;

	private static async Task AnswerAsync(EditorPage page, string text)
	{
		Assert.Equal("devices-picker-text", page.FocusedId);
		await page.TypeAsync(text);
		await page.PressAsync("Enter");
		Assert.False(page.Has("#devices-picker"));
	}

	[Fact]
	public async Task NamesOfAxesThatOnlyTheirEndTellsApart_LeaveTheBeginningOut()
	{
		var right = Flight.Devices!["right"];
		var axes = right.Axes!.SetItem("rx", new() { Name = "Thumb stick one" }).SetItem("ry", new() { Name = "Thumb stick two" });
		await using var page = await OpenAsync(profile: Flight with { Devices = Flight.Devices.SetItem("right", right with { Axes = axes }) });
		await SelectAsync(page, Right);

		Assert.Equal(["Thumb stick one", "Thumb stick two"], page.All(".dv-axis .cut").Select(static cut => cut.Text));
	}

	[Fact]
	public async Task EachDevice_SaysWhetherItIsThere_AndHowItWasFound()
	{
		await using var page = await OpenAsync();

		Assert.StartsWith("Connected | Left stick", Row(page, Left), StringComparison.Ordinal);
		Assert.StartsWith("Not found | Pedals", Row(page, Pedals), StringComparison.Ordinal);
		Assert.DoesNotContain("vJoy Device", page.Text("#devices-list"), StringComparison.Ordinal);
		await SelectAsync(page, Left);
		Assert.Contains("Product ID, the only one", page.Text("aside"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task VirtualSticks_AreShownWhenAskedFor_ButNotToAProfileThatMaySendToThem()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#devices-virtual");
		Assert.Contains("which vJoy device is which", page.Text("#devices-virtual-none"), StringComparison.Ordinal);
		Assert.DoesNotContain("vJoy Device", page.Text("#devices-list"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AVirtualStick_OfAnotherProgram_BecomesAnInput()
	{
		var host = new EditorHost(Change("Reads", """ "outputs": {}, "layers": [{ "id": "main" }], "layerControls": [], "routes": [] """));
		host.Services = host.Services with { Devices = new Source() };
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-devices");
		await page.UntilAsync(() => page.Has("#devices-virtual"));
		Assert.DoesNotContain("vJoy Device", page.Text("#devices-list"), StringComparison.Ordinal);
		await page.ClickAsync("#devices-virtual");
		Assert.False(page.Has("#devices-virtual-none"));
		await page.ClickAsync(page.All("#devices-list .row").Single(static row => row.Text.Contains("Virtual stick, 1234 : BEAD", StringComparison.Ordinal)));
		await page.ClickAsync("#device-add");
		await page.FillAsync("#devices-picker-text", "Other program");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Host.Stored("reads").Devices!.Values.Any(static device => device.Name == "Other program"));
	}

	[Fact]
	public async Task F2_RenamesADevice_InOneStep_AndTheRoutesFollow()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, Left);

		await page.PressAsync("F2");
		Assert.Equal("device-name", page.FocusedId);
		await page.TypeAsync("Throttle hand ");
		await page.PressAsync("Enter");
		Assert.Equal("devices-list", page.FocusedId);
		Assert.Contains("Throttle hand", Row(page, Left), StringComparison.Ordinal);

		await page.ClickAsync("#tab-routes");
		Assert.Contains("Throttle hand", page.Text("main"), StringComparison.Ordinal);
		Assert.DoesNotContain("Left stick", page.Text("main"), StringComparison.Ordinal);
		await page.ClickAsync("#tab-devices");
		Assert.Equal("Throttle hand", page.One("#device-name").Value);
		await page.UntilAsync(() => Stored(page).Devices!["left"].Name == "Throttle hand");

		await page.ClickAsync("#undo");
		Assert.Contains("Left stick", Row(page, Left), StringComparison.Ordinal);
		Assert.False(CanUndo(page));
	}

	[Fact]
	public async Task TheRangeOfAnAxis_SaysWhereItCanRest()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, Left);
		const string range = "[data-axis=Slider1] [data-rest=range]";
		const string at = "[data-axis=Slider1] [data-rest=at]";
		string[] Ends() => [..page.All($"{at} option").Select(static option => option.Text)];
		Assert.Empty(page.One(range).Value);
		Assert.False(page.Has(at));

		await page.ChooseAsync(range, "Unsigned, 0 to 1");
		Assert.Equal(("Min", "Low end, High end"), (page.One(at).Value, string.Join(", ", Ends())));
		await page.ClickAsync("#undo");
		Assert.Empty(page.One(range).Value);
		Assert.False(CanUndo(page));

		await page.ChooseAsync(range, "Signed, −1 to 1");
		Assert.Equal(["Center", "Other…"], Ends());
		await page.ChooseAsync(at, "Other…");
		await page.FillAsync("[data-axis=Slider1] input", "-0.8");
		await page.UntilAsync(() => Stored(page).Devices!["left"].Axes!["slider1"].Neutral?.Value == -0.8);
		await page.ChooseAsync(range, "Not set, −1 to 1");
		await page.UntilAsync(() => Stored(page).Devices!["left"].Axes!["slider1"].Neutral is null);
	}

	[Fact]
	public async Task OtherHardware_CanStandForADevice_AndWhatItLacksIsListed()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, Pedals);

		await page.ClickAsync("#device-assign");
		await AnswerAsync(page, "rudder");
		Assert.StartsWith("Connected | Pedals", Row(page, Pedals), StringComparison.Ordinal);
		Assert.Contains("Rudder", Row(page, Pedals), StringComparison.Ordinal);

		await page.ClickAsync("#device-lacks a");
		Assert.True(page.Has("#tab-inputs.on"));
		Assert.Contains("Left toe", page.Text("#control-selected"), StringComparison.Ordinal);

		await page.ClickAsync("#undo");
		Assert.False(CanUndo(page));
		await page.ClickAsync("#tab-devices");
		Assert.StartsWith("Not found", Row(page, Pedals), StringComparison.Ordinal);
	}

	[Fact]
	public async Task TwoDevices_SwapTheirHardware()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, Right);
		await page.ClickAsync("#device-assign");

		await page.ClickAsync(page.All(".dv-choice").Single(static choice => choice.Text.Contains("is Left stick, the two swap", StringComparison.Ordinal)));

		await page.UntilAsync(() => Stored(page).Devices!["left"].Identities!["windows"].ProductName == "Right");
		Assert.Equal("Left", Stored(page).Devices!["right"].Identities!["windows"].ProductName);
	}

	[Fact]
	public async Task AnUnknownDevice_CanBeAdded_AndRemoved()
	{
		await using var page = await OpenAsync();

		await page.DoubleClickAsync("#devices-list [data-device^='hw/']");
		await AnswerAsync(page, "Spare pedals");

		Assert.StartsWith("Connected | Spare pedals", Row(page, "device/sparePedals"), StringComparison.Ordinal);
		await page.UntilAsync(() => Stored(page).Devices!.ContainsKey("sparePedals"));
		Assert.Equal("Rudder", Stored(page).Devices!["sparePedals"].Identities!["windows"].ProductName);

		await page.ClickAsync("#device-remove");
		await page.UntilAsync(() => !Stored(page).Devices!.ContainsKey("sparePedals"));
	}

	[Fact]
	public async Task AnOutputDevice_CanBeAdded_AndTakesWhatTheDriverHas()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "slot/2");
		await page.ClickAsync("#device-add");
		await AnswerAsync(page, string.Empty);

		Assert.StartsWith("Ready | Virtual stick 2", Row(page, "output/virtualStick2"), StringComparison.Ordinal);
		await page.UntilAsync(() => Stored(page).Outputs!.ContainsKey("virtualStick2"));
		var added = Stored(page).Outputs!["virtualStick2"];
		Assert.Equal((2u, "Virtual stick 2", 32), (added.DeviceId, added.Name, added.ButtonCount));
		Assert.Equal([Axis.X, Axis.Y, Axis.Z], added.Axes!.Value);

		Assert.False(page.Has("#device-take"));
		await page.ClickAsync("[data-output-axis=Z]");
		await page.FillAsync("#device-buttons", "16");
		Assert.True(page.Has("#device-take"));
		await page.ClickAsync("#device-take");
		Assert.False(page.Has("#device-take"));
	}

	/// <summary>The lists, the routes and the search call it the same.</summary>
	[Fact]
	public async Task AnOutputDeviceWithoutAName_HasOneNameEverywhere()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Flight with
		{
			Outputs = Flight.Outputs!.SetItem("vjoy", Flight.Outputs["vjoy"] with { Name = null }),
		}));
		await page.UntilAsync(() => page.Has("#tab-outputs"));
		await page.ClickAsync("#tab-outputs");
		await page.UntilAsync(() => page.Has("[data-device='Virtual stick 1']"));
		Assert.DoesNotContain("Unknown output", page.Text(".ss"), StringComparison.Ordinal);
		await page.ClickAsync("#tab-devices");
		Assert.Contains("Virtual stick 1", Row(page, "output/vjoy"), StringComparison.Ordinal);
		Assert.Contains(OperatingSystem.IsLinux() ? "SharpSticks Virtual Joystick 1" : "vJoy device 1", Row(page, "output/vjoy"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task OutputDevices_SwapTheirNumbers_AndSayWhatIsMissing()
	{
		await using var page = await OpenAsync();
		await SelectAsync(page, "slot/2");
		await page.ClickAsync("#device-add");
		await AnswerAsync(page, string.Empty);

		await page.ClickAsync("#device-assign");
		await page.ClickAsync(page.All(".dv-choice").Single(static choice => choice.Text.Contains("is vJoy 1, the two swap", StringComparison.Ordinal)));

		Assert.Contains("device 1", Row(page, "output/virtualStick2"), StringComparison.Ordinal);
		Assert.Contains("device 2", Row(page, "output/vjoy"), StringComparison.Ordinal);
		Assert.Contains("missing", Row(page, "output/vjoy"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheKeys_MoveFilterAndOpen()
	{
		await using var page = await OpenAsync();
		await page.FocusAsync("#devices-list");

		await page.PressAsync("Home", "ArrowUp");
		Assert.Equal("keyboard", page.One("#device-details")["data-device"]);

		var all = page.All("#devices-list .row").Count;
		await page.TypeAsync("vjoy");
		Assert.InRange(page.All("#devices-list .row").Count, 1, all - 1);
		Assert.True(page.Has("#devices-list mark"));

		await page.PressAsync("Escape");
		Assert.Equal(all, page.All("#devices-list .row").Count);
		await page.PressAsync("Home", "Enter");
		Assert.True(page.Has("#tab-inputs.on"));
		Assert.Contains("Left stick", page.Text(".ctl-devices .on"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task Refresh_FindsWhatWasPluggedIn_AndSaysWhyItCanNotLook()
	{
		var source = new Source();
		await using var page = await OpenAsync(source);

		source.List = _Now with { Devices = [.._Now.Devices!.Value, _Pedals] };
		await page.ClickAsync("#devices-refresh");
		await page.UntilAsync(() => Row(page, Pedals).StartsWith("Connected", StringComparison.Ordinal));

		source.List = null;
		await page.ClickAsync("#devices-refresh");
		await page.UntilAsync(() => page.Text("#devices-state").Contains("could not be read: Nonsense", StringComparison.Ordinal));
		Assert.StartsWith("Not checked", Row(page, Pedals), StringComparison.Ordinal);
	}

	[Fact]
	public async Task WhereNothingLooksForDevices_ThoseOfTheProfileAreListed_AndOutputsCanBeAdded()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("#tab-devices");
		await page.UntilAsync(() => page.Text("#devices-state").Contains("only shown when the editor is opened from the SharpSticks icon", StringComparison.Ordinal));
		Assert.False(page.Has("#devices-refresh"));
		Assert.StartsWith("Not checked", Row(page, Left), StringComparison.Ordinal);

		await page.ClickAsync("#devices-list [data-device^='slot/']");
		await page.ClickAsync("#device-add");
		await AnswerAsync(page, "Spare");

		await page.UntilAsync(() => Stored(page).Outputs!.Values.Any(static output => output.Name == "Spare"));
	}
}
