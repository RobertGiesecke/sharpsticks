using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>The menu for a terminal, with typed lines and without a process: what it starts and stops goes to fakes.</summary>
public sealed class TerminalMenuTests : IDisposable
{
	private readonly string _Folder = Path.Combine(Path.GetTempPath(), $"sharpsticks-menu-{Guid.NewGuid():N}");
	private readonly ProfileAutomationTests.Programs _Programs = new();
	private readonly ProfileAutomationTests.Runs _Runs = new();
	private readonly ProfileCatalog _Catalog;
	private readonly ProfileAutomation _Automation;
	private bool _HasQuit;

	public TerminalMenuTests()
	{
		Directory.CreateDirectory(_Folder);
		Write("black", "Black", """ "activation": { "programs": ["InTheBlack.exe"] }, """);
		Write("hand", "Hand", string.Empty);
		_Catalog = new(_Folder);
		_Automation = new(_Catalog.Read, _Runs, _Programs, new AppSettingsInMemory(), new ProfileAutomationTests.ManualClock());
		_Automation.Start();
		Settle();
	}

	public void Dispose()
	{
		_Automation.Dispose();
		Directory.Delete(_Folder, recursive: true);
	}

	private void Write(string id, string name, string activation) => File.WriteAllText(Path.Combine(_Folder, $"{id}.json"),
		Json(ButtonRoute).Replace("\"id\": \"test\",", $"\"id\": \"{id}\", {activation}").Replace("\"name\": \"Test profile\"", $"\"name\": \"{name}\""));

	private void Settle() => _Automation.LookAsync().GetAwaiter().GetResult();

	/// <summary>What the menu wrote, one text for each time it was shown.</summary>
	private Task<string[]> TypeAsync(params string[] lines) => TypeAsync(null, null, lines);

	private async Task<string[]> TypeAsync(Action? openEditor, AutostartEntry? autostart, params string[] lines)
	{
		// Nothing is ever launched: with an automation, the menu starts and stops through it.
		await using var supervisor = new ProfileSupervisor(static _ => throw new InvalidOperationException("No process in a test."), null);
		var written = new StringWriter();
		var menu = new TerminalMenu(_Catalog, supervisor, _Automation, new StringReader(string.Join('\n', lines)), written)
		{
			OpenEditor = openEditor,
			Autostart = autostart,
		};
		await menu.RunAsync();
		_HasQuit = menu.HasQuit;
		return written.ToString().Split("q Quit", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
	}

	[Fact]
	public async Task A_GivesTheProfilesBackToThePrograms_AfterAStartByHand()
	{
		var shown = await TypeAsync("2", "a");

		Assert.Equal(3, shown.Length);
		Assert.Contains("1 Black (waiting for InTheBlack.exe)", shown[0]);
		Assert.Contains("a Automatic (on)", shown[0]);
		// Started by hand: programs decide nothing until it is stopped or given back.
		Assert.DoesNotContain("(on)", shown[1]);
		Assert.Contains("a Automatic", shown[1]);
		Assert.Contains("a Automatic (on)", shown[2]);
		Assert.True(_Automation.IsAutomatic);
		Assert.Equal("start hand", _Runs.Log[0]);
	}

	[Fact]
	public async Task E_OpensTheEditor_AndOnlyWhereThereIsOne()
	{
		var opened = 0;
		var shown = await TypeAsync(() => opened++, null, "e", "q");
		Assert.Equal(1, opened);
		Assert.Contains("e Editor", shown[0]);
		Assert.True(_HasQuit);

		shown = await TypeAsync("e");
		Assert.DoesNotContain("Editor", shown[0]);
		Assert.DoesNotContain("Start at login", shown[0]);
	}

	[Fact]
	public async Task L_SwitchesStartAtLogin_OnAndOff()
	{
		var autostart = new AutostartEntry(Path.Combine(_Folder, "config"), "/opt/sharpsticks/sharpsticks");
		var shown = await TypeAsync(null, autostart, "l");
		Assert.Contains("l Start at login   o", shown[0]);
		Assert.Contains("l Start at login (on)", shown[1]);
		Assert.True(File.Exists(Path.Combine(_Folder, "config", "autostart", "sharpsticks.desktop")));
		// The input only ended, as for an app that was started without a terminal: nobody said quit.
		Assert.False(_HasQuit);

		shown = await TypeAsync(null, autostart, "l");
		Assert.Contains("l Start at login (on)", shown[0]);
		Assert.DoesNotContain("(on)   o", shown[1]);
		Assert.False(File.Exists(Path.Combine(_Folder, "config", "autostart", "sharpsticks.desktop")));
	}

	[Fact]
	public async Task S_StopsWhatRuns_AndANumberOutsideTheListDoesNothing()
	{
		var shown = await TypeAsync("7", "2", "s");

		Assert.Equal(4, shown.Length);
		Assert.Equal(["start hand", "stop hand"], _Runs.Log);
	}
}
