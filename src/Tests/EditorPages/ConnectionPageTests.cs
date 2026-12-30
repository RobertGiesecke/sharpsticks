using SharpSticks.App;
using SharpSticks.OutputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The connections of an extension: below its row, with their settings at the right.</summary>
public sealed class ConnectionPageTests : IDisposable
{
	private const string Extensions = """ "packages": [{ "package": "Demo.Game", "version": "1.0.0" }] """;
	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks page connections").FullName;
	private readonly ConnectionStore _Store;

	public ConnectionPageTests() => _Store = new(Path.Combine(_Home, "connections.json"));
	public void Dispose() => Directory.Delete(_Home, recursive: true);

	private ImmutableArray<StoredConnection> All => _Store.Read().Connections;

	private async Task<EditorPage> OpenAsync(string connection = "", Action<EditorHost>? prepare = null, bool hasRoutes = true)
	{
		var host = new EditorHost(ConnectionSessionTests.Kinds, Extensions, [EditorProfiles.Change("Used", ConnectionSessionTests.State(connection) + (hasRoutes ? "" : """, "routes": [] """))]);
		host.Services = host.Services with { Connections = _Store };
		prepare?.Invoke(host);
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");
		await page.UntilAsync(() => page.Has(".conn-row"));
		return page;
	}

	/// <summary>Without it, the row says that something is to fix, and not how the connection is.</summary>
	private void SetPassphrase() =>
		_Store.Change(static all => all with { Connections = [new() { Id = "c-game", Type = "game.server", Package = "Demo.Game", Secrets = ImmutableSortedDictionary<string, string>.Empty.Add("passphrase", SecretProtection.Protect("x")) }] });

	private static async Task<EditorPage> PickAsync(EditorPage page, int row = 0)
	{
		await page.ClickAsync(page.All(".conn-row")[row]);
		await page.UntilAsync(() => page.Has(".conn"));
		return page;
	}

	private static string Field(EditorPage page, string setting, int connection = 0) => $"#{page.All($".conn [data-setting={setting}] input")[connection].Id}";

	[Fact]
	public async Task WhatIsTyped_CountsWhenTheFieldIsLeft()
	{
		await using var page = await PickAsync(await OpenAsync());
		Assert.Equal("needed", page.One(Field(page, "passphrase"))["placeholder"]);

		await page.FillAsync(Field(page, "port"), "4001");
		Assert.Empty(All);
		await page.EnterAsync(Field(page, "port"), "4002");
		await page.UntilAsync(() => All is [{ Settings: { } settings }] && settings["port"]!.GetValue<int>() == 4002);

		await page.EnterAsync(Field(page, "passphrase"), "open sesame");
		await page.UntilAsync(() => page.One(Field(page, "passphrase"))["placeholder"] == "set");
		Assert.Equal("open sesame", SecretProtection.TryOpen(All[0].Secrets!["passphrase"]));
		Assert.True(page.One(Field(page, "passphrase")).HasClass("masked"));

		await page.ClickAsync($"{Field(page, "passphrase")}-show");
		await page.UntilAsync(() => page.One(Field(page, "passphrase"))["value"] == "open sesame");
		// No step to take back, because it is in no profile.
		Assert.Equal("set", await HiddenAgainAsync(page));
	}

	private static async Task<string?> HiddenAgainAsync(EditorPage page)
	{
		await page.ClickAsync($"{Field(page, "passphrase")}-show");
		await page.UntilAsync(() => page.One(Field(page, "passphrase"))["value"] is null or "");
		return page.One(Field(page, "passphrase"))["placeholder"];
	}

	[Fact]
	public async Task TheChoice_OnlyAppears_WithASecondOne()
	{
		await using var page = await OpenAsync();
		Assert.DoesNotContain("Default", page.Text(".conn-row"));
		Assert.Contains("to fix", page.Text(".conn-row"));

		await page.ClickAsync("[data-connection-add]");
		await page.UntilAsync(() => page.All(".conn-row").Count == 2);
		Assert.Equal(["Demo Game", "Demo Game 2"], page.All(".conn-row").Select(static row => row.One(".nm").Text));
		Assert.Equal("· Default", page.All(".conn-row")[0].One(".d").Text);
		// The new one is what the user wants to fill in.
		await page.UntilAsync(() => page.Has("#connection-details"));
		Assert.Single(page.All(".conn"));
		Assert.Contains("This needs a value.", page.Text(".conn"));
		Assert.True(page.One(Field(page, "passphrase")).HasClass("missing"));
		await page.EnterAsync(Field(page, "passphrase"), "x");
		await page.UntilAsync(() => !page.One(Field(page, "passphrase")).HasClass("missing"));

		await page.ClickAsync("#tab-states");
		await page.ClickAsync("main [data-control='GEAR']");
		await page.UntilAsync(() => page.Has("select[aria-label=Connection]"));
		await page.ChooseAsync("select[aria-label=Connection]", "Demo Game 2");
		await page.UntilAsync(() => page.Host.Edited("used").Computed!["gear"].Settings!["connection"]?.GetValue<string>() == "Demo Game 2");
	}

	[Fact]
	public async Task WhatItLacks_IsAProblem_ThatLeadsToTheExtension()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("#to-fix");
		await page.UntilAsync(() => page.Has(".problem"));
		await page.ClickAsync(page.All(".problem").Single(static problem => problem.Text.Contains("Demo Game needs a value for Passphrase", StringComparison.Ordinal)));
		await page.UntilAsync(() => page.Has(".conn"));
		await page.EnterAsync(Field(page, "passphrase"), "x");
		await page.UntilAsync(() => !page.All(".problem").Any(static problem => problem.Text.Contains("Passphrase", StringComparison.Ordinal)));
	}

	[Fact]
	public async Task ItsState_IsOnlyRed_IfSomebodyHasToDoSomething()
	{
		SetPassphrase();
		LiveRun? run = null;
		await using var page = await OpenAsync(prepare: host => run = new(host) { NoFaults = { "The game isn’t running." } });
		var key = page.One(".conn-row")["data-connection"]!;

		await page.UntilAsync(() => run!.Asked.Count > 0);
		run!.Say((SetupPartKind.Connection, key, "The game isn’t running."));
		run!.Restart();
		await page.UntilAsync(() => page.Has(".conn-row .conn-state"));
		Assert.False(page.One(".conn-row .conn-state").HasClass("bad"));

		run.Say((SetupPartKind.Connection, key, "The game refused the passphrase."));
		await page.UntilAsync(() => page.One(".conn-row .conn-state").HasClass("bad"));

		run.Say((SetupPartKind.Connection, key, ""));
		await page.UntilAsync(() => page.Text(".conn-row .conn-state") == "Connected");
	}

	[Theory]
	[InlineData(false, true)]
	[InlineData(true, true)]
	[InlineData(true, false)]
	public async Task ItsState_IsThere_WhenThePageOpens(bool isWatch, bool hasRoutes)
	{
		SetPassphrase();
		await using var page = await OpenAsync(prepare: host =>
		{
			var run = new LiveRun(host) { IsWatch = isWatch };
			run.Say((SetupPartKind.Connection, "c-game", "It is refused."));
		}, hasRoutes: hasRoutes);

		await page.UntilAsync(() => page.Has(".conn-row .conn-state"));
		Assert.Equal("It is refused.", page.Text(".conn-row .conn-state"));
	}

	[Fact]
	public async Task RemovingOneThatIsUsed_AsksFirst()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("[data-connection-add]");
		await page.UntilAsync(() => page.All(".conn-row").Count == 2);
		// Nobody uses the second one, which is the one that is shown after it was made.
		await page.ClickAsync(page.All(".conn button").Single(static button => button.Text == "Remove" && button["data-action"]!.Contains("Demo Game 2")));
		await page.UntilAsync(() => All.Length == 1);

		await PickAsync(page);
		await page.EnterAsync(Field(page, "passphrase"), "open sesame");
		await page.UntilAsync(() => page.All(".conn button").Any(static button => button.Text == "Reset"));
		await page.ClickAsync(page.All(".conn button").Single(static button => button.Text == "Reset"));
		await page.UntilAsync(() => page.Has("#pick-list .pick-row"));
		Assert.Contains("Used by Used. Passphrase can’t be brought back.", page.Text("#picker-note"));
		// Enter without reading must not throw it away.
		Assert.Equal("Cancel", page.All("#pick-list .pick-row").Single(static row => row["aria-selected"] == "true").Text);
		await page.ClickAsync(page.All("#pick-list .pick-row").Single(static row => row.Text.StartsWith("Reset", StringComparison.Ordinal)));
		await page.UntilAsync(() => All.IsEmpty);
	}

	[Fact]
	public async Task RemovingTheDefault_SaysWhichOneIsNext()
	{
		await using var page = await OpenAsync();
		await page.ClickAsync("[data-connection-add]");
		await page.UntilAsync(() => page.All(".conn-row").Count == 2);
		await PickAsync(page);
		await page.UntilAsync(() => page.Text(".ext-title") == "Demo Game");

		await page.ClickAsync(page.All(".conn button").Single(static button => button.Text == "Remove"));
		await page.UntilAsync(() => page.Has("#pick-list .pick-row"));
		Assert.Contains("Used by Used. Demo Game 2 becomes the default.", page.Text("#picker-note"));
	}

	[Fact]
	public async Task AProfileCanHaveItsOwn()
	{
		await using var page = await PickAsync(await OpenAsync());

		await page.ClickAsync(page.All(".conn button").Single(static button => button.Text.StartsWith("Only for this profile", StringComparison.Ordinal)));

		await page.UntilAsync(() => page.All(".conn-row").Count > 0 && page.Text(".conn-row").Contains("Only this profile"));
		Assert.Contains(All, static connection => connection.Profile == "used");
		Assert.Contains("only for this profile, on this PC", page.Text(".conn-group"));
	}
}
