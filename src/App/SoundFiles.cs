using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// The sounds that macros play: files in a folder beside the profiles. Unlike a picture, each keeps the name that the user gave it, because
/// the name is what a step shows. One with the same name and another content gets a number.
/// </summary>
/// <remarks>Nothing here deletes a sound: the user may have put it there, and a script may play it.</remarks>
/// <param name="profiles">The folder of the profiles.</param>
internal sealed class SoundFiles(string profiles) : ISoundFiles
{
	private readonly string _Folder = Path.Combine(profiles, ProfileSounds.Folder);
	private readonly Lock _Gate = new();

	/// <summary>Keeps a sound.</summary>
	/// <param name="given">What the file was called. It can come from anybody.</param>
	/// <param name="bytes">All of it.</param>
	/// <returns>Its name, or why it is refused, in words for the user.</returns>
	public (string? Name, string? Refusal) Save(string given, ReadOnlySpan<byte> bytes)
	{
		if (bytes.Length > ProfileSounds.MaxBytes)
		{
			return (null, $"The sound is larger than {ProfileSounds.MaxBytes / 1_000_000} MB. Use a shorter one, or an MP3 file.");
		}

		// By the content: what plays it looks at that too.
		if (ProfileSounds.ExtensionOf(bytes) is not { } extension)
		{
			return (null, "This isn’t a WAV, MP3 or FLAC file.");
		}

		var title = TitleOf(given);
		try
		{
			lock (_Gate)
			{
				Directory.CreateDirectory(_Folder);
				for (var number = 1;; number++)
				{
					var name = (number == 1 ? title : $"{title} {number}") + extension;
					var path = Path.Combine(_Folder, name);
					if (File.Exists(path))
					{
						if (new FileInfo(path).Length == bytes.Length && bytes.SequenceEqual(File.ReadAllBytes(path)))
						{
							return (name, null);
						}

						continue;
					}

					// Under another name first, so that a profile never plays half of it.
					var temporary = Path.Combine(_Folder, $"{Guid.NewGuid():N}.new");
					using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
					{
						file.Write(bytes);
					}

					File.Move(temporary, path);
					return (name, null);
				}
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return (null, $"The sound can’t be stored: {exception.Message}");
		}
	}

	/// <summary>The name without the kind, as both systems can have it.</summary>
	private static string TitleOf(string given)
	{
		var name = given[(given.LastIndexOfAny(['/', '\\']) + 1)..];
		var title = name.LastIndexOf('.') is > 0 and var dot ? name[..dot] : name;
		title = new string([..title.Select(static c => char.IsControl(c) || char.IsSurrogate(c) || "\"<>|?*:".Contains(c) ? '-' : c)]).Trim('.', ' ');
		title = (title.Length > 80 ? title[..80] : title).TrimEnd('.', ' ');
		// Windows takes these for devices, with any ending.
		return title.Length == 0 ? "sound"
			: title.Split('.')[0].ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" or ['C', 'O', 'M', _] or ['L', 'P', 'T', _] ? $"sound {title}"
			: title;
	}

	/// <summary>The file of a sound. Null if there is none, or if the name can't be one.</summary>
	public string? Find(string name) => ProfileSounds.IsFileName(name) && Path.Combine(_Folder, name) is var path && File.Exists(path) ? path : null;

	public long? SizeOf(string name)
	{
		try
		{
			return Find(name) is { } path ? new FileInfo(path).Length : null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	public ImmutableArray<string> List()
	{
		try
		{
			return Directory.Exists(_Folder)
				? [..Directory.EnumerateFiles(_Folder).Select(static path => Path.GetFileName(path)).Where(ProfileSounds.IsFileName).Order(StringComparer.CurrentCultureIgnoreCase)]
				: [];
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return [];
		}
	}

	public static string ContentType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
	{
		".mp3" => "audio/mpeg",
		".flac" => "audio/flac",
		_ => "audio/wav",
	};
}
