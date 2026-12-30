using System.Text;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Importing a script by its path, or a profile from a file. What the summary says see <see cref="ImportSummaryPageTests"/>, and for pictures <see cref="ExportPageTests"/>.</summary>
public sealed class ImportPageTests
{
	private const string Path = @"C:\Scripts\combat.cs";

	private static readonly ProfileDocument _Combat = Flight with { Id = "combat", Name = "Combat", Origin = new() { Script = "combat.cs" } };

	/// <summary>Builds and runs nothing: a test says when the script is done, and with what.</summary>
	private sealed class MadeUpScripts : IScriptImporter
	{
		private TaskCompletionSource<string> _Result = new();

		/// <summary>Each run, with the version that the script is changed to first.</summary>
		public List<string?> Runs { get; } = [];

		public bool IsCancelled { get; private set; }
		public Action<string, string?>? Progress { get; private set; }

		public async Task<string> ExportAsync(string path, string? update, Action<string, string?> progress, CancellationToken cancellation)
		{
			Assert.Equal(Path, path);
			_Result = new();
			await using var stops = cancellation.Register(() =>
			{
				IsCancelled = true;
				_Result.TrySetCanceled(cancellation);
			});
			Progress = progress;
			Runs.Add(update);
			return await _Result.Task;
		}

		public void Finish(ProfileDocument profile) => _Result.SetResult(ProfileJson.Write(profile));

		public void Refuse() => _Result.SetException(new OldScriptException(
			new() { Severity = ProblemSeverity.Error, Code = "script.build", Path = string.Empty, Message = "The script can’t be built with SharpSticks 2.0." },
			new() { Version = "2.0", Lines = [new() { Old = "#:package SharpSticks@1.0", New = "#:package SharpSticks@2.0" }] }));
	}

	private readonly MadeUpScripts _Scripts = new();

	private async Task<EditorPage> OpenAsync(params ProfileDocument[] profiles)
	{
		var host = new EditorHost(profiles);
		host.Services = host.Services with { Scripts = _Scripts };
		return await EditorPage.OpenAsync(host);
	}

	private static string[] Rows(EditorPage page) => [..page.All("#picker-list .row").Select(static row => row.One(".nm").Text)];

	private static async Task ShowAsync(EditorPage page)
	{
		await page.ClickAsync("#profile");
		await page.ClickAsync(page.All("#picker-list .row").Single(static row => row.Text.StartsWith("Import…", StringComparison.Ordinal)));
	}

	/// <summary>Types the path and agrees that the script is run.</summary>
	private async Task RunAsync(EditorPage page)
	{
		var runs = _Scripts.Runs.Count;
		await ShowAsync(page);
		await page.TypeAsync($"\"{Path}\"");
		Assert.Equal($"Import “{Path}”", Rows(page)[0]);
		await page.PressAsync("Enter");
		Assert.Contains("Only do this with scripts you trust.", page.Text("#picker-note"), StringComparison.Ordinal);
		Assert.Equal(runs, _Scripts.Runs.Count);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => _Scripts.Runs.Count == runs + 1);
	}

	[Fact]
	public async Task AScript_IsRunAfterTheUserAgreed_AndItsProfileOpened()
	{
		await using var page = await OpenAsync(Flight);
		await RunAsync(page);
		_Scripts.Progress!(IScriptImporter.Building, "Restoring");
		await page.UntilAsync(() => page.Text("#picker-note") == "Building combat.cs…" && page.Text("#picker-detail").EndsWith("Restoring", StringComparison.Ordinal));
		_Scripts.Progress!(IScriptImporter.Exporting, null);
		await page.UntilAsync(() => page.Text("#picker-note") == "Reading the setup of combat.cs…");

		_Scripts.Finish(_Combat);

		await page.UntilAsync(() => page.Text("#profile") == "Combat" && page.Has("#import-summary"));
		Assert.False(page.Has("#profile-picker"));
		Assert.Contains("Imported from combat.cs", page.Text("#import-summary"), StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("Import as another profile")]
	[InlineData("Update Combat")]
	public async Task TheSameScriptAgain_AsksWhatItIsFor(string choice)
	{
		await using var page = await OpenAsync(Flight, _Combat);
		await RunAsync(page);
		_Scripts.Finish(_Combat with { Routes = [.._Combat.Routes!.Value[1..]] });
		await page.UntilAsync(() => page.Has("#picker-note") && page.Text("#picker-note") == "Combat came from the same setup.");
		Assert.Equal(["Update Combat", "Import as another profile", "Cancel"], Rows(page));
		Assert.Equal(2, page.Host.Store.List().Length);

		await page.ClickAsync(page.All("#picker-list .row").Single(row => row.One(".nm").Text == choice));

		await page.UntilAsync(() => !page.Has("#profile-picker") && page.Text("#profile").StartsWith("Combat", StringComparison.Ordinal));
		var isNew = choice != "Update Combat";
		Assert.Equal(isNew ? 3 : 2, page.Host.Store.List().Length);
		Assert.Equal(isNew ? "Combat 2" : "Combat", page.Text("#profile"));
		Assert.Equal(_Combat.Routes!.Value.Length, page.Host.Stored("combat").Routes!.Value.Length);
		Assert.Equal(isNew, page.Host.Store.Branches("combat").HasOnlyMain);
	}

	[Fact]
	public async Task AScriptForAnOldVersion_IsOfferedTheNewOne()
	{
		await using var page = await OpenAsync(Flight);
		await RunAsync(page);
		_Scripts.Refuse();
		await page.UntilAsync(() => page.Has("#picker-update"));
		Assert.Equal("The script can’t be built with SharpSticks 2.0.", page.Text("#picker-error"));
		Assert.Contains(Path, page.Text("#picker-update"), StringComparison.Ordinal);
		Assert.Contains("//#:package SharpSticks@1.0", page.Text("#picker-update"), StringComparison.Ordinal);
		Assert.Contains("#:package SharpSticks@2.0", page.Text("#picker-update"), StringComparison.Ordinal);
		Assert.Equal("Write SharpSticks 2.0 into combat.cs", page.One("#picker-list .row.on .nm").Text);

		// Another path has nothing to do with it.
		await page.PressAsync("Backspace");
		Assert.False(page.Has("#picker-update") || page.Has("#picker-error"));
		await page.PressAsync("Escape");

		await RunAsync(page);
		_Scripts.Refuse();
		await page.UntilAsync(() => page.Has("#picker-update"));
		await page.PressAsync("Enter");
		await page.UntilAsync(() => _Scripts.Runs is [null, null, "2.0"]);
		_Scripts.Finish(_Combat);
		await page.UntilAsync(() => page.Text("#profile") == "Combat");
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task Cancelled_ItImportsNothing_AndSaysIfTheScriptHasChanged(bool isUpdated)
	{
		await using var page = await OpenAsync(Flight);
		await RunAsync(page);
		if (isUpdated)
		{
			_Scripts.Refuse();
			await page.UntilAsync(() => page.Has("#picker-update"));
			await page.PressAsync("Enter");
			await page.UntilAsync(() => _Scripts.Runs.Count == 2);
			_Scripts.Progress!(IScriptImporter.Building, "The script uses SharpSticks 2.0 now.");
			await page.UntilAsync(() => page.Text("#picker-detail").EndsWith("now.", StringComparison.Ordinal));
		}

		await page.PressAsync("Escape");
		await page.UntilAsync(() => _Scripts.IsCancelled);

		Assert.Equal(isUpdated, page.Has("#profile-picker"));
		if (isUpdated)
		{
			Assert.StartsWith("The script was updated before you cancelled.", page.Text("#picker-error"), StringComparison.Ordinal);
		}

		Assert.Single(page.Host.Store.List());
		Assert.Equal("Flight", page.Text("#profile"));
	}

	[Theory]
	[InlineData("broken.json", """{ "formatVersion": 1, "id": """, "“broken.json” can’t be imported. It isn’t a profile, or the file is damaged.")]
	[InlineData("a.cs", "// x", "The browser doesn’t tell where a script is, and it may need the files next to it. Type or paste its path instead.")]
	public async Task AFileThatIsNoProfile_IsRefused(string file, string text, string reason)
	{
		await using var page = await OpenAsync(Flight);
		await ShowAsync(page);

		await page.GiveFileAsync(file, Encoding.UTF8.GetBytes(text));

		await page.UntilAsync(() => page.Has("#picker-error"));
		Assert.Equal(reason, page.Text("#picker-error"));
		Assert.Single(page.Host.Store.List());
	}

	[Fact]
	public async Task WhatIsLeftToFix_LeadsThere_AndTheProfileCannotRunBefore()
	{
		await using var page = await OpenAsync(Flight);
		await RunAsync(page);
		var unsupported = ProfileJson.Parse("""{ "formatVersion": 1, "id": "u", "routes": [{ "kind": "unsupported", "id": "u", "layer": "main", "description": "x" }] }""").Routes!.Value;
		_Scripts.Finish(_Combat with
		{
			Routes = [.._Combat.Routes!.Value, ..unsupported],
			Curves = _Combat.Curves!.SetItem("c1", _Combat.Curves!["stick"] with { Name = null, AutoName = true }),
		});
		await page.UntilAsync(() => page.Has("#import-summary"));
		Assert.True(page.One("#pf-run").IsDisabled && page.One("#run").IsDisabled);
		Assert.False(page.Has("#import-done"));

		// The field stays while a curve gets its first name.
		await page.FillAsync(".im-curves input[data-curve=c1]", "Linear");
		Assert.Equal("Linear", page.One(".im-curves input[data-curve=c1]").Value);

		await page.ClickAsync(page.All(".im-todo").First());
		Assert.True(page.One("#tab-routes").HasClass("on"));
	}
}