using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>Chooses how scripts are imported.</summary>
internal static class ScriptImport
{
	/// <summary>Names a JSON file that is given instead of running anything, for trying the page.</summary>
	private const string CannedVariable = "SHARPSTICKS_SCRIPT_EXPORT";

	/// <param name="feed">Asked for the packages of this app's version that aren't on this PC.</param>
	public static IScriptImporter Create(NuGetFeed feed)
	{
		var updater = new ScriptUpdater(ScriptUpdater.DefaultPackages, LibraryVersion.Current) { IsOnline = feed.HasVersionAsync, FolderOf = CustomCommand.Packages().FolderOf };
		return Environment.GetEnvironmentVariable(CannedVariable) is { Length: > 0 } file
			? new Canned(file, updater)
			: new ScriptImporter(new ScriptProcessRunner(static () => OperatingSystem.IsWindows() ? ScriptJob.Create() : null), updater);
	}

	/// <summary>Runs nothing, but a script that exists is offered its update and gets it.</summary>
	private sealed class Canned(string file, ScriptUpdater updater) : IScriptImporter
	{
		public string? ReadScript(string path) => ScriptImporter.ReadText(path);

		public async Task<string> ExportAsync(string path, string? update, Action<string, string?> progress, CancellationToken cancellation)
		{
			progress(IScriptImporter.Building, null);
			if (update is not null)
			{
				await updater.ApplyAsync(path, update, cancellation).ConfigureAwait(false);
				progress(IScriptImporter.Building, $"The script uses SharpSticks {update} now.");
			}

			await Task.Delay(700, cancellation).ConfigureAwait(false);
			if (update is null && File.Exists(path) && await updater.FindAsync(path, cancellation).ConfigureAwait(false) is { } possible)
			{
				throw new OldScriptException(new()
				{
					Severity = ProblemSeverity.Error,
					Code = "script.build",
					Path = string.Empty,
					Message = $"The script can’t be built with SharpSticks {updater.Version}, the version of this app.\nmy-setup.cs(3,5): error CS0103: The name 'Old' does not exist",
				}, possible);
			}

			progress(IScriptImporter.Exporting, null);
			await Task.Delay(300, cancellation).ConfigureAwait(false);
			return await File.ReadAllTextAsync(file, cancellation).ConfigureAwait(false);
		}
	}
}
