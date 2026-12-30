using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>"Listen" in the header finds the route of what is pressed, also of a device that the profile doesn't have. For the other pickers see <see cref="PickerListenPageTests"/>.</summary>
public sealed class ListenWindowPageTests
{
	private const int Left = 0;
	private const int Pedals = 1;
	private const int Right = 2;

	private static readonly ProfileDocument _Profile = Flight with
	{
		Devices = Flight.Devices!.Remove("pedals"),
		Routes = [..Flight.Routes!.Value.Where(static route => route.Id != "seesaw")],
	};

	private readonly MadeUpListener _Listener = new();

	private async Task<EditorPage> OpenAsync()
	{
		var host = new EditorHost(_Profile).With(Connected);
		host.Services = host.Services with { Listener = _Listener };
		return await EditorPage.OpenAsync(host);
	}

	private async Task ListenAsync(EditorPage page)
	{
		await page.ClickAsync("#listen");
		await page.UntilAsync(() => page.Has("#picker-listen") && _Listener.IsListening);
	}

	private static string Hint(EditorPage page) => page.Text("#picker-listen");
	private static PageElement On(EditorPage page) => page.One("#pick-list .pick-row.on");
	private static string? Title(EditorPage page) => page.One("#picker")["aria-label"];

	[Fact]
	public async Task WhatIsPressed_LeadsToItsRoute_AndChangesNothing()
	{
		await using var page = await OpenAsync();
		await ListenAsync(page);
		Assert.StartsWith("Find a control: press it or type its name", Title(page), StringComparison.Ordinal);
		Assert.Equal("Listening. Press a button or move an axis on your device.", Hint(page));
		Assert.Contains("The game gets the press too.", page.Text("#picker-note"), StringComparison.Ordinal);

		_Listener.Press(Right, 6);
		await page.UntilAsync(() => Hint(page).StartsWith("Listening. One control reacted. Press Enter to use it, or keep trying.", StringComparison.Ordinal));
		Assert.StartsWith("Thumb", On(page).Text, StringComparison.Ordinal);
		await page.PressAsync("Enter");

		Assert.False(page.Has("#picker"));
		Assert.True(page.One("main [data-route=mouse-left]").HasClass("on"));
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task Clear_ForgetsWhatWasDetected()
	{
		await using var page = await OpenAsync();
		await ListenAsync(page);
		_Listener.Press(Left, 2);
		_Listener.Press(Right, 6);
		await page.UntilAsync(() => Hint(page).Contains("2 controls reacted. Pick the one you meant, or keep trying.", StringComparison.Ordinal));

		await page.ClickAsync("#picker-clear");

		await page.UntilAsync(() => Hint(page) == "Listening. Press a button or move an axis on your device.");
		Assert.Equal("picker-text", page.FocusedId);
		_Listener.Press(Left, 2);
		await page.UntilAsync(() => Hint(page).Contains("One control reacted.", StringComparison.Ordinal));
		await page.PressAsync("Escape");
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task ADeviceThatTheProfileDoesNotHave_IsAddedWithTheName_InOneStep()
	{
		await using var page = await OpenAsync();
		await ListenAsync(page);
		_Listener.Move(Pedals, Axis.Slider1, 0.9);
		await page.UntilAsync(() => On(page).Text.Contains("not in this profile", StringComparison.Ordinal));

		await page.PressAsync("Enter");
		Assert.StartsWith("Name for Pedals", Title(page), StringComparison.Ordinal);
		await page.TypeAsync("Left brake");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Host.Stored("flight").Devices!.Count == 3);
		Assert.True(page.One("#tab-inputs").HasClass("on"));
		Assert.Contains("Left brake", page.One("#controls .row.on").Text, StringComparison.Ordinal);
		var added = page.Host.Stored("flight").Devices!.Values.Single(static device => device.Name == "Pedals");
		Assert.Equal(("Left brake", "00000003-0000-0000-0000-000000000001"), (added.Axes!["slider1"].Name, $"{added.Identities!["windows"].InstanceGuid}"));

		await page.ClickAsync("#undo");
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!.Count == 2);
		Assert.True(page.One("#undo").IsDisabled);
	}

	[Fact]
	public async Task ANewRouteFromSuchADevice_BringsItAlong_InOneStep()
	{
		await using var page = await OpenAsync();
		await page.FocusAsync("#routes-list");
		await page.PressAsync("Insert");
		await page.UntilAsync(() => page.Has("#picker-listen") && _Listener.IsListening);
		_Listener.Move(Pedals, Axis.Slider2, 1.0);
		await page.UntilAsync(() => On(page).Text.Contains("not in this profile", StringComparison.Ordinal));

		// The output comes next, and no name.
		await page.PressAsync("Enter");
		Assert.DoesNotContain("Name for", Title(page), StringComparison.Ordinal);
		Assert.DoesNotContain("in use", On(page).Text, StringComparison.Ordinal);
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Host.Stored("flight").Routes!.Value.Length == _Profile.Routes!.Value.Length + 1);
		var device = page.Host.Stored("flight").Devices!.Single(static entry => entry.Value.Name == "Pedals").Key;
		Assert.Contains(page.Host.Stored("flight").Routes!.Value.OfType<AxisRouteDto>(), route => route.Source is DeviceAxisSourceDto source && source.Device == device);
		Assert.False(page.Has("#to-fix.bad"));
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!.Count == 2 && page.Host.Stored("flight").Routes!.Value.Length == _Profile.Routes!.Value.Length);
	}

	[Fact]
	public async Task TheSearch_OpensIt_AndFindsADeviceThatIsOnlyConnected()
	{
		await using var page = await OpenAsync();
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("Pedals");
		await page.UntilAsync(() => page.All("#search-list .row").Any(static row => row.Text.Contains("connected, not in this profile", StringComparison.Ordinal)));
		await page.ClickAsync(page.All("#search-list .row").First(static row => row.Text.Contains("connected, not in this profile", StringComparison.Ordinal)));
		Assert.True(page.One("#tab-devices").HasClass("on"));
		await page.UntilAsync(() => page.Has("#devices-list .row.on") && page.Text("#devices-list .row.on").Contains("Pedals", StringComparison.Ordinal));

		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("Listen for input");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has("#picker-listen") && _Listener.IsListening);
	}
}