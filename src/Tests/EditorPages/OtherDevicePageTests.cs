using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Connected devices that the profile doesn't have, where its devices are chosen: the Inputs tab and the settings of extensions.</summary>
public sealed class OtherDevicePageTests
{
	private const int Left = 0;
	private const int Pedals = 1;
	private const string Tab = "[data-other]";

	private static readonly ProfileDocument _Profile = Flight with
	{
		Devices = Flight.Devices!.Remove("pedals"),
		Routes = [..Flight.Routes!.Value.Where(static route => route.Id != "seesaw")],
	};

	private readonly MadeUpListener _Listener = new();

	private sealed class Source : IDeviceSource
	{
		public DeviceList List { get; set; } = Connected;
		public Task<DeviceList> ReadAsync() => Task.FromResult(List);
	}

	private async Task<(EditorPage Page, Source Source)> OpenAsync(string? kinds = null, ProfileDocument? profile = null)
	{
		var host = new EditorHost(kinds, profile ?? _Profile);
		var source = new Source();
		host.Services = host.Services with { Listener = _Listener, Devices = source };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.UntilAsync(() => page.Has(Tab));
		return (page, source);
	}

	private static string Selected(EditorPage page) => page.One(".ctl-devices .b.on:not(.ctl-follow)").Text;

	[Fact]
	public async Task ItHasATab_ThatAddsIt_AndStaysSelected()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		Assert.Equal(("Pedals", "Connected, but not in this profile."), (page.Text(Tab), page.One(Tab)["title"]));
		await page.ClickAsync(Tab);
		Assert.StartsWith("Pedals is connected, but not in this profile.", page.Text("#controls-other"), StringComparison.Ordinal);
		Assert.False(page.Has(".ctl-scopes"));
		await page.ClickAsync("#other-add");
		await page.TypeAsync("Rudder");
		await page.PressAsync("Enter");
		Assert.False(page.Has("#devices-picker"));
		Assert.False(page.Has(Tab));
		Assert.Equal("Rudder", Selected(page));
		Assert.NotEmpty(page.All("main .row.ctl"));
		await page.UntilAsync(() => page.Host.Stored("flight").Devices!.Values.Any(static device => device.Name == "Rudder"));
	}

	[Fact]
	public async Task Ignored_TheTabBesideItIsSelected_AndUndoBringsItBack()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await page.ClickAsync(Tab);
		await page.ClickAsync("#other-ignore");
		Assert.False(page.Has(Tab));
		Assert.NotEqual("Left stick", Selected(page));
		await page.PressAsync("Ctrl+z");
		Assert.True(page.Has(Tab));
	}

	[Fact]
	public async Task Follow_GoesThere_WhenSomethingIsMovedOnPurpose()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		Assert.False(_Listener.IsListening);
		await page.ClickAsync("#controls-follow");
		await page.UntilAsync(() => _Listener.IsListening);
		_Listener.Move(Pedals, Axis.Z, 0.1);
		_Listener.Press(Left, 2);
		await page.PassAsync(1000);
		Assert.Equal("Left stick", Selected(page));
		_Listener.Move(Pedals, Axis.Z, 0.6);
		await page.UntilAsync(() => Selected(page) == "Pedals");
		await page.ClickAsync("#controls-follow");
		await page.UntilAsync(() => !_Listener.IsListening);
	}

	[Fact]
	public async Task Unplugged_ItsTabGoes()
	{
		var (page, source) = await OpenAsync();
		await using var closes = page;
		await page.ClickAsync(Tab);
		source.List = Connected with { Devices = Connected.Devices!.Value.RemoveAt(Pedals) };
		await page.ClickAsync("#tab-devices");
		await page.ClickAsync("#devices-refresh");
		await page.UntilAsync(() => !page.Has("#devices-list [data-device^='hw/']"));
		await page.ClickAsync("#tab-inputs");
		Assert.False(page.Has(Tab));
		Assert.False(page.Has("#controls-other"));
	}

	[Theory]
	[InlineData("3", true)]
	[InlineData("9", false)]
	[InlineData("3, \"products\": [64999]", false)]
	public async Task ASettingForADevice_OffersItToo_AndAddsItInTheSameStep(string vendor, bool isOffered)
	{
		var kinds = $$"""
			{ "type": "demo.stick", "category": "source", "output": "button", "label": "Demo state", "package": "SharpSticks.Demo", "properties": [{ "name": "device", "value": "inputDevice", "required": true, "vendor": {{vendor}} }] }
			""";
		var (page, _) = await OpenAsync(kinds, _Profile with { Computed = Change("X", """ "computed": { "one": { "type": "demo.stick", "package": "SharpSticks.Demo", "settings": {} } } """).Computed });
		await using var closes = page;
		await page.ClickAsync("#tab-states");
		await page.ClickAsync("main .row.ctl");
		const string Field = "#custom-computed-one-settings-device";
		if (!isOffered)
		{
			Assert.Equal(vendor == "9" ? "No Demo device is connected or in this profile." : "No device that it works with is connected or in this profile.", page.Text(".custom-none"));
			return;
		}

		Assert.False(page.Has(".custom-none"));
		Assert.Equal("Choose a device.", page.Text("aside .custom-problem"));
		await page.ChooseAsync(Field, "Pedals, not in this profile");
		await page.UntilAsync(() => page.Host.Edited("flight").Devices!.Values.Any(static device => device.Name == "Pedals"));
		Assert.Equal("Pedals", page.One(Field).All("option").First(option => option["value"] == page.One(Field)["value"]).Text);
		await page.PressAsync("Ctrl+z");
		await page.UntilAsync(() => page.Host.Edited("flight").Devices!.Count == 2);
	}
}
