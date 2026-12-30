using SharpSticks.OutputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The details of routes whose device is gone, and of zones, which show live values without a line that says so.</summary>
public sealed class LiveLostPageTests
{
	private static readonly ProfileDocument _Profile = Change("Lost", more:
		"""
		{ "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "right", "axis": "rx" }, "zones": [ { "id": "z1", "min": 0, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 9 } } ] },
		{ "kind": "mergedAxis", "id": "both", "layer": "main", "first": { "source": { "kind": "axis", "device": "pedals", "axis": "slider1" } }, "second": { "source": { "kind": "axis", "device": "pedals", "axis": "slider2" } }, "target": { "output": "vjoy", "axis": "ry" } },
		{ "kind": "mergedAxis", "id": "one-there", "layer": "main", "first": { "source": { "kind": "axis", "device": "pedals", "axis": "slider1" } }, "second": { "source": { "kind": "axis", "device": "right", "axis": "ry" } }, "target": { "output": "vjoy", "axis": "rx" } },
		{ "kind": "mergedAxis", "id": "other-there", "layer": "main", "first": { "source": { "kind": "axis", "device": "right", "axis": "ry" } }, "second": { "source": { "kind": "axis", "device": "pedals", "axis": "slider2" } }, "target": { "output": "vjoy", "axis": "x" } }
		""");

	/// <summary>Every axis is at half of its travel. The pedals are gone, so their routes go on with the value at rest.</summary>
	private sealed class WithoutPedals(IProfileStore store, bool isWatch, string mode) : IProfileTelemetry
	{
		public void Subscribe(object receiver, string profileId, ImmutableArray<string> watched, int maxHz, Action<string> send, TelemetrySink sendLive, bool controls = false, ImmutableArray<string> extensions = default) =>
			sendLive.SendRoutes(new()
			{
				Number = 1, Profile = profileId, Revision = store.Revision(profileId), IsWatch = isWatch, Modes = [mode], Routes = [..watched.Select(static route => new LiveRoute(route, false, []))],
			}, [..watched.Select(route => (Sample(route), Array.Empty<LiveHeldControl>()))]);

		private RouteSample Sample(string route) => route is "seesaw" or "both" or "one-there"
			? new() { Active = true, Available = true, Normalized = 0.0, Scaled = 0.0, Modified = 0.0, Output = 0.0 }
			: new() { Active = mode == "main", Available = true, Raw = 1500, RawMin = 0, RawMax = 2000, Normalized = 0.5, Scaled = 0.5, Modified = 0.5, Output = 0.5 };

		public void Unsubscribe(object receiver)
		{
		}
	}

	private static async Task<EditorPage> OpenAsync(string route, bool isRunning, string mode = "main")
	{
		var host = new EditorHost(_Profile) { IsRunning = isRunning }.With(Connected with { Devices = [..Connected.Devices!.Value.Where(static device => device.ProductName != "Pedals")] });
		host.Services = host.Services with { Telemetry = new WithoutPedals(host.Store, !isRunning, mode) };
		var page = await EditorPage.OpenAsync(host);
		await page.UntilAsync(() => page.One("main [data-route=seesaw] .rt-note").Text == "no device");
		await page.UntilAsync(() => page.Has("main [data-route=mouse-x] .live-bar i"));
		await page.ClickAsync($"main [data-route={route}]");
		return page;
	}

	private static string[] Stages(EditorPage page) => [..page.All("#stages .m").Select(static stage => stage.Text)];

	[Theory]
	[InlineData("seesaw")]
	[InlineData("both")]
	public async Task WhileNothingRuns_TheInputCanBeSimulated(string route)
	{
		await using var page = await OpenAsync(route, isRunning: false);

		Assert.False(page.Has("#live-note"));
		await page.FillAsync("#sim", "50");
		Assert.Equal("0.500", Stages(page)[0]);
	}

	[Theory]
	[InlineData("seesaw")]
	[InlineData("both")]
	public async Task WhileTheProfileRuns_ItsValuesStay_WithoutBeingCalledLive(string route)
	{
		await using var page = await OpenAsync(route, isRunning: true);

		await page.UntilAsync(() => page.Has("#live-note"));
		Assert.Equal("Input no device", page.One("#live-note").Parts.Replace(" | ", " ", StringComparison.Ordinal));
		Assert.Equal("–", Stages(page)[0]);
		Assert.Equal("0.000", Stages(page)[^1]);
		Assert.False(page.Has("#sim"));
	}

	[Theory]
	[InlineData("one-there")]
	[InlineData("other-there")]
	public async Task AMergedAxis_WithOneOfItsInputs_IsStillLive_AndSaysWhatIsMissing(string route)
	{
		await using var page = await OpenAsync(route, isRunning: false);
		await page.UntilAsync(() => page.Has("#live-note"));
		Assert.True(page.Has("#live-note .live"));
		Assert.Equal("no device", page.Text($"main [data-route={route}] .rt-note"));
		Assert.Equal("Pedals is not connected.", page.Text("#route-waits span"));
	}

	[Fact]
	public async Task Zones_SayOnlyWhatTheirMarksDoNot()
	{
		await using (var page = await OpenAsync("zones", isRunning: true))
		{
			await page.UntilAsync(() => page.Text(".zone").Contains("pressed", StringComparison.Ordinal));
			Assert.False(page.Has("#live-note"));
			Assert.False(page.Has(".zone-input"));
		}

		await using var off = await OpenAsync("zones", isRunning: true, mode: "gimbals");
		await off.UntilAsync(() => off.Has("#live-off"));
		Assert.Equal("Off in Gimbals", off.Text("#live-off"));
		Assert.False(off.Has(".zone-input"));
	}
}