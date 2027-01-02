using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>The settings of the app as the editor's page shows them.</summary>
/// <param name="settings">Where they are kept.</param>
/// <param name="ownFolder">The folder for packages that is always there.</param>
/// <param name="search">Finds the programs for the user's code.</param>
/// <param name="login">Null where the app can't start at login, or isn't the one that would.</param>
internal sealed class SettingsForEditor(HostSettingsFile settings, string ownFolder, CodeSearch search, IStartAtLogin? login = null) : IEditorSettings
{
	public EditorSettings Read()
	{
		var current = settings.Current;
		return new()
		{
			KeptApplied = current.KeptApplied, KeptAutomatic = current.KeptAutomatic, OwnFolder = ownFolder, PlaysSound = current.PlaysSound, LooksForNewer = current.LooksForNewer, SuggestsExtensions = current.SuggestsExtensions, NotSuggested = [..current.NotSuggested], StartsAtLogin = login?.IsEnabled, CodeCommand = current.CodeCommand,
			CodeProgram = current.CodeProgram is { } chosen ? new(chosen.Id, chosen.Name, chosen.Path) : null,
			CodePrograms = [..search.All(current).Where(static program => program.Id is not (CodePrograms.Files or CodePrograms.Own))
				// Not the chosen one first: the list must not move under the pointer.
				.OrderBy(static program => program.Id == CodePrograms.Default).ThenBy(static program => program.Name, StringComparer.OrdinalIgnoreCase).Select(static program =>
				new FoundProgram(program.Id, program.Name, program.Id == CodePrograms.Default ? string.Empty : program.Path))],
			Folders = [..current.PackageFolders.Select(static path => new PackageFolder(path, Directory.Exists(path) ? PackageFiles.In(path).Length : null))],
		};
	}

	public void KeepVersions(int? applied, int? automatic) =>
		Change(current => current with { KeptApplied = applied ?? current.KeptApplied, KeptAutomatic = automatic ?? current.KeptAutomatic });

	public void PlaySound(bool isOn) => Change(current => current with { PlaysSound = isOn });

	public void LookForNewer(bool isOn) => Change(current => current with { LooksForNewer = isOn });

	public bool SuggestsExtensions => settings.Current.SuggestsExtensions;
	public ImmutableArray<string> NotSuggested => [..settings.Current.NotSuggested];
	public void SuggestExtensions(bool isOn) => Change(current => current with { SuggestsExtensions = isOn });

	public void Suggest(string package, bool isWanted) => Change(current => current with
	{
		NotSuggested = [..current.NotSuggested.Where(known => !ProfileIds.Comparer.Equals(known, package)), ..isWanted ? Array.Empty<string>() : [package]],
	});

	public void StartAtLogin(bool isOn)
	{
		if (login is null)
		{
			throw Refused("settings.login", "SharpSticks doesn’t start at login from here. Use the SharpSticks icon in the tray.");
		}

		try
		{
			login.IsEnabled = isOn;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
		{
			throw Refused("settings.write", $"The setting can’t be stored: {exception.Message}");
		}
	}

	public void OpenCodeWith(string command)
	{
		command = command.Trim();
		// Looking for a program on another PC would send the user's name there.
		if (command.Length > 0 && (command.TrimStart('"') is ['\\' or '/', '\\' or '/', ..] || CodePrograms.FromCommand(command) is null))
		{
			throw Refused("command.path", "Start with the whole path of a program on this PC. Put it in quotes if it has spaces.");
		}

		// Who enters a command wants it to be used.
		Change(current => current with
		{
			CodeCommand = command,
			CodeProgram = command.Length > 0 ? new() { Id = CodePrograms.Own } : current.CodeProgram?.Id == CodePrograms.Own ? null : current.CodeProgram,
		});
	}

	public void FindCodePrograms() => search.Search();

	public void ChooseCodeProgram(string id)
	{
		if (id.Length == 0)
		{
			Change(static current => current with { CodeProgram = null });
			return;
		}

		var program = search.All(settings.Current).FirstOrDefault(program => program.Id == id && id != CodePrograms.Files)
		              ?? throw Refused("custom.program", "This program was not found on this PC. Choose another one.");
		Change(current => current with
		{
			CodeProgram = id is CodePrograms.Own or CodePrograms.Default
				? new() { Id = id, Name = program.Name }
				: new() { Id = id, Name = program.Name, Path = program.Path, OpensSolution = program.OpensSolution },
		});
	}

	public void AddFolder(string path)
	{
		// People copy paths with quotes around them.
		path = path.Trim().Trim('"');
		// A path to another PC would send the user's name there.
		if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
		{
			throw Refused("folder.path", "Enter the whole path of a folder on this PC.");
		}

		path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
		if (!Directory.Exists(path))
		{
			throw Refused("folder.missing", $"There is no folder {path}.");
		}

		if (IsSame(path, ownFolder) || settings.Current.PackageFolders.Any(known => IsSame(known, path)))
		{
			throw Refused("folder.known", "This folder is used already.");
		}

		Change(current => current with { PackageFolders = [..current.PackageFolders, path] });
	}

	public void RemoveFolder(string path) =>
		Change(current => current with { PackageFolders = [..current.PackageFolders.Where(known => !IsSame(known, path))] });

	private static bool IsSame(string one, string other) =>
		string.Equals(one, other, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

	private void Change(Func<HostSettings, HostSettings> change)
	{
		try
		{
			settings.Change(change);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			throw Refused("settings.write", $"The setting can’t be stored: {exception.Message}");
		}
	}

	private static ProfileException Refused(string code, string message) => new([new() { Severity = ProblemSeverity.Error, Code = code, Path = string.Empty, Message = message }]);
}
