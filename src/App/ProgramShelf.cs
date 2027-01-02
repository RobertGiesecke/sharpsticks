using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>A program with one state of a profile in it. The file about.json next to it.</summary>
internal sealed record VersionProgramRecord
{
	public int FormatVersion { get; init; } = 1;

	/// <summary>The versions of the profile that say the same as the program. More than one after going back to an older state.</summary>
	public ImmutableArray<string> Versions { get; init; } = [];

	public DateTimeOffset BuiltAt { get; init; }

	/// <summary>Compiled ahead of time. The others need the .NET runtime.</summary>
	public bool IsNative { get; init; }

	/// <summary>The user wanted it, so it stays as long as one of its versions does.</summary>
	public bool IsAsked { get; init; }

	/// <summary>When the profile last ran in it.</summary>
	public DateTimeOffset? WorkedAt { get; init; }

	/// <summary>It ended without a word when it was started. It isn't used again.</summary>
	public bool IsBroken { get; init; }

	/// <summary>What was built in, in exact versions.</summary>
	public ImmutableArray<PackageDto> Packages { get; init; } = [];
}

/// <param name="Key">See <see cref="HostProject.VersionKey"/>.</param>
/// <param name="Folder">With everything of it.</param>
/// <param name="About">What is known of it.</param>
internal sealed record ShelvedProgram(string Key, string Folder, VersionProgramRecord About)
{
	/// <summary>The program itself, or for one that isn't native its small starter.</summary>
	public string Path => System.IO.Path.Combine(Folder, ProgramShelf.ProgramFolder, HostProject.VersionProgramFile);

	/// <summary>In bytes.</summary>
	public long Size() => new DirectoryInfo(Folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(static file => file.Length);
}

/// <summary>
/// Keeps the programs with a profile in them: a folder for each profile, in it one for each state, and in that the
/// program, a copy of the user's source, and what is known of it.
/// </summary>
/// <param name="folder">Belongs to the app.</param>
internal sealed class ProgramShelf(string folder)
{
	public const string ProgramFolder = "program";
	public const string SourceFolder = "source";
	private const string AboutFile = "about.json";
	private const string OldMark = ".old-";

	private readonly Lock _Gate = new();

	private string FolderOf(string profileId) => Path.Combine(folder, ProfileStore.SafeName(profileId));

	/// <summary>The newest version first. One that can't be read is left out.</summary>
	public ImmutableArray<ShelvedProgram> List(string profileId)
	{
		lock (_Gate)
		{
			return Read(profileId);
		}
	}

	public ShelvedProgram? Find(string profileId, string key) => List(profileId).FirstOrDefault(program => program.Key == key);

	/// <summary>Puts a finished program there, and nothing half-finished.</summary>
	/// <param name="profileId">Whose it is.</param>
	/// <param name="key">What it is found by.</param>
	/// <param name="about">What is known of it.</param>
	/// <param name="program">The folder with its files. They are copied.</param>
	/// <param name="sources">Files with the user's source.</param>
	/// <param name="sounds">Files that the macros of the profile play.</param>
	public ShelvedProgram Add(string profileId, string key, VersionProgramRecord about, string program, IEnumerable<string> sources, IEnumerable<string>? sounds = null)
	{
		var target = Path.Combine(FolderOf(profileId), key);
		var temporary = $"{target}.new-{Guid.NewGuid():N}";
		try
		{
			foreach (var file in Directory.EnumerateFiles(program, "*", SearchOption.AllDirectories))
			{
				Copy(file, Path.Combine(temporary, ProgramFolder, Path.GetRelativePath(program, file)));
			}

			foreach (var file in sources)
			{
				Copy(file, Path.Combine(temporary, SourceFolder, Path.GetFileName(file)));
			}

			CopySounds(temporary, sounds ?? []);

			lock (_Gate)
			{
				Write(temporary, about);
				if (Directory.Exists(target))
				{
					Delete(target);
				}

				Directory.Move(temporary, target);
			}

			return new(key, target, about);
		}
		finally
		{
			if (Directory.Exists(temporary))
			{
				Directory.Delete(temporary, recursive: true);
			}
		}

		static void Copy(string from, string to)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(to)!);
			File.Copy(from, to);
		}
	}

	/// <summary>Copies the sounds that a program doesn't have yet. Those that it has stay as they were when it was made.</summary>
	public static void TakeSounds(ShelvedProgram program, IEnumerable<string> sounds) => CopySounds(program.Folder, sounds);

	/// <summary>Beside the program, where it looks for them.</summary>
	private static void CopySounds(string folder, IEnumerable<string> sounds)
	{
		var target = Path.Combine(folder, ProgramFolder, ProfileSounds.Folder);
		foreach (var sound in sounds)
		{
			var copy = Path.Combine(target, Path.GetFileName(sound));
			if (File.Exists(copy))
			{
				continue;
			}

			try
			{
				Directory.CreateDirectory(target);
				File.Copy(sound, copy);
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				// The step says then that its sound is missing, and all else works.
				Console.Error.WriteLine($"A sound for the program of a version can't be copied: {exception.Message}");
			}
		}
	}

	/// <summary>Does nothing if it is gone.</summary>
	public void Change(string profileId, string key, Func<VersionProgramRecord, VersionProgramRecord> change)
	{
		lock (_Gate)
		{
			if (Read(profileId).FirstOrDefault(program => program.Key == key) is { } known)
			{
				Write(known.Folder, change(known.About));
			}
		}
	}

	/// <summary>Deletes one because the user wants that.</summary>
	/// <returns>False if it is in use or gone.</returns>
	public bool Remove(string profileId, string key)
	{
		lock (_Gate)
		{
			return Read(profileId).FirstOrDefault(program => program.Key == key) is { } known && Delete(known.Folder);
		}
	}

	/// <summary>
	/// Deletes those beyond the limit, and those whose versions are all gone. The one that runs and the one that has worked last
	/// always stay.
	/// </summary>
	/// <param name="profileId">Whose.</param>
	/// <param name="versions">The versions of the profile that there still are.</param>
	/// <param name="keep">How many stay. Those that the user has asked for don't count.</param>
	/// <param name="running">The key of the one that runs.</param>
	public void CleanUp(string profileId, IReadOnlySet<string> versions, int keep, string? running)
	{
		lock (_Gate)
		{
			var all = Read(profileId);
			var lastWorking = all.Where(static program => program.About is { WorkedAt: not null, IsBroken: false }).MaxBy(static program => program.About.WorkedAt)?.Key;
			var left = keep;
			foreach (var program in all)
			{
				var hasVersion = program.About.Versions.Any(versions.Contains);
				var stays = hasVersion && (program.About.IsAsked || left-- > 0);
				if (!stays && program.Key != running && program.Key != lastWorking)
				{
					Delete(program.Folder);
				}
			}

			if (!Directory.Exists(FolderOf(profileId)))
			{
				return;
			}

			// What was in use the last time.
			foreach (var old in Directory.EnumerateDirectories(FolderOf(profileId), $"*{OldMark}*"))
			{
				Delete(old);
			}
		}
	}

	// Under the gate, as all below.
	private ImmutableArray<ShelvedProgram> Read(string profileId)
	{
		var own = FolderOf(profileId);
		if (!Directory.Exists(own))
		{
			return [];
		}

		return
		[
			..Directory.EnumerateDirectories(own).Where(static path => !Path.GetFileName(path).Contains('.')).Select(static path => ReadOne(path)).OfType<ShelvedProgram>()
				.OrderByDescending(static program => program.About.Versions.Max(StringComparer.Ordinal), StringComparer.Ordinal).ThenByDescending(static program => program.About.BuiltAt),
		];
	}

	private static ShelvedProgram? ReadOne(string path)
	{
		try
		{
			return JsonSerializer.Deserialize(SafeRead.Text(Path.Combine(path, AboutFile)), ProgramShelfJsonContext.Default.VersionProgramRecord) is { } about
				? new(Path.GetFileName(path), path, about)
				: null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
		{
			return null;
		}
	}

	private static void Write(string path, VersionProgramRecord about) =>
		SafeWrite.Replace(Path.Combine(path, AboutFile), JsonSerializer.Serialize(about, ProgramShelfJsonContext.Default.VersionProgramRecord) + "\n");

	private static bool Delete(string path)
	{
		try
		{
			// Fails on Windows while the program runs, before anything of it is gone.
			var old = path.Contains(OldMark, StringComparison.Ordinal) ? path : $"{path}{OldMark}{Guid.NewGuid():N}";
			if (old != path)
			{
				Directory.Move(path, old);
			}

			Directory.Delete(old, recursive: true);
			return true;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// Next time.
			return false;
		}
	}
}

[JsonSourceGenerationOptions(WriteIndented = true, NewLine = "\n", PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(VersionProgramRecord))]
internal sealed partial class ProgramShelfJsonContext : JsonSerializerContext;
