using System.Collections.Immutable;
using System.IO.Compression;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>What the profile's process does, for the program that it runs in.</summary>
internal enum ProgramRun
{
	Starting,

	/// <summary>The profile runs.</summary>
	Works,
	Ended,

	/// <summary>It ended before it could say anything.</summary>
	Broken,
}

// A program for each applied version of a profile, with the profile, its packages and the code of the user in it. It is built
// in the background after an Apply and used from the next start on. It also runs without the app.
internal sealed partial class CustomBuilds
{
	private readonly ProgramShelf _Shelf = new(Path.Combine(cache, "versions"));

	/// <summary>Apart from the other builds: somebody waits for those, and nobody for these.</summary>
	private readonly SemaphoreSlim _VersionSlot = new(1, 1);

	/// <summary>The program that runs a profile now. Guarded by the gate.</summary>
	private (string ProfileId, string Key)? _RunningProgram;

	/// <summary>Counts what is being built or waits for it. Guarded by the gate.</summary>
	private readonly Dictionary<string, int> _MakingPrograms = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>Stands for the last Apply of each profile. Guarded by the gate.</summary>
	private readonly Dictionary<string, object> _LastApplies = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>
	/// How long nothing may be applied before the program of the last version is made. It takes the PC a minute of hard work, and whoever
	/// tries something out applies many versions that are never started again.
	/// </summary>
	public TimeSpan ProgramDelay { get; init; } = TimeSpan.FromMinutes(1);

	/// <summary>How many programs stay for each profile.</summary>
	public Func<int> ProgramsToKeep { get; set; } = static () => HostSettings.Default.KeptPrograms;

	/// <summary>The versions that a profile has. Null if they can't be found out, and then nothing is deleted.</summary>
	public Func<string, IReadOnlySet<string>?>? VersionsOf { get; set; }

	/// <summary>Whether programs can be compiled ahead of time on this PC.</summary>
	public Func<CancellationToken, Task<bool>> HasNativeTools { get; init; } = new BuildTools(processes).HasNativeAsync;

	/// <summary>Takes a line for somebody who looks for the reason of something. Nothing has failed for the user.</summary>
	public Action<string> Say { get; init; } = Console.Error.WriteLine;

	/// <summary>Whether anything can be built on this PC.</summary>
	public Func<CancellationToken, Task<bool>> HasSdk { get; init; } = new BuildTools(processes).HasSdkAsync;

	/// <summary>The programs of a profile have changed. Gets its id. Raised on any thread.</summary>
	public event Action<string>? ProgramsChanged;

	/// <summary>Makes programs for what is applied there, and deletes them together with their versions.</summary>
	public void MakeProgramsFor(ProfileStore store)
	{
		ProgramsToKeep = () => store.Settings.Current.KeptPrograms;
		VersionsOf = profileId => store.Versions(profileId).Select(static version => version.Version).ToHashSet();
		store.VersionsGone += profileId => Task.Run(() => CleanUpPrograms(profileId));
		store.Applied += (profileId, version, json) =>
		{
			// Most profiles have no code, and this is asked with each Apply.
			if (NamesCustomTypes(json))
			{
				_ = Task.Run(() =>
				{
					try
					{
						Applied(store.ReadState(json), version);
					}
					catch (ProfileException exception)
					{
						Console.Error.WriteLine($"No program for a version of {profileId}: {exception.Message}");
					}
				});
			}
		};
	}

	/// <summary>
	/// A version of a profile was applied. If it has custom code, it gets its own program, in the background and not at once: of several in
	/// a row only the last one does.
	/// </summary>
	/// <param name="profile">What it says.</param>
	/// <param name="version">Its name.</param>
	public void Applied(LoadedProfile profile, string version)
	{
		var apply = new object();
		lock (_Gate)
		{
			_LastApplies[profile.Document.Id] = apply;
		}

		if (CustomCodeNeed.UsesCustomTypes(profile))
		{
			_ = Task.Run(async () =>
			{
				try
				{
					await Task.Delay(ProgramDelay, _Over.Token).ConfigureAwait(false);
					if (IsLast())
					{
						await MakeProgramAsync(profile, version, isAsked: false, _Over.Token, IsLast).ConfigureAwait(false);
					}
				}
				catch (OperationCanceledException)
				{
					// The app ends, or another version was applied. The next Apply makes one.
				}
				catch (Exception exception)
				{
					// The profile runs without it too.
					Console.Error.WriteLine($"No program for the version of {profile.Name}: {exception.Message}");
				}
			});
		}

		bool IsLast()
		{
			lock (_Gate)
			{
				return ReferenceEquals(_LastApplies.GetValueOrDefault(profile.Document.Id), apply);
			}
		}
	}

	/// <summary>Makes the program for a version, or finds it.</summary>
	/// <param name="profile">What the version says.</param>
	/// <param name="version">Its name.</param>
	/// <param name="isAsked">The user wants it. Then it stays, and it is also made for a profile without custom code.</param>
	/// <param name="cancellation">Ends the waiting and the build.</param>
	/// <param name="isWanted">Asked once more when it is its turn. Null if it is wanted in any case.</param>
	/// <exception cref="ProfileException">It can't be made.</exception>
	/// <exception cref="OperationCanceledException">Nobody wants it anymore.</exception>
	public async Task<ShelvedProgram> MakeProgramAsync(LoadedProfile profile, string version, bool isAsked, CancellationToken cancellation, Func<bool>? isWanted = null)
	{
		var profileId = profile.Document.Id;
		Count(1);
		ProgramsChanged?.Invoke(profileId);
		try
		{
			var ready = CustomCodeNeed.UsesCustomTypes(profile) ? await ReadyAsync(profile, cancellation, isHost: true).ConfigureAwait(false) : null;
			ImmutableArray<PackageDto> packages = ready?.Build.Packages ?? [];
			var text = WholeText(profile, packages);
			var key = project.VersionKey(packages, text);
			await _VersionSlot.WaitAsync(cancellation).ConfigureAwait(false);
			try
			{
				if (_Shelf.Find(profileId, key) is { About.IsBroken: false } known)
				{
					ProgramShelf.TakeSounds(known, ProfileSounds.FilesOf(profile));
					_Shelf.Change(profileId, key, about => about with { Versions = [..about.Versions.Union([version])], IsAsked = about.IsAsked || isAsked });
					return _Shelf.Find(profileId, key) ?? known;
				}

				if (isWanted?.Invoke() == false)
				{
					throw new OperationCanceledException("Another version was applied in the meantime.");
				}

				var isNative = await HasNativeTools(cancellation).ConfigureAwait(false);
				if (ready is null && !isNative)
				{
					// In the app itself it would run just the same.
					throw Refused("program.tools", processes.FindDotnet() is null
						? "This needs the .NET 11 SDK and the C++ build tools."
						: OperatingSystem.IsWindows()
							? "This needs the C++ build tools. Add “Desktop development with C++” in the Visual Studio Installer."
							: "This needs clang or gcc.");
				}

				files.EnsureFolders();
				var made = await BuildVersionAsync(isNative).ConfigureAwait(false);
				if (made.Program is null && isNative && ready is not null)
				{
					// Not every package can be compiled ahead of time.
					Say($"{profile.Name} gets no native program: {made.Errors.FirstOrDefault()}");
					made = await BuildVersionAsync(false).ConfigureAwait(false);
				}

				var program = made.Program ?? throw Refused(CustomBuildReport.FailedCode, $"The program can’t be built. {made.Errors.FirstOrDefault()}");
				CleanUpPrograms(profileId);
				return program;
			}
			finally
			{
				_VersionSlot.Release();
			}

			async Task<(ShelvedProgram? Program, ImmutableArray<CustomBuildError> Errors)> BuildVersionAsync(bool isNative)
			{
				ShelvedProgram? program = null;
				var result = await TryBuildAsync(() => _Builder.BuildVersionAsync(packages, text, isNative, async folder =>
				{
					if (ready is not null)
					{
						// Only a program that can load the code is of any use.
						await AskForKindsAsync(new(Path.Combine(folder, HostProject.VersionProgramFile)), cancellation).ConfigureAwait(false);
					}

					program = _Shelf.Add(profileId, key, new()
					{
						Versions = [version], BuiltAt = DateTimeOffset.UtcNow, IsNative = isNative, IsAsked = isAsked, Packages = packages,
					}, folder, packages.Select(SourceFile).Where(File.Exists), ProfileSounds.FilesOf(profile));
				}, cancellation)).ConfigureAwait(false);
				cancellation.ThrowIfCancellationRequested();
				return (program, result.Errors);
			}
		}
		finally
		{
			Count(-1);
			ProgramsChanged?.Invoke(profileId);
		}

		void Count(int change)
		{
			lock (_Gate)
			{
				_MakingPrograms[profileId] = _MakingPrograms.GetValueOrDefault(profileId) + change;
			}
		}
	}

	/// <summary>
	/// The profile as one text, with its devices and the versions that it runs with. What only the editor and the app need
	/// isn't in it: when a profile starts can change without a new version.
	/// </summary>
	private static string WholeText(LoadedProfile profile, ImmutableArray<PackageDto> packages) => ProfileJson.Write(profile.Document with
	{
		Devices = profile.Devices, DeviceFile = null, Ui = null, Activation = null, Packages = packages.IsEmpty ? null : packages,
	});

	/// <summary>The program with exactly this profile in it, if it was made.</summary>
	private ShelvedProgram? ProgramFor(LoadedProfile profile, ImmutableArray<PackageDto> packages)
	{
		if (_Shelf.Find(profile.Document.Id, project.VersionKey(packages, WholeText(profile, packages))) is not { About.IsBroken: false } program || !File.Exists(program.Path))
		{
			return null;
		}

		// A sound that was missing when it was made can be there now, and that is no change of the profile.
		ProgramShelf.TakeSounds(program, ProfileSounds.FilesOf(profile));
		return program;
	}

	void IProfileHosts.NoteRun(string profileId, ProfileHost host, ProgramRun what)
	{
		if (host.VersionKey is not { } key)
		{
			return;
		}

		lock (_Gate)
		{
			_RunningProgram = what is ProgramRun.Starting or ProgramRun.Works ? (profileId, key) : null;
		}

		try
		{
			switch (what)
			{
				case ProgramRun.Works:
					_Shelf.Change(profileId, key, static about => about with { WorkedAt = DateTimeOffset.UtcNow });
					break;
				case ProgramRun.Broken:
					_Shelf.Change(profileId, key, static about => about with { IsBroken = true });
					break;
				default:
					return;
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			Console.Error.WriteLine($"Can't note how the program of a profile did: {exception.Message}");
		}

		ProgramsChanged?.Invoke(profileId);
	}

	// ---- What there is ----------------------------------------------------------------------------

	public ImmutableArray<ShelvedProgram> Programs(string profileId) => _Shelf.List(profileId);

	public bool IsMakingProgram(string profileId)
	{
		lock (_Gate)
		{
			return _MakingPrograms.GetValueOrDefault(profileId) > 0;
		}
	}

	public bool IsRunningIn(string profileId, string key)
	{
		lock (_Gate)
		{
			return _RunningProgram is { } running && running.Key == key && string.Equals(running.ProfileId, profileId, StringComparison.OrdinalIgnoreCase);
		}
	}

	/// <returns>False if it is in use.</returns>
	public bool RemoveProgram(string profileId, string key)
	{
		if (IsRunningIn(profileId, key) || !_Shelf.Remove(profileId, key))
		{
			return false;
		}

		ProgramsChanged?.Invoke(profileId);
		return true;
	}

	/// <summary>Deletes the programs that are beyond the limit or whose versions are gone.</summary>
	public void CleanUpPrograms(string profileId)
	{
		try
		{
			if (VersionsOf?.Invoke(profileId) is { } versions)
			{
				string? running;
				lock (_Gate)
				{
					running = _RunningProgram?.Key;
				}

				_Shelf.CleanUp(profileId, versions, ProgramsToKeep(), running);
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProfileException)
		{
			Console.Error.WriteLine($"Old programs stay: {exception.Message}");
		}
	}

	// ---- Copies of the source ---------------------------------------------------------------------

	/// <summary>The source that a package was made of here. It doesn't exist for the packages of others.</summary>
	private string SourceFile(PackageDto package) => Path.Combine(cache, "sources", $"{package.Id.ToLowerInvariant()}.{package.Version.ToLowerInvariant()}.zip");

	/// <summary>
	/// Keeps the source of a package while it is still the one that the package was made of. The programs of the versions get a
	/// copy, so that the code of an old version isn't lost with the next edit.
	/// </summary>
	/// <param name="package">What was packed.</param>
	/// <param name="folder">The names in the copy are relative to it.</param>
	/// <param name="sources">The files. Those outside of the folder go into one of their own.</param>
	private void KeepSource(PackageDto package, string folder, IEnumerable<string> sources)
	{
		var target = SourceFile(package);
		var temporary = $"{target}.new-{Guid.NewGuid():N}";
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(target)!);
			using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
			{
				foreach (var (index, file) in sources.Index())
				{
					var name = Path.GetRelativePath(folder, file).Replace('\\', '/');
					zip.CreateEntryFromFile(file, name.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(name) ? $"other folders/{index} {Path.GetFileName(file)}" : name);
				}
			}

			File.Move(temporary, target, overwrite: true);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// The package is good without it.
			Console.Error.WriteLine($"No copy of the source of {package.Id} {package.Version}: {exception.Message}");
		}
	}
}
