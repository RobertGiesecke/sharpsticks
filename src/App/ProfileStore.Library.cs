using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

// Which of the device files is the library of this PC. A folder from before the library has one with a name of its own.
internal sealed partial class ProfileStore
{
	/// <summary>What <see cref="LibraryFile"/> has said last, for when the folder can't be read just now.</summary>
	private string? _LastLibrary;

	private string LibraryNamePath => Path.Combine(catalog.Folder, "versions", "library.json");

	public string LibraryFile()
	{
		try
		{
			lock (_Gate)
			{
				return _LastLibrary = FindLibrary();
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// Never the usual name instead: a second library would be made with it.
			return _LastLibrary ?? throw Unreadable("deviceFile", exception);
		}
	}

	/// <summary>
	/// The one that it was, as long as that is there or a profile needs it. Otherwise the one that most profiles follow, each of their
	/// branches counted, and if that is equal, the one with more in it. A file that can't be read counts as there. Under the gate.
	/// </summary>
	private string FindLibrary()
	{
		var (known, joined) = ReadLibraryName();
		if (known is not null && IsThere(known))
		{
			return known;
		}

		var files = ReadDeviceFiles();
		if (known is not null && files.ContainsKey(known))
		{
			return known;
		}

		var followers = Followers(files, out var isCertain);
		if (known is not null && followers.ContainsKey(known))
		{
			return known;
		}

		// One that was joined is only there for the versions, unless somebody has named it again.
		var found = files.Keys.Where(name => !joined.Contains(name, StringComparer.OrdinalIgnoreCase) || followers.ContainsKey(name)).OrderByDescending(name => followers.GetValueOrDefault(name)).ThenByDescending(name => SizeOf(files[name]))
			.ThenByDescending(IsUsualName).ThenBy(static name => name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
		if (found is null)
		{
			// Only profiles that wait for theirs. If one is made, it is that.
			return followers.Keys.OrderByDescending(name => followers[name]).ThenByDescending(IsUsualName).ThenBy(static name => name, StringComparer.OrdinalIgnoreCase)
				.FirstOrDefault() ?? DeviceLibrary.FileName;
		}

		// Something that can't be read right now may say otherwise a moment later.
		if (isCertain && files.Values.All(IsReadableLibrary) && followers.Keys.All(files.ContainsKey))
		{
			KeepLibraryName(found, joined);
		}

		return found;

		static bool IsUsualName(string name) => string.Equals(name, DeviceLibrary.FileName, StringComparison.OrdinalIgnoreCase);
		int SizeOf(string text) => catalog.Texts.FactsOf(text).Size;
	}

	/// <summary>Whether a device file is there, without a look at the others. False if that isn't certain.</summary>
	private bool IsThere(string name)
	{
		try
		{
			var path = Path.Combine(catalog.Folder, name);
			return File.Exists(path) && IsDeviceFile(path, catalog.Texts.Read(path));
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return false;
		}
	}

	/// <summary>How many branches of all profiles follow each device file, as the user sees them: with changes that aren't applied yet. Under the gate.</summary>
	/// <param name="files">Those that there are. A name of any other file in the folder, such as a profile's, doesn't count: nothing may be written there.</param>
	/// <param name="isCertain">False if there is something that can't be read.</param>
	private Dictionary<string, int> Followers(Dictionary<string, string> files, out bool isCertain)
	{
		var followers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		var profiles = catalog.Read();
		// A device file that can't be read is among them too.
		isCertain = profiles.All(static entry => entry.IsReadable || IsNamedAsDeviceFile(entry.Path));
		foreach (var profileId in profiles.Where(static entry => entry.IsReadable).Select(static entry => entry.Id).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
		{
			try
			{
				foreach (var branch in ReadBranches(profileId).Branches)
				{
					var file = ReadDraft(profileId, branch.Id) is { } draft ? FileIn(draft, isDraft: true) : ReadBranch(profileId, branch.Id) is { } text ? FileIn(text, isDraft: false) : null;
					if (file is not null && (files.ContainsKey(file) || CanBeMade(file)))
					{
						followers[file] = followers.GetValueOrDefault(file) + 1;
					}
				}
			}
			catch (Exception exception) when (exception is ProfileException or JsonException or IOException or UnauthorizedAccessException)
			{
				isCertain = false;
			}
		}

		return followers;

		bool CanBeMade(string name) => LoadedProfile.IsPlainFileName(name) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
			&& name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !Path.Exists(Path.Combine(catalog.Folder, name));

		static string? FileIn(string json, bool isDraft)
		{
			using var document = JsonDocument.Parse(json);
			var profile = document.RootElement;
			return (!isDraft || profile.ValueKind == JsonValueKind.Object && profile.TryGetProperty("document", out profile)) && profile.ValueKind == JsonValueKind.Object
			       && profile.TryGetProperty("deviceFile", out var file) && file.ValueKind == JsonValueKind.String
				? file.GetString()
				: null;
		}
	}

	public ImmutableArray<string> JoinedLibraries()
	{
		try
		{
			lock (_Gate)
			{
				return ReadLibraryName().Joined;
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable("deviceFile", exception);
		}
	}

	public void SetLibrary(string file, ImmutableArray<string> joined)
	{
		try
		{
			lock (_Gate)
			{
				WriteLibraryName(file, joined);
				_LastLibrary = file;
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable("deviceFile", exception);
		}
	}

	private (string? File, ImmutableArray<string> Joined) ReadLibraryName()
	{
		try
		{
			if (SafeRead.TextOrNull(LibraryNamePath) is not { } text)
			{
				return (null, []);
			}

			using var document = JsonDocument.Parse(text);
			var root = document.RootElement;
			return root.ValueKind != JsonValueKind.Object ? (null, [])
				: (root.TryGetProperty("file", out var file) ? NameIn(file) : null,
					root.TryGetProperty("joined", out var joined) && joined.ValueKind == JsonValueKind.Array ? [..joined.EnumerateArray().Select(NameIn).OfType<string>()] : []);
		}
		catch (JsonException)
		{
			return (null, []);
		}

		static string? NameIn(JsonElement element) =>
			element.ValueKind == JsonValueKind.String && element.GetString() is { } name && LoadedProfile.IsPlainFileName(name) ? name : null;
	}

	private void KeepLibraryName(string name, ImmutableArray<string> joined)
	{
		try
		{
			WriteLibraryName(name, joined);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// The next look finds the same.
		}
	}

	private void WriteLibraryName(string name, ImmutableArray<string> joined)
	{
		joined = [..joined.Where(other => !string.Equals(other, name, StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)];
		Directory.CreateDirectory(Path.GetDirectoryName(LibraryNamePath)!);
		SafeWrite.Replace(LibraryNamePath, $$"""{ "file": {{Text(name)}}{{(joined.IsEmpty ? null : $", \"joined\": [ {string.Join(", ", joined.Select(Text))} ]")}} }""" + "\n");

		static string Text(string name) => JsonSerializer.Serialize(name, HostSettingsJsonContext.Default.String);
	}
}
