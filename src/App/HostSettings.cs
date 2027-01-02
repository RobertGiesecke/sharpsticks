using System.Text.Json;
using System.Text.Json.Serialization;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>What the user has set for the app itself and not for a profile. It belongs to this PC.</summary>
internal sealed record HostSettings
{
	public static HostSettings Default { get; } = new();

	/// <summary>How many applied versions that the user has neither named nor noted stay on each branch.</summary>
	public int KeptApplied { get; init; } = 100;

	/// <summary>The same for the ones that the app has kept by itself.</summary>
	public int KeptAutomatic { get; init; } = 50;

	/// <summary>
	/// Opens the user's code in a program that the app doesn't know: its whole path in quotes, then its arguments, in which
	/// {solution}, {file} and {line} are replaced. Without any, it only gets the solution.
	/// </summary>
	public string CodeCommand { get; init; } = string.Empty;

	/// <summary>What opens the user's code. Null for the program that was used last.</summary>
	public ChosenProgram? CodeProgram { get; init; }

	/// <summary>Whether a sound says that two profiles want to run and the user has to choose.</summary>
	public bool PlaysSound { get; init; } = true;

	/// <summary>Whether nuget.org is asked for newer versions of the extensions that are from there, see <see cref="PackageNews"/>.</summary>
	public bool LooksForNewer { get; init; } = true;

	/// <summary>Whether the editor says which extensions there are for the devices and games of a profile.</summary>
	public bool SuggestsExtensions { get; init; } = true;

	/// <summary>The ids of the packages that the user doesn't want to be suggested.</summary>
	public string[] NotSuggested { get; init; } = [];

	/// <summary>Whether the start of the app and the editor say that the .NET SDK isn't there. What needs it says so anyway.</summary>
	public bool SaysSdkIsMissing { get; init; } = true;

	/// <summary>How many programs with a version in them stay for each profile, see <see cref="ProgramShelf"/>.</summary>
	public int KeptPrograms { get; init; } = 30;

	/// <summary>Folders with packages beside the one that the app has made.</summary>
	public string[] PackageFolders { get; init; } = [];

	/// <summary>What a newer SharpSticks has written. It must not get lost here.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? Others { get; init; }

	/// <summary>With numbers that make sense, whatever is in the file.</summary>
	public HostSettings Checked() => this with
	{
		KeptApplied = Math.Max(1, KeptApplied), KeptAutomatic = Math.Max(1, KeptAutomatic), KeptPrograms = Math.Max(1, KeptPrograms),
		PackageFolders = [..(PackageFolders ?? []).Where(Path.IsPathFullyQualified)],
		NotSuggested = [..(NotSuggested ?? []).Where(static package => package is not null && PackageVersion.IsId(package)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)],
	};
}

/// <summary>Keeps the settings in a file. All of the app uses the same one.</summary>
/// <param name="path">Doesn't have to exist.</param>
internal sealed class HostSettingsFile(string path)
{
	private readonly Lock _Gate = new();
	private (DateTime WrittenAt, HostSettings Settings)? _Known;

	public HostSettingsFile(ProfileCatalog catalog) : this(Path.Combine(catalog.Folder, "versions", "settings.json"))
	{
	}

	/// <summary>Raised after a change here, on the thread that made it.</summary>
	public event Action? Changed;

	/// <summary>What is set now. The defaults if the file can't be read, which nobody has to be bothered with.</summary>
	public HostSettings Current => CurrentOrNull ?? HostSettings.Default;

	/// <summary>Null if the file can't be read. Whoever deletes what is beyond a limit must not go by the defaults then.</summary>
	public HostSettings? CurrentOrNull
	{
		get
		{
			lock (_Gate)
			{
				try
				{
					return Read();
				}
				catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
				{
					return null;
				}
			}
		}
	}

	/// <exception cref="IOException">The file can't be read or written.</exception>
	/// <exception cref="UnauthorizedAccessException">The same.</exception>
	/// <exception cref="JsonException">The file is damaged. It isn't overwritten.</exception>
	public void Change(Func<HostSettings, HostSettings> change)
	{
		lock (_Gate)
		{
			var settings = change(Read()).Checked();
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			SafeWrite.Replace(path, JsonSerializer.Serialize(settings, HostSettingsJsonContext.Default.HostSettings) + "\n");
			_Known = null;
		}

		Changed?.Invoke();
	}

	private HostSettings Read()
	{
		var writtenAt = File.GetLastWriteTimeUtc(path);
		if (_Known is { } known && known.WrittenAt == writtenAt)
		{
			return known.Settings;
		}

		if (SafeRead.TextOrNull(path) is not { } text)
		{
			return HostSettings.Default;
		}

		var settings = (JsonSerializer.Deserialize(text, HostSettingsJsonContext.Default.HostSettings) ?? HostSettings.Default).Checked();
		_Known = (writtenAt, settings);
		return settings;
	}
}

[JsonSourceGenerationOptions(WriteIndented = true, NewLine = "\n", PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(HostSettings))]
internal sealed partial class HostSettingsJsonContext : JsonSerializerContext;
