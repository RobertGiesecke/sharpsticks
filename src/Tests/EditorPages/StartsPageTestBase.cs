using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The editor of an app whose profiles start with programs.</summary>
public abstract class StartsPageTestBase : IAsyncDisposable
{
	private protected readonly ProfileAutomationTests.Programs _Programs = new();
	private readonly ProfileAutomationTests.Runs _Runs = new();
	private protected readonly AppSettingsInMemory _Settings = new();
	private ProfileAutomation? _Automation;
	private EditorPage? _Page;

	public async ValueTask DisposeAsync()
	{
		if (_Page is not null)
		{
			await _Page.DisposeAsync();
		}

		_Automation?.Dispose();
		GC.SuppressFinalize(this);
	}

	/// <summary>The app with its automation. The programs are made up, and nothing starts.</summary>
	private protected Task<EditorPage> OpenAsync(params ProfileDocument[] profiles) => OpenAsync(null, profiles);

	/// <inheritdoc cref="EditorHost(string?, ProfileDocument[])"/>
	private protected async Task<EditorPage> OpenAsync(string? kinds, params ProfileDocument[] profiles)
	{
		EditorHost? host = null;
		var automation = _Automation = new(() => new ProfileCatalog(host!.Folder).Read(), _Runs, _Programs, _Settings) { PauseDelay = TimeSpan.Zero };
		host = new(kinds, profiles) { Control = new AutomationControl(automation, id => ProfileIds.Comparer.Equals(id, _Runs.Running?.Id)), RunningId = () => _Runs.Running?.Id };
		host.Services = host.Services with { Status = automation, Programs = automation };
		host.Services.Sessions.FileChanged += automation.FileChanged;
		host.Services.Sessions.ListChanged += automation.Refresh;
		automation.Start();
		await automation.LookAsync();
		_Page = await EditorPage.OpenAsync(host);
		await _Page.ClickAsync("#tab-profile");
		return _Page;
	}

	private protected static ProfileDocument StartedBy(string name, string program = "Game.exe") => EditorProfiles.Change(name, $$""" "activation": { "programs": ["{{program}}"] } """);

	private protected static async Task StateAsync(EditorPage page, string state) => await page.UntilAsync(() => page.Text("#pf-state") == state, state);

	private protected static async Task HeaderAsync(EditorPage page, string state) => await page.UntilAsync(() => page.Text("#run-state") == state, state);
}
