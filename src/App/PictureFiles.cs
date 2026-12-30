using System.Collections.Concurrent;
using System.Security.Cryptography;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// The pictures of devices: files in a folder beside the profiles, each named by its content. A profile only names
/// them, so a version or a branch costs a name and never the bytes, and the same photo is stored once.
/// </summary>
/// <param name="profiles">The folder of the profiles.</param>
internal sealed class PictureFiles(string profiles)
{
	/// <summary>A file that young may be named by an edit that isn't stored yet, also one of another instance of the app.</summary>
	// A picture that nothing names is deleted after a day, and never while the app that served it still runs.
	internal static readonly TimeSpan KeptFor = TimeSpan.FromDays(1);

	private static readonly TimeSpan CleansEvery = TimeSpan.FromHours(6);

	private readonly string _Folder = Path.Combine(profiles, DevicePictures.Folder);

	// What a page was given or has sent since the app started. An undo step of a page can name it, and nothing else knows of those.
	private readonly ConcurrentDictionary<string, bool> _Used = new(StringComparer.Ordinal);
	private readonly Lock _Gate = new();
	private long _CleanedAt = long.MinValue;

	/// <summary>Keeps a picture.</summary>
	/// <returns>Its name, or why it is refused, in words for the user.</returns>
	public (string? Name, string? Refusal) Save(ReadOnlySpan<byte> bytes)
	{
		if (bytes.Length > DevicePictures.MaxBytes)
		{
			return (null, $"The picture is larger than {DevicePictures.MaxBytes / (1024 * 1024)} MB even after it was scaled down, so it isn’t kept.");
		}

		if (ExtensionOf(bytes) is not { } extension)
		{
			return (null, "This isn’t a picture the editor can keep.");
		}

		var name = Convert.ToHexStringLower(SHA256.HashData(bytes)) + extension;
		var path = Path.Combine(_Folder, name);
		try
		{
			lock (_Gate)
			{
				_Used[name] = true;
				Directory.CreateDirectory(_Folder);
				if (File.Exists(path))
				{
					// The same content. It counts as new, so that the cleanup leaves it to the edit that names it.
					File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
					return (name, null);
				}

				// Under another name first: a half file must never have the name that stands for its whole content.
				var temporary = Path.Combine(_Folder, $"{Guid.NewGuid():N}.new");
				using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
				{
					file.Write(bytes);
				}

				File.Move(temporary, path);
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return (null, $"The picture can’t be stored: {exception.Message}");
		}

		return (name, null);
	}

	/// <summary>The file of a picture that a page asks for. Null if there is none, or if the name is not one of a picture.</summary>
	public string? Find(string name)
	{
		if (!DevicePictures.IsFileName(name) || Path.Combine(_Folder, name) is var path && !File.Exists(path))
		{
			return null;
		}

		_Used[name] = true;
		return path;
	}

	/// <summary>See <see cref="EditorServices.PictureSize"/>.</summary>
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

	public static string ContentType(string name) => name.EndsWith(".jpg", StringComparison.Ordinal) ? "image/jpeg" : "image/webp";

	// What the page makes: WebP, or JPEG where the browser can't write WebP.
	private static string? ExtensionOf(ReadOnlySpan<byte> bytes) =>
		bytes.Length > 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes[8..12].SequenceEqual("WEBP"u8) ? ".webp"
		: bytes.Length > 3 && bytes[..3].SequenceEqual((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) ? ".jpg"
		: null;

	/// <summary>A test lets it leave a file out.</summary>
	internal Func<string, IEnumerable<string>> List { get; init; } = static folder => Directory.EnumerateFiles(folder, "*.json", SearchOption.AllDirectories);

	/// <summary>Also those that another process may be replacing. If one of them can't be read, nothing is deleted.</summary>
	private IEnumerable<string> Files() => FileReplacements.List(profiles, ".json", SearchOption.AllDirectories, List).Concat(FileReplacements.Elsewhere(profiles, ".json"));

	/// <summary>Cleans up in the background if that wasn't done for a while. Called where versions are thinned out.</summary>
	public void CleanUpSoon()
	{
		var now = Environment.TickCount64;
		lock (_Gate)
		{
			if (_CleanedAt != long.MinValue && now - _CleanedAt < (long)CleansEvery.TotalMilliseconds)
			{
				return;
			}

			_CleanedAt = now;
		}

		_ = Task.Run(() => CleanUp(DateTime.UtcNow));
	}

	/// <summary>
	/// Deletes the pictures that nothing names: no profile, device file, kept version, branch or draft, and no undo
	/// step of an open editor. Whatever is in doubt stays.
	/// </summary>
	/// <returns>The names of the deleted ones.</returns>
	public IReadOnlyList<string> CleanUp(DateTime utcNow)
	{
		var deleted = new List<string>();
		try
		{
			if (!Directory.Exists(_Folder))
			{
				return deleted;
			}

			var candidates = Directory.EnumerateFiles(_Folder)
				.Where(path => DevicePictures.IsFileName(Path.GetFileName(path)) && !_Used.ContainsKey(Path.GetFileName(path))
				               && utcNow - File.GetLastWriteTimeUtc(path) > KeptFor)
				.ToDictionary(static path => Path.GetFileName(path), StringComparer.Ordinal);
			if (candidates.Count == 0)
			{
				return deleted;
			}

			// Every file of the folder that can name one, whatever it is: a name is unlike anything else, so the text is enough.
			// Listed twice: Windows can leave a file out while another program replaces it.
			foreach (var file in Files().Union(Files(), StringComparer.OrdinalIgnoreCase))
			{
				foreach (var name in DevicePictures.FileNamesIn(SafeRead.Text(file)))
				{
					candidates.Remove(name);
				}

				if (candidates.Count == 0)
				{
					return deleted;
				}
			}

			foreach (var (name, path) in candidates)
			{
				// It may have been sent or asked for while the files were read.
				if (!_Used.ContainsKey(name))
				{
					File.Delete(path);
					deleted.Add(name);
				}
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// A file that can't be read may name any of them. The next time is early enough.
		}

		return deleted;
	}
}
