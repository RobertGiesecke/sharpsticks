using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SharpSticks.Profiles;

namespace SharpSticks.App;

// Extensions that are a single .cs file. The file stays where it is, and each time it is packed it gets a new version.
internal sealed partial class CustomBuilds
{
	private const string ScriptExtension = ".cs";

	/// <summary>In front of the number that goes up.</summary>
	private const string ScriptVersion = "1.0.";

	public PackedScript? ScriptOf(string id) => _File.Read().Script(id) is not { } script ? null : new()
	{
		Path = script.Path,
		State = ContentOf(script.Path) is not { } content ? ScriptState.Missing : content == script.Content ? ScriptState.Same : ScriptState.Changed,
	};

	public string? WhyNotScript(string id, string path)
	{
		// A path to another PC would send the user's name there.
		if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)
		    || !path.EndsWith(ScriptExtension, StringComparison.OrdinalIgnoreCase))
		{
			return "Choose a .cs file on this PC.";
		}

		if (!File.Exists(path))
		{
			return $"There is no file {path}.";
		}

		// The same script again, or one that was moved.
		return _File.Read().Script(id) is { } known && (IsSamePath(known.Path, path) || !File.Exists(known.Path)) ? null : custom.WhyNot(id);
	}

	public async Task<string> PackScriptAsync(string id, string? path, CancellationToken cancellation)
	{
		path = Path.GetFullPath(path ?? _File.Read().Script(id)?.Path ?? throw Refused("extension.unknown", $"{id} wasn’t made from a script."));
		if (WhyNotScript(id, path) is { } reason)
		{
			throw Refused("package.script", reason);
		}

		await _BuildSlot.WaitAsync(cancellation).ConfigureAwait(false);
		try
		{
			var known = _File.Read().Script(id);
			var content = ContentOf(path) ?? throw Refused("package.script", $"The file {path} can’t be read.");
			if (known is not null && known.Content == content && files.HasRelease(id, known.Version))
			{
				if (!IsSamePath(known.Path, path))
				{
					_File.Update(all => all.WithScript(id, known with { Path = path }));
				}

				return known.Version;
			}

			// NuGet never looks again at a version that it has seen.
			var number = Math.Max(files.HighestPatch(id, ScriptVersion), known is null ? 0 : PackageFiles.PatchOf(known.Version, ScriptVersion)) + 1;
			var version = ScriptVersion + number.ToString(CultureInfo.InvariantCulture);
			var isTaken = false;
			var result = await TryBuildAsync(() => _Builder.PackScriptAsync(path, id, version, folder =>
			{
				if (ContentOf(path) == content)
				{
					files.Add(folder, isDebug: false);
					KeepSource(new() { Id = id, Version = version }, Path.GetDirectoryName(path)!, SourceReferences.OfScript(path, File.ReadAllText(path)).Prepend(path));
					isTaken = true;
				}
			}, cancellation)).ConfigureAwait(false);
			cancellation.ThrowIfCancellationRequested();
			if (!isTaken)
			{
				throw result.Errors switch
				{
					[] => Refused("package.script", "The script was changed while it was packed. Try again."),
					// It has statements outside of any class.
					var errors when errors.Any(static error => error.Code == "CS8805") =>
						Refused("package.script", "This script has a main program. Only a script with nothing but classes can be an extension."),
					var errors => Refused("package.script", $"The script can’t be packed. {errors[0]}"),
				};
			}

			_File.Update(all => all.WithScript(id, new() { Path = path, Version = version, Content = content }));
			// The user was asked before it was built, and building it runs code already.
			_Agreed.Add([new() { Id = id, Version = version }]);
			return version;
		}
		finally
		{
			_BuildSlot.Release();
		}
	}

	// ---- Changed scripts and packages ---------------------------------------------------------------

	public event Action? PackageFilesChanged;

	/// <summary>By path. Guarded by the gate.</summary>
	private readonly Dictionary<string, FileSystemWatcher> _ScriptFiles = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>The folders with packages, by path. Guarded by the gate.</summary>
	private readonly Dictionary<string, FileSystemWatcher> _PackageFolders = new(StringComparer.OrdinalIgnoreCase);

	private Timer? _FilesLater;

	/// <summary>
	/// Watches the folders with packages, as long as the other files are watched. A file that is being copied changes until it is
	/// whole, so the last word comes after that. Not under the gate.
	/// </summary>
	private void WatchPackages()
	{
		string[] folders = [..files.FoundOthers.Prepend(files.Folder).Distinct(StringComparer.OrdinalIgnoreCase)];
		List<FileSystemWatcher> gone = [];
		lock (_Gate)
		{
			if (_Files is null)
			{
				return;
			}

			foreach (var folder in _PackageFolders.Keys.Except(folders, StringComparer.OrdinalIgnoreCase).ToArray())
			{
				_PackageFolders.Remove(folder, out var watcher);
				gone.Add(watcher!);
			}

			foreach (var folder in folders.Where(folder => !_PackageFolders.ContainsKey(folder)))
			{
				try
				{
					var watcher = new FileSystemWatcher(folder, "*.nupkg") { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
					watcher.Changed += (_, _) => TellFilesSoon();
					watcher.Created += (_, _) => TellFilesSoon();
					watcher.Deleted += (_, _) => TellFilesSoon();
					watcher.Renamed += (_, _) => TellFilesSoon();
					watcher.Error += (_, _) =>
					{
						// The folder is gone, or too much has happened at once. The next look watches it anew.
						lock (_Gate)
						{
							if (_PackageFolders.GetValueOrDefault(folder) == watcher)
							{
								_PackageFolders.Remove(folder);
							}
						}

						watcher.Dispose();
						TellFilesSoon();
					};
					watcher.EnableRaisingEvents = true;
					_PackageFolders.Add(folder, watcher);
				}
				catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
				{
					// It isn't there yet.
				}
			}
		}

		gone.ForEach(static watcher => watcher.Dispose());
	}

	private void TellFilesSoon()
	{
		lock (_Gate)
		{
			if (_Files is not null)
			{
				_FilesLater ??= new(_ => PackageFilesChanged?.Invoke());
				_FilesLater.Change(_ChangeDelay, Timeout.InfiniteTimeSpan);
			}
		}
	}

	/// <summary>Watches the scripts that are in the record now, as long as the other files are watched. Not under the gate.</summary>
	private void WatchScripts()
	{
		string[] paths;
		try
		{
			paths = [.._File.Read().Scripts.Values.Select(static script => script.Path).Distinct(StringComparer.OrdinalIgnoreCase)];
		}
		catch (ProfileException)
		{
			// Whoever asks for the list hears why.
			return;
		}

		List<FileSystemWatcher> gone = [];
		lock (_Gate)
		{
			if (_Files is null)
			{
				return;
			}

			foreach (var path in _ScriptFiles.Keys.Except(paths, StringComparer.OrdinalIgnoreCase).ToArray())
			{
				_ScriptFiles.Remove(path, out var watcher);
				gone.Add(watcher!);
			}

			foreach (var path in paths.Where(path => !_ScriptFiles.ContainsKey(path)))
			{
				try
				{
					var watcher = new FileSystemWatcher(Path.GetDirectoryName(path)!, Path.GetFileName(path)) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
					watcher.Changed += (_, _) => TellFilesSoon();
					watcher.Created += (_, _) => TellFilesSoon();
					watcher.Deleted += (_, _) => TellFilesSoon();
					watcher.Renamed += (_, _) => TellFilesSoon();
					watcher.EnableRaisingEvents = true;
					_ScriptFiles.Add(path, watcher);
				}
				catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
				{
					// Its folder is gone. The list still says so when it is loaded.
				}
			}
		}

		gone.ForEach(static watcher => watcher.Dispose());
	}

	/// <summary>Under the gate.</summary>
	/// <returns>What has to be disposed of afterwards, not under the gate.</returns>
	private IDisposable[] EndWatchingScripts()
	{
		_FilesLater?.Dispose();
		_FilesLater = null;
		IDisposable[] watchers = [.._ScriptFiles.Values, .._PackageFolders.Values];
		_ScriptFiles.Clear();
		_PackageFolders.Clear();
		return watchers;
	}

	private static bool IsSamePath(string one, string other) =>
		string.Equals(Path.GetFullPath(one), Path.GetFullPath(other), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

	/// <summary>
	/// Stands for the text of a script and of the files and projects that it names. Null if one can't be read. Only the
	/// script itself is watched, so a change in the others is seen the next time somebody asks.
	/// </summary>
	private static string? ContentOf(string path)
	{
		try
		{
			var own = Read(path);
			var others = SourceReferences.OfScript(path, Encoding.UTF8.GetString(own));
			return others.Count == 0
				? Convert.ToHexStringLower(SHA256.HashData(own))
				: Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',
					others.Prepend(path).Select(static file => $"{Path.GetFileName(file)} {Convert.ToHexStringLower(SHA256.HashData(Read(file)))}")))));

			static byte[] Read(string file)
			{
				// An editor may be writing it right now.
				using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				using var content = new MemoryStream();
				stream.CopyTo(content);
				return content.ToArray();
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}
}
