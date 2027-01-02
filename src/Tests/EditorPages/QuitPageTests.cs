using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>"Quit SharpSticks" in the menu of the profiles and in the search, for an app without an icon in the tray.</summary>
public sealed class QuitPageTests
{
	private int _Quits;
	private readonly MadeUpRuns _Runs = new();

	private EditorHost Host()
	{
		var host = _Runs.Host(Change("Combat"), Change("Landing"), Change("Docking"));
		host.Services = host.Services with { Quit = () => _Quits++ };
		return host;
	}

	private static string[] Rows(EditorPage page) => [..page.All("[id^=picker-row-]").Select(static row => row.One(".nm").Text)];

	[Fact]
	public async Task WithAnIconInTheTray_ThereIsNoSuchEntry_AndTheAppRefusesIt()
	{
		await using var page = await EditorPage.OpenAsync(Flight);
		await page.ClickAsync("#profile");
		Assert.Equal("Settings", Rows(page)[^1]);
		Assert.DoesNotContain(Rows(page), static text => text.StartsWith("Quit", StringComparison.Ordinal));

		using var session = new EditorSession(page.Host.Store, "key");
		// As every request, it needs the key first.
		Assert.Contains("hello.", session.Handle("""{ "type": "app.quit", "id": 1 }"""), StringComparison.Ordinal);
		using var known = new EditorSession(page.Host.Store, "key");
		Assert.Contains("\"canQuit\":false", known.Handle($$"""{ "type": "hello", "id": 1, "token": "key", "protocol": {{EditorSession.ProtocolVersion}} }"""), StringComparison.Ordinal);
		Assert.Contains("\"code\":\"app.icon\"", known.Handle("""{ "type": "app.quit", "id": 2 }"""), StringComparison.Ordinal);
	}

	[Fact]
	public async Task WithoutTheKey_NothingIsEnded()
	{
		var host = Host();
		using var session = new EditorSession(host.Store, "key") { Services = host.Services };
		session.Handle("""{ "type": "app.quit", "id": 1 }""");
		using var wrong = new EditorSession(host.Store, "key") { Services = host.Services };
		wrong.Handle($$"""{ "type": "hello", "id": 1, "token": "other", "protocol": {{EditorSession.ProtocolVersion}} }""");
		wrong.Handle("""{ "type": "app.quit", "id": 2 }""");
		Assert.Equal(0, _Quits);
		await using var page = await EditorPage.OpenAsync(host);
	}

	[Fact]
	public async Task TheLastEntry_NamesWhatStopsWithIt()
	{
		await using var page = await EditorPage.OpenAsync(Host());
		await page.ClickAsync("#profile");
		Assert.Equal("Quit SharpSticks", Rows(page)[^1]);

		_Runs.Set("combat", new() { State = ProfileRunState.Running });
		await page.UntilAsync(() => Rows(page)[^1] == "Quit SharpSticks and stop Combat");
		// It would go on by itself, so it stops too.
		_Runs.Set("landing", new() { State = ProfileRunState.Paused, Program = "Game.exe" });
		await page.UntilAsync(() => Rows(page)[^1] == "Quit SharpSticks and stop Combat and Landing");
		_Runs.Set("docking", new() { State = ProfileRunState.Paused, Program = "Game.exe" });
		await page.UntilAsync(() => Rows(page)[^1] == "Quit SharpSticks and stop Combat, Docking and Landing");

		// While a name is typed, the list is about that.
		await page.FillAsync("#picker-input", "Com");
		Assert.DoesNotContain(Rows(page), static text => text.StartsWith("Quit", StringComparison.Ordinal));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task AfterIt_ThePageSaysSo_AndConnectsNoMore(bool saysGoodbye)
	{
		var host = Host();
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");
		await page.FillAsync("#pf-name", "Combat 2");
		await page.ClickAsync("#profile");
		await page.ClickAsync(page.All("[id^=picker-row-]")[^1]);
		await page.UntilAsync(() => _Quits == 1);
		// What was typed just before is stored.
		Assert.Equal("Combat 2", host.Store.Find("combat")!.Name);

		if (saysGoodbye)
		{
			host.Tell(EditorSession.EndedMessage);
		}

		// It can also be gone without a word.
		host.Lose();
		await page.UntilAsync(() => page.Has("#failure"));
		Assert.Equal("SharpSticks has ended.", page.Text("#failure"));
		await page.PassAsync(10_000);
		Assert.False(host.HasPage);
		Assert.Equal("SharpSticks has ended.", page.Text("#failure"));
	}

	/// <summary>The app was ended in another window.</summary>
	[Fact]
	public async Task EveryPage_SaysThatItHasEnded()
	{
		var host = Host();
		await using var page = await EditorPage.OpenAsync(host);
		host.Tell(EditorSession.EndedMessage);
		host.Lose();
		await page.UntilAsync(() => page.Has("#failure") && page.Text("#failure") == "SharpSticks has ended.");
		await page.PassAsync(10_000);
		Assert.False(host.HasPage);
	}

	[Fact]
	public async Task TheSearch_HasItToo()
	{
		await using var page = await EditorPage.OpenAsync(Host());
		_Runs.Set("combat", new() { State = ProfileRunState.Running });
		await page.UntilAsync(() => page.Text("#run") == "Stop");
		await page.ClickAsync("#search-open");
		await page.FillAsync("#search-text", "quit sharpsticks");
		await page.ClickAsync(page.All("#search-list .row").First(static row => row.Text.Contains("Quit SharpSticks and stop Combat", StringComparison.Ordinal)));
		await page.UntilAsync(() => _Quits == 1);
	}
}
