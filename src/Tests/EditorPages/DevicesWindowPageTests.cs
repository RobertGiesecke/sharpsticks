using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;
using static SharpSticks.Tests.EditorPages.Plugs;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The window that asks which device follows what is plugged in while it is open, and no line of it moves.</summary>
public sealed class DevicesWindowPageTests
{
	private const string Picker = "#devices-picker";

	private static async Task<(EditorPage Page, Plugs Plugs)> OpenAsync(string selected, string button, params ConnectedDevice[] devices)
	{
		var plugs = new Plugs(devices);
		var host = new EditorHost(Flight);
		host.Services = host.Services with { Devices = plugs };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-devices");
		await page.UntilAsync(() => !page.Text("#devices-list").Contains("Not checked", StringComparison.Ordinal) && page.Has($"#devices-list [data-device='{selected}']"));
		await page.ClickAsync($"#devices-list [data-device='{selected}']");
		await page.ClickAsync(button);
		return (page, plugs);
	}

	private static string[] Names(EditorPage page) => [..page.All(".dv-choice").Select(static choice => choice.One(".nm").Text)];
	private static string On(EditorPage page) => page.One(".dv-choice.on").One(".nm").Text;
	private static string? Gone(EditorPage page) => page.Has(".dv-choice.gone") ? page.One(".dv-choice.gone").Parts : null;

	[Fact]
	public async Task ADeviceThatIsPluggedIn_IsAddedAtTheEnd_AndTheHighlightStays()
	{
		var (page, plugs) = await OpenAsync("device/pedals", "#device-assign", Left, Right, Rudder);
		await using var closes = page;
		var before = Names(page);
		Assert.Equal(3, before.Length);
		await page.PressAsync("ArrowDown", "ArrowDown");
		var chosen = On(page);

		// The first of the system's order, so that every number changes.
		plugs.Set(Pad, Left, Right, Rudder);
		await page.UntilAsync(() => Names(page).Length == 4);
		Assert.Equal([..before, "Desk pad"], Names(page));
		Assert.Equal(chosen, On(page));

		plugs.Set([Pad, ..new[] { Left, Right, Rudder }.Where(device => device.ProductName != chosen)]);
		await page.UntilAsync(() => Gone(page) is not null);
		Assert.Contains("unplugged", Gone(page), StringComparison.Ordinal);
		Assert.Contains(chosen, Gone(page), StringComparison.Ordinal);
		Assert.Equal([..before, "Desk pad"], Names(page));
		Assert.Equal(chosen, On(page));
		// It can't be chosen.
		await page.PressAsync("Enter");
		await page.ClickAsync(".dv-choice.gone");
		Assert.True(page.Has(Picker));
		Assert.True(page.One("#undo").IsDisabled);

		plugs.Set(Pad, Left, Right, Rudder);
		await page.UntilAsync(() => Gone(page) is null);
		await page.PressAsync("Enter");
		Assert.False(page.Has(Picker));
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!["pedals"].Identities!["windows"].ProductName == chosen);
		await page.ClickAsync("#undo");
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task WhatIsTyped_StaysInForce_ForWhatComesLater()
	{
		var (page, plugs) = await OpenAsync("device/pedals", "#device-assign", Left, Right, Pad);
		await using var closes = page;
		plugs.Set(Left, Right);
		await page.UntilAsync(() => Gone(page) is not null);
		await page.TypeAsync("desk");
		Assert.Equal(["Desk pad"], Names(page));

		plugs.Set(Left, Right, Pad);
		await page.UntilAsync(() => Gone(page) is null);
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Host.Stored("flight").Devices!["pedals"].Identities!["windows"].ProductName == "Desk pad");
	}

	[Fact]
	public async Task AnEmptyWindow_GetsTheFirstDevice_AndAFailedLookTakesNone()
	{
		var (page, plugs) = await OpenAsync("device/pedals", "#device-assign");
		await using var closes = page;
		Assert.Contains("No connected device was found.", page.Text(Picker), StringComparison.Ordinal);

		plugs.Set(Pad);
		await page.UntilAsync(() => Names(page) is ["Desk pad"]);
		Assert.Equal("Desk pad", On(page));
		plugs.Set((DeviceList?)null);
		await page.UntilAsync(() => page.Text("#devices-state").Contains("could not be read", StringComparison.Ordinal));
		Assert.Equal((1, null), (Names(page).Length, Gone(page)));
		plugs.Set(Pad, Left);
		await page.UntilAsync(() => Names(page) is ["Desk pad", "Left"]);
	}

	/// <summary>The other way round: which device of the profile is this one? It can be pulled out too.</summary>
	[Fact]
	public async Task WithoutTheDevice_ThereIsNothingToChoose_UntilItIsBack()
	{
		var (page, plugs) = await OpenAsync($"hw/{Rudder.InstanceGuid}", "#device-use", Left, Right, Rudder);
		await using var closes = page;
		Assert.False(page.Has("#devices-obstacle"));

		plugs.Set(Left, Right);
		await page.UntilAsync(() => page.Has("#devices-obstacle"));
		Assert.Equal("Rudder was unplugged", page.Text("#devices-obstacle"));
		Assert.All(page.All(".dv-choice"), static choice => Assert.True(choice.HasClass("gone")));
		await page.PressAsync("Enter");
		Assert.True(page.Has(Picker));

		plugs.Set(Right, Left, Rudder);
		await page.UntilAsync(() => !page.Has("#devices-obstacle") && Gone(page) is null);
	}

	[Fact]
	public async Task OutputDevices_FollowToo()
	{
		var (page, plugs) = await OpenAsync("output/vjoy", "#device-assign", Left, Right);
		await using var closes = page;
		var before = Names(page).Length;
		var own = List([Left, Right]);

		plugs.Set(own with { Outputs = [..own.Outputs!.Value, new() { DeviceId = 2, Status = OutputSlotStatus.Free, Axes = [Axis.X, Axis.Y], ButtonCount = 32 }] });
		await page.UntilAsync(() => Names(page).Length == before + 1);

		plugs.Set(own);
		await page.UntilAsync(() => Gone(page) is not null);
		Assert.Contains("not set up anymore", Gone(page), StringComparison.Ordinal);
	}

	/// <summary>The profile knows another product under the same name on another system.</summary>
	[Fact]
	public async Task OtherHardwareOnAnotherSystem_IsSaid()
	{
		var left = Flight.Devices!["left"];
		var profile = Flight with { Devices = Flight.Devices.SetItem("left", left with { Identities = left.Identities!.SetItem("linux", left.Identities["windows"] with { ProductName = "Another", ProductGuid = Rudder.ProductGuid }) }) };
		await using var page = await EditorPage.OpenAsync(new EditorHost(profile).With(Connected));
		await page.ClickAsync("#tab-devices");

		await page.ClickAsync("#devices-list [data-device='device/left']");
		await page.UntilAsync(() => page.Text("aside").Contains("This is different hardware than on Windows", StringComparison.Ordinal));

		await page.ClickAsync("#devices-list [data-device='device/right']");
		Assert.DoesNotContain("different hardware", page.Text("aside"), StringComparison.Ordinal);
	}
}