using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.OutputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>What a macro holds down while the profile runs, in the route list and in the details.</summary>
public sealed class LiveHeldPageTests
{
	/// <summary>Sends one message to each who asks.</summary>
	private sealed class OneMessage(Func<int> revision, LiveHeldControl[] held) : IProfileTelemetry
	{
		public void Subscribe(object receiver, string profileId, ImmutableArray<string> watched, int maxHz, Action<string> send, TelemetrySink sendLive, bool controls = false) =>
			sendLive.SendRoutes(new()
			{
				Number = 1, Profile = profileId, Revision = revision(), Modes = ["main"], Outputs = ["vjoy"], Routes = [new("weapon-group", true, [])],
			}, (new() { Active = true, Available = true, Normalized = 1.0 }, held));

		public void Unsubscribe(object receiver)
		{
		}
	}

	private static async Task<EditorPage> OpenAsync(params LiveHeldControl[] held)
	{
		var host = new EditorHost(EditorProfiles.Flight) { IsRunning = true };
		host.Services = host.Services with { Telemetry = new OneMessage(() => host.Store.Revision("flight"), held) };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("[data-route=weapon-group]");
		await page.UntilAsync(() => page.Has("#macro-held"));
		return page;
	}

	[Fact]
	public async Task Buttons_Keys_AndMouseButtons_AreNamed()
	{
		// The last one is no button of a mouse that anybody knows.
		await using var page = await OpenAsync(
			new(HeldControlKind.OutputButton, 0, 1), new(HeldControlKind.OutputButton, 0, 72), new(HeldControlKind.Key, 0, (int)NamedKey.LeftShift),
			new(HeldControlKind.Key, 0, Key.FromKeyboard(200).Code), new(HeldControlKind.MouseButton, 0, (int)OutputMouseButton.Right), new(HeldControlKind.MouseButton, 0, 99));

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
		await using var page = await OpenAsync();

		Assert.Equal("Holds now nothing", page.Text("#macro-held"));
		Assert.False(page.Has(".live-held"));
	}
}
