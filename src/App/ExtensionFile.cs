using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>What the app itself knows about the user's extensions. It can't be found out from the other files.</summary>
internal sealed record ExtensionRecord
{
	public int FormatVersion { get; init; } = 1;

	/// <summary>What every profile gets.</summary>
	public ImmutableArray<PackageDto> Global { get; init; } = [];

	/// <summary>By package id in lower case.</summary>
	public ImmutableSortedDictionary<string, SourceRecord> Sources { get; init; } = ImmutableSortedDictionary<string, SourceRecord>.Empty;

	public SourceRecord Source(string id) => Sources.GetValueOrDefault(id.ToLowerInvariant()) ?? new();

	public ExtensionRecord With(string id, SourceRecord source) => this with { Sources = Sources.SetItem(id.ToLowerInvariant(), source) };

	/// <summary>The packages that were made of a script. By package id in lower case.</summary>
	public ImmutableSortedDictionary<string, ScriptRecord> Scripts { get; init; } = ImmutableSortedDictionary<string, ScriptRecord>.Empty;

	public ScriptRecord? Script(string id) => Scripts.GetValueOrDefault(id.ToLowerInvariant());

	public ExtensionRecord WithScript(string id, ScriptRecord script) => this with { Scripts = Scripts.SetItem(id.ToLowerInvariant(), script) };
}

internal sealed record ScriptRecord
{
	/// <summary>The whole path of the .cs file.</summary>
	public required string Path { get; init; }

	/// <summary>The newest version that was made of it.</summary>
	public required string Version { get; init; }

	/// <summary>The text that <see cref="Version"/> was made of.</summary>
	public required string Content { get; init; }
}

internal sealed record SourceRecord
{
	/// <summary>
	/// The number of the last debug version. It only goes up, whatever becomes of the packages, the folder and the
	/// version in the project: NuGet never looks again at a version that it has seen, and the number alone orders the builds.
	/// </summary>
	public int LastNumber { get; init; }

	/// <summary>
	/// The name of the folder whose code may run here: the app has created it, or the user was asked. Another
	/// folder with the same id is asked about again.
	/// </summary>
	public string? Folder { get; init; }

	/// <summary>The newest debug version.</summary>
	public string? Version { get; init; }

	/// <summary>The code that <see cref="Version"/> was made of.</summary>
	public string? Content { get; init; }

	/// <summary>What came out of the build of that code.</summary>
	public string? Output { get; init; }

	/// <summary>All profiles have it, or once had it. Then a kept version of any profile may need an old debug version.</summary>
	public bool WasGlobal { get; init; }

	public bool IsTrusted(string folder) => Folder is { } known && string.Equals(known, Path.GetFileName(folder), StringComparison.OrdinalIgnoreCase);
}

/// <summary>Keeps the <see cref="ExtensionRecord"/> next to the folder with the user's code.</summary>
/// <remarks>Not in the cache, which can be deleted at any time.</remarks>
internal sealed class ExtensionFile(string path)
{
	public const string Name = "extensions.json";
	private static readonly TimeSpan _LockTimeout = TimeSpan.FromSeconds(10);
	private readonly Lock _Gate = new();

	/// <summary>Empty if there is none yet.</summary>
	/// <exception cref="ProfileException">It can't be read. Starting over would use numbers twice.</exception>
	public ExtensionRecord Read()
	{
		for (var tries = 10;; tries--)
		{
			try
			{
				// Nothing may be built, kept or deleted as if there were no extensions while another thread replaces it.
				return SafeRead.TextOrNull(path) is { } text ? JsonSerializer.Deserialize(text, ExtensionJsonContext.Default.ExtensionRecord) ?? new() : new();
			}
			// Another process of the app is replacing it.
			catch (Exception exception) when (tries > 1 && exception is IOException or UnauthorizedAccessException)
			{
				Thread.Sleep(20);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
			{
				throw Failure(exception);
			}
		}
	}

	/// <summary>Changes the record while no other process of the app does.</summary>
	/// <returns>What is stored now.</returns>
	/// <exception cref="ProfileException">It can't be stored.</exception>
	public ExtensionRecord Update(Func<ExtensionRecord, ExtensionRecord> change)
	{
		lock (_Gate)
		{
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(path)!);
				using var _ = LockFile();
				var before = Read();
				var after = change(before);
				foreach (var package in after.Global.Where(package => !after.Source(package.Id).WasGlobal))
				{
					after = after.With(package.Id, after.Source(package.Id) with { WasGlobal = true });
				}

				if (after != before)
				{
					SafeWrite.Replace(path, JsonSerializer.Serialize(after, ExtensionJsonContext.Default.ExtensionRecord) + "\n");
				}

				return after;
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				throw Failure(exception);
			}
		}
	}

	private FileStream LockFile()
	{
		var since = Stopwatch.GetTimestamp();
		while (true)
		{
			try
			{
				return new(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && Stopwatch.GetElapsedTime(since) < _LockTimeout)
			{
				Thread.Sleep(20);
			}
		}
	}

	private ProfileException Failure(Exception exception) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error, Code = "extensions.file", Path = string.Empty,
		Message = $"The list of your extensions can’t be used: {exception.Message} It is the file {path}.",
	});
}

[JsonSourceGenerationOptions(
	WriteIndented = true,
	NewLine = "\n",
	GenerationMode = JsonSourceGenerationMode.Metadata,
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ExtensionRecord))]
internal sealed partial class ExtensionJsonContext : JsonSerializerContext;
