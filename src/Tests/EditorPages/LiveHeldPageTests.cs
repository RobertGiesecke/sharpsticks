using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What a macro holds down while the profile runs, in the route list and in the details.</summary>
public sealed class LiveHeldPageTests
{
	/// <summary>Sends one message to each who asks.</summary>
	private sealed class OneMessage(Func<int> revision, string routes) : IProfileTelemetry
	{
		public void Subscribe(object receiver, string profileId, ImmutableArray<string> watched, int maxHz, Action<string> send, bool controls = false) =>
			send($$"""{ "type": "telemetry", "revision": {{revision()}}, "t": 1, "layer": "main", "routes": [ {{routes}} ] }""");

		public void Unsubscribe(object receiver)
		{
		}
	}

	private static async Task<EditorPage> OpenAsync(string held)
	{
		var host = new EditorHost(EditorProfiles.Flight) { IsRunning = true };
		var route = $$"""{ "route": "weapon-group", "active": true, "available": true, "normalized": 1, "held": [ {{held}} ] }""";
		host.Services = host.Services with { Telemetry = new OneMessage(() => host.Store.Revision("flight"), route) };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("[data-route=weapon-group]");
		await page.UntilAsync(() => page.Has("#macro-held"));
		return page;
	}

	[Fact]
	public async Task Buttons_Keys_AndMouseButtons_AreNamed()
	{
		await using var page = await OpenAsync(
			"""{ "output": "vjoy", "button": 1 }, { "output": "vjoy", "button": 72 }, { "key": "LeftShift" }, { "key": { "page": 7, "usage": 200 } }, { "mouseButton": "right" }, { "later": 1 }""");

		Assert.Equal("Holds now Fire, Button 72, LeftShift key, Key(0x700C8) key, Right mouse button", page.Text("#macro-held"));
		// The line can be too narrow for all of them.
		Assert.EndsWith(": Fire, Button 72, LeftShift key, Key(0x700C8) key, Right mouse button", page.One("#macro-held")["title"], StringComparison.Ordinal);
		Assert.EndsWith(": Fire, Button 72, LeftShift key, Key(0x700C8) key, Right mouse button", page.One(".live-held")["title"], StringComparison.Ordinal);
		Assert.Equal("5", page.One("#macro-held [data-held]")["data-held"]);
		Assert.Contains("Fire, ", page.Text("[data-route=weapon-group] .live-held"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task NothingHeld_IsSaidInTheDetailsOnly()
	{
		await using var page = await OpenAsync(string.Empty);

		Assert.Equal("Holds now nothing", page.Text("#macro-held"));
		Assert.False(page.Has(".live-held"));
	}
}
