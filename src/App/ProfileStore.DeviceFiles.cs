using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

// Shared device files: files in the profile folder with "fileKind": "devices" (library design, "Sharing devices between profiles").
internal sealed partial class ProfileStore
{
	private const string DeviceFileExtension = ".devices.json";

	private readonly Dictionary<string, int> _DeviceRevisions = new(StringComparer.OrdinalIgnoreCase);

	// Null until the first Refresh. By file name, the text as the store has read or written it last.
	private Dictionary<string, string>? _KnownDevices;

	/// <summary>Counts the starts of profiles, so that one that is started again is told from one that goes on. Null where nothing runs.</summary>
	public Func<int>? Starts { get; init; }

	// What the running profile's device file had when the profile was started, as far as the store has seen it.
	private (string Path, int Start, ImmutableSortedDictionary<string, DeviceDto>? Library)? _Started;

	public bool RunsWithOlderDevices(string profileId)
	{
		lock (_Gate)
		{
			NoteStart();
			if (_Started is not var (path, _, library) || Find(profileId) is not { } entry || !string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}

			// What the profile sets itself hides a change of the library, and that is no change for it then.
			var (own, now) = DevicesOf(path);
			return Text(library, own) != Text(now, own);
		}

		static string? Text(ImmutableSortedDictionary<string, DeviceDto>? library, ImmutableSortedDictionary<string, DeviceDto>? own) => library is null ? null
			: ProfileJson.Write(new DeviceFileDocument { FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = DeviceLibrary.Whole(library, own) });
	}

	/// <summary>Looks at the devices of a profile that was started since the last look. Under the gate.</summary>
	private void NoteStart()
	{
		var (entry, start) = (running(), Starts?.Invoke() ?? 0);
		if (entry is null)
		{
			_Started = null;
		}
		else if (_Started is not var (path, known, _) || known != start || !string.Equals(path, entry.Path, StringComparison.OrdinalIgnoreCase))
		{
			_Started = (entry.Path, start, DevicesOf(entry.Path).Library);
		}
	}

	/// <summary>What a profile has itself beside its device file, and the devices of that file. Null if there is none to read.</summary>
	private (ImmutableSortedDictionary<string, DeviceDto>? Own, ImmutableSortedDictionary<string, DeviceDto>? Library) DevicesOf(string profilePath)
	{
		try
		{
			return ProfileJson.Parse(SafeRead.Text(profilePath)) is { DeviceFile: { } name } document && LoadedProfile.IsPlainFileName(name)
				? (document.Devices, ReadDeviceFile(name).Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty)
				: (null, null);
		}
		catch (Exception exception) when (exception is ProfileException or IOException or UnauthorizedAccessException)
		{
			return (null, null);
		}
	}

	public ImmutableArray<string> DeviceFiles()
	{
		try
		{
			return [..ReadDeviceFiles().Keys.Order(StringComparer.OrdinalIgnoreCase)];
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return [];
		}
	}

	// Counted from the start of the app, as for profiles.
	public int DeviceFileRevision(string name)
	{
		lock (_Gate)
		{
			return _DeviceRevisions.GetValueOrDefault(name, 1);
		}
	}

	public int WriteDeviceFile(string name, string json)
	{
		var path = DeviceFilePath(name);
		try
		{
			lock (_Gate)
			{
				// Never over a profile, or over anything else that happens to be in the folder.
				var was = File.Exists(path) ? SafeRead.Text(path) : null;
				if (was is not null && !IsDeviceText(was))
				{
					throw NoDeviceFile(name);
				}

				if (was is not null && IsLibrary(name))
				{
					KeepLibrary(was, isLost: false);
					if (!IsReadableLibrary(was))
					{
						PutAside(path);
					}
				}

				catalog.EnsureFolder();
				SafeWrite.Replace(path, json);
				_KnownDevices?[Path.GetFileName(path)] = json;
				return _DeviceRevisions[name] = _DeviceRevisions.GetValueOrDefault(name, 1) + 1;
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable("deviceFile", exception);
		}
	}

	public string CreateDeviceFile(string name, string json)
	{
		try
		{
			catalog.EnsureFolder();
			var temporary = Path.Combine(catalog.Folder, $"{Guid.NewGuid():N}.new");
			File.WriteAllText(temporary, json);
			try
			{
				for (var number = 1;; number++)
				{
					var file = ProfileFileName.For(name, number, DeviceFileExtension);
					var path = Path.Combine(catalog.Folder, file);
					try
					{
						lock (_Gate)
						{
							// Moving refuses to replace a file, also one that appeared just now.
							File.Move(temporary, path);
							_KnownDevices?[file] = json;
						}

						return file;
					}
					catch (IOException) when (Path.Exists(path))
					{
						// Another file has this name. The next one gets a number.
					}
				}
			}
			catch
			{
				File.Delete(temporary);
				throw;
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable("deviceFile", exception);
		}
	}

	/// <summary>The names of the device files that are others than at the last look, gone ones too. Under the gate.</summary>
	private ImmutableArray<string> RefreshDeviceFiles()
	{
		var now = ReadDeviceFiles();
		if (_KnownDevices is not { } before)
		{
			_KnownDevices = now;
			return [];
		}

		var changed = ImmutableArray.CreateBuilder<string>();
		foreach (var name in now.Keys.Union(before.Keys, StringComparer.OrdinalIgnoreCase))
		{
			if (now.GetValueOrDefault(name) != before.GetValueOrDefault(name))
			{
				_DeviceRevisions[name] = _DeviceRevisions.GetValueOrDefault(name, 1) + 1;
				changed.Add(name);
				if (IsLibrary(name))
				{
					KeepLibrary(before.GetValueOrDefault(name), isLost: now.GetValueOrDefault(name) is not { } text || !IsReadableLibrary(text));
				}
			}
		}

		_KnownDevices = now;
		return changed.ToImmutable();
	}

	private Dictionary<string, string> ReadDeviceFiles()
	{
		var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		if (!Directory.Exists(catalog.Folder))
		{
			return files;
		}

		foreach (var path in Directory.EnumerateFiles(catalog.Folder, "*.json"))
		{
			try
			{
				var text = SafeRead.Text(path);
				if (IsDeviceText(text))
				{
					files[Path.GetFileName(path)] = text;
				}
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				// Being written just now, or held by a virus scanner. The next look has it, and until then it is what it was.
				if (_KnownDevices?.GetValueOrDefault(Path.GetFileName(path)) is { } before)
				{
					files[Path.GetFileName(path)] = before;
				}
			}
		}

		return files;
	}

	private static bool IsDeviceText(string text)
	{
		try
		{
			using var document = JsonDocument.Parse(text);
			return document.RootElement.ValueKind == JsonValueKind.Object
			       && document.RootElement.TryGetProperty("fileKind", out var kind) && kind.ValueKind == JsonValueKind.String
			       && kind.GetString() == DeviceFileDocument.DevicesFileKind;
		}
		catch (JsonException)
		{
			return false;
		}
	}

	/// <exception cref="ProfileException">The name is no plain name of a JSON file. It comes from the browser.</exception>
	private string DeviceFilePath(string name) =>
		LoadedProfile.IsPlainFileName(name) && name.EndsWith(".json", StringComparison.OrdinalIgnoreCase) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
			? Path.Combine(catalog.Folder, name)
			: throw NoDeviceFile(name);

	private static ProfileException NoDeviceFile(string name) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error,
		Code = "device-file.name",
		Path = "deviceFile",
		Message = $"'{name}' is no device file in the profile folder.",
	});

	/// <summary>
	/// The devices of the library that the profile's routes name, for a version of it: the library is not part of a version. And
	/// what tells later whether the library has changed since.
	/// </summary>
	private (ImmutableSortedDictionary<string, DeviceDto>? Used, string? Stamp) UsedDevices(string json)
	{
		try
		{
			var document = ProfileJson.Parse(json);
			if (document.DeviceFile is not { } name || !LoadedProfile.IsPlainFileName(name))
			{
				return (null, null);
			}

			// Called as they were in effect. What is only in the profile is in the version already.
			var library = ReadDeviceFile(name).Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty;
			var used = DeviceLibrary.Whole(library, document.Devices)
				.Where(device => DeviceLibrary.Follows(library, document.Devices, device.Key) && DeviceFileJoin.Uses(document, device.Key) > 0)
				.ToImmutableSortedDictionary(static device => device.Key, static device => new DeviceDto { Name = device.Value.Name, Identities = device.Value.Identities });
			return (used is { IsEmpty: false } ? used : null, DeviceLibrary.Stamp(document, library));
		}
		catch (Exception exception) when (exception is ProfileException or IOException or UnauthorizedAccessException)
		{
			// The version is kept without them.
			return (null, null);
		}
	}
}
