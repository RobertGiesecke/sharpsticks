using System.Text.Json;
using System.Text.Json.Serialization;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>What is kept of the editor's address.</summary>
internal sealed record EditorAddressDocument
{
	/// <summary>0 until the editor was opened for the first time.</summary>
	public int Port { get; init; }

	/// <summary>Null if there is a new one at every start.</summary>
	public string? Key { get; init; }

	public bool NewKeyAtStart { get; init; }

	/// <summary>What a newer SharpSticks has written. It must not get lost here.</summary>
	[JsonExtensionData]
	public Dictionary<string, JsonElement>? Others { get; init; }
}

/// <summary>
/// The port and the key of the editor, which are the same at every start, so that bookmarks and the installed editor
/// work. They are in a file of their own that only the user can read: whoever has the key can open the editor.
/// </summary>
internal sealed class EditorAddress : IEditorKey, IDisposable
{
	/// <summary>The app with the icon next to the clock.</summary>
	public const string App = "editor";

	/// <summary>The command "editor", which can run beside it.</summary>
	public const string Command = "editor-command";

	private readonly Lock _Gate = new();
	private readonly string? _Path;
	private readonly FileStream? _Own;
	private EditorAddressDocument _Document = new();
	private string _Key = EditorSession.NewToken();

	/// <summary>An address for this run only. Nothing is kept.</summary>
	public EditorAddress()
	{
	}

	/// <summary>The address in this file. A new one if there is none, or if the file is damaged.</summary>
	public EditorAddress(string path)
	{
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			// Held as long as this runs. Another copy with the same file gets an address for its run only.
			_Own = new(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
			_Document = Read(path);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// Nothing is written over a file that may only be locked at this moment.
			_Own?.Dispose();
			_Own = null;
			return;
		}

		_Path = path;
		if (_Document.NewKeyAtStart)
		{
			return;
		}

		if (_Document.Key is { } kept)
		{
			_Key = kept;
			return;
		}

		TryKeep(_Document with { Key = _Key });
	}

	/// <summary>Raised after a new key, on the thread that made it.</summary>
	public event Action? Changed;

	/// <summary>Whether this run has settings or profiles of its own.</summary>
	public static bool IsOfTestRun => Environment.GetEnvironmentVariable("SHARPSTICKS_SETTINGS") is { Length: > 0 } || Environment.GetEnvironmentVariable("SHARPSTICKS_PROFILES") is { Length: > 0 };

	/// <summary>
	/// The file for the app or for the command "editor". Beside the settings that a test run names, or beside its profile
	/// folder; otherwise in the user's data for programs on this PC, which is not copied to others.
	/// </summary>
	public static string PathOf(string name) => PathOf(name, Environment.GetEnvironmentVariable("SHARPSTICKS_SETTINGS"), Environment.GetEnvironmentVariable("SHARPSTICKS_PROFILES"),
		Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

	internal static string PathOf(string name, string? settings, string? profiles, string userData) =>
		settings is { Length: > 0 } ? $"{Path.ChangeExtension(Path.GetFullPath(settings), null)}.{name}.json"
		: profiles is { Length: > 0 } ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(profiles)) + $".{name}.json"
		: Path.Combine(userData, "SharpSticks", name + ".json");

	/// <summary>False if this is an address for this run only.</summary>
	public bool IsKept => _Path is not null;

	/// <summary>0 if there is none yet.</summary>
	public int Port => _Document.Port;

	public string Current => Volatile.Read(ref _Key);

	public bool IsNewAtStart => _Document.NewKeyAtStart;

	/// <summary>Uses this port from now on. If it can't be written, the next start chooses again.</summary>
	public void KeepPort(int port)
	{
		lock (_Gate)
		{
			TryKeep(_Document with { Port = port });
		}
	}

	public void RenewAtStart(bool isOn)
	{
		lock (_Gate)
		{
			Keep(_Document with { NewKeyAtStart = isOn, Key = isOn ? null : _Key });
		}
	}

	public string MakeNew()
	{
		var key = EditorSession.NewToken();
		lock (_Gate)
		{
			if (!IsNewAtStart)
			{
				Keep(_Document with { Key = key });
			}

			Volatile.Write(ref _Key, key);
		}

		Changed?.Invoke();
		return key;
	}

	public void Dispose() => _Own?.Dispose();

	private static EditorAddressDocument Read(string path)
	{
		if (!File.Exists(path))
		{
			return new();
		}

		try
		{
			var document = JsonSerializer.Deserialize(SafeRead.Text(path), EditorAddressJsonContext.Default.EditorAddressDocument) ?? new();
			return document with
			{
				Port = document.Port is > 1023 and <= 65535 ? document.Port : 0,
				// Anything else was not made here, and may be easy to guess.
				Key = document.Key is { Length: 64 } key && key.All(char.IsAsciiHexDigitLower) ? key : null,
			};
		}
		catch (JsonException)
		{
			return new();
		}
	}

	private void TryKeep(EditorAddressDocument document)
	{
		try
		{
			Write(document);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// The address then works for this run.
		}
	}

	private void Keep(EditorAddressDocument document)
	{
		try
		{
			Write(document);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error, Code = "settings.write", Path = string.Empty,
				Message = $"The setting can’t be stored: {exception.Message}",
			});
		}
	}

	private void Write(EditorAddressDocument document)
	{
		if (_Path is not null)
		{
			SafeWrite.Replace(_Path, JsonSerializer.Serialize(document, EditorAddressJsonContext.Default.EditorAddressDocument) + "\n", isPrivate: true);
		}

		_Document = document;
	}
}

[JsonSourceGenerationOptions(WriteIndented = true, NewLine = "\n", PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(EditorAddressDocument))]
internal sealed partial class EditorAddressJsonContext : JsonSerializerContext;
