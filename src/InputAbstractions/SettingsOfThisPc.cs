using System.Text.Json;

namespace SharpSticks.InputAbstractions;

/// <summary>What the user has set for all profiles on this PC. See <see cref="SharedSettings.ReadThisPc"/>.</summary>
public abstract class SettingsOfThisPc
{
	private protected SettingsOfThisPc()
	{
	}

	/// <returns>Null if nothing is set.</returns>
	internal abstract T? Find<T>() where T : SharedSettings<T>, new();

	internal static SettingsOfThisPc Of(ImmutableArray<SharedSettings> settings) => new Given(settings);

	/// <summary>What counts where nobody says anything. Whoever follows this PC does the same as a profile.</summary>
	internal static T Usual<T>() where T : SharedSettings<T>, new() =>
		SharedSettingForms.Usual<T>() is var usual && usual is ZoneSettings zones ? (T)(object)(zones with { IsAsInProfiles = true }) : usual;

	private sealed class Given(ImmutableArray<SharedSettings> settings) : SettingsOfThisPc
	{
		internal override T? Find<T>() where T : class => settings.OfType<T>().FirstOrDefault();
	}
}

/// <summary>The file with them. The app writes it, and each program that runs a setup reads it itself.</summary>
internal sealed class SettingsFile : SettingsOfThisPc
{
	/// <summary>Another place for the file, for tests.</summary>
	public const string PathVariable = "SHARPSTICKS_DEFAULTS_FILE";

	public const string FileName = "library.defaults.json";
	public const int CurrentVersion = 1;

	/// <summary>Beside the library of devices, as long as the app keeps its profiles at the usual place.</summary>
	public static string DefaultPath => Environment.GetEnvironmentVariable(PathVariable) is { Length: > 0 } path
		? path
		: Path.Combine(Environment.GetEnvironmentVariable("SHARPSTICKS_PROFILES") is { Length: > 0 } folder ? Path.GetFullPath(folder)
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "sharpsticks", "profiles"), FileName);

	private readonly List<(string Type, string? Package, JsonElement Values)> _All = [];

	public static SettingsFile Read(string? path)
	{
		path ??= DefaultPath;
		try
		{
			return File.Exists(path) ? Parse(File.ReadAllText(path)) : new();
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			throw new InvalidOperationException($"The defaults of this PC can't be read: {exception.Message}", exception);
		}
	}

	/// <exception cref="JsonException">It is something else, or from a later version.</exception>
	public static SettingsFile Parse(string json)
	{
		using var document = JsonDocument.Parse(json, new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
		var file = new SettingsFile();
		if (document.RootElement.ValueKind != JsonValueKind.Object)
		{
			throw new JsonException("It isn't a file of SharpSticks.");
		}

		if (document.RootElement.TryGetProperty("formatVersion", out var version) && (!version.TryGetInt32(out var number) || number > CurrentVersion))
		{
			throw new JsonException("The file is from a later version of SharpSticks.");
		}

		if (!document.RootElement.TryGetProperty("defaults", out var defaults) || defaults.ValueKind != JsonValueKind.Array)
		{
			return file;
		}

		foreach (var entry in defaults.EnumerateArray())
		{
			if (entry.ValueKind == JsonValueKind.Object && Text(entry, "type") is { } type
			    && entry.TryGetProperty("values", out var values) && values.ValueKind == JsonValueKind.Object)
			{
				// The document is closed afterwards.
				file._All.Add((type, Text(entry, "package"), values.Clone()));
			}
		}

		return file;

		static string? Text(JsonElement entry, string name) =>
			entry.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
	}

	internal override T? Find<T>() where T : class
	{
		if (SharedSettingForms.Find<T>() is not { } form)
		{
			return null;
		}

		foreach (var (type, package, values) in _All)
		{
			if (type == form.Type && string.Equals(package ?? string.Empty, form.Package ?? string.Empty, StringComparison.OrdinalIgnoreCase))
			{
				return form.Read(new Values(values));
			}
		}

		return null;
	}

	private sealed class Values(JsonElement values) : SharedSettingValues
	{
		protected override double? TryNumber(string name) =>
			values.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;

		protected override bool? TryFlag(string name) =>
			values.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

		protected override string? TryText(string name) =>
			values.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
	}
}
