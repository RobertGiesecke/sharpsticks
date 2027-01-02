using System.Collections.Immutable;
using System.Text.RegularExpressions;
using SharpSticks.Profiles;

namespace SharpSticks.App;

// The packages that the app makes of the user's code, and the list of those that all profiles get.
internal sealed partial class CustomBuilds : IExtensionPackages
{
	/// <summary>A debug version that is younger may be named by something that isn't stored yet.</summary>
	private static readonly TimeSpan _KeepAtLeast = TimeSpan.FromDays(1);

	private readonly ExtensionFile _File = new(Path.GetFullPath(Path.Combine(customRoot, "..", ExtensionFile.Name)));

	/// <summary>By folder. Guarded by the gate.</summary>
	private readonly Dictionary<string, Source> _Sources = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>The code of one package. Guarded by the gate.</summary>
	private sealed class Source(CodeSolution solution)
	{
		public CodeSolution Solution { get; set; } = solution;
		public CustomBuildStatus Status { get; set; } = CustomBuildStatus.None;
		public ImmutableArray<CustomBuildError> Errors { get; set; } = [];

		/// <summary>The code that <see cref="Status"/> is about.</summary>
		public string? Content { get; set; }

		public bool IsCodeError { get; set; }

		/// <summary>The newest debug version, which can be of older code.</summary>
		public string? Version { get; set; }

		public Task? Running { get; set; }

		/// <summary>What <see cref="_Ends"/> was when a build of it last ended.</summary>
		public int End { get; set; }

		public SourceState State => new(Status, Errors, Version, Running, End);
	}

	private sealed record SourceState(CustomBuildStatus Status, ImmutableArray<CustomBuildError> Errors, string? Version, Task? Running, int End);

	IExtensionPackages ICustomBuilds.Packages => this;

	public ImmutableArray<PackageDto> Global => _File.Read().Global;

	public void ChangeGlobal(Func<ImmutableArray<PackageDto>, ImmutableArray<PackageDto>> change)
	{
		_File.Update(record => record with { Global = change(record.Global) });
		NotifySoon();
	}

	public ImmutableArray<PackageDto>? GlobalsOf(string json)
	{
		try
		{
			ImmutableArray<PackageDto> used =
			[
				..EntriesOf(ProfileJson.Parse(json), _File.Read()).Where(static entry => entry.IsGlobal)
					.Select(static entry => new PackageDto { Id = entry.Package.Id, Version = (entry.Restored ?? entry.Package).Version, Global = true })
					.Where(static package => package.Version != PackageDto.NothingBuilt),
			];
			// That there are none is worth a record too, where it matters: without one, all of them have to be kept.
			return used.IsEmpty && !NamesCustomTypes(json) ? null : used;
		}
		catch (ProfileException)
		{
			return null;
		}
	}

	/// <summary>
	/// When the newest version of a profile was kept that uses custom types, but has no record of the packages for all
	/// profiles (<see cref="GlobalsOf"/>). It can need any debug version that was there then. Null if there is no such one.
	/// </summary>
	/// <remarks>Without this, the debug versions of packages that all profiles have or had are never deleted.</remarks>
	public Func<DateTimeOffset?>? NewestWithoutRecord { get; set; }

	/// <summary>Whether the text of a profile has anything written in C#.</summary>
	internal static bool NamesCustomTypes(string json) => CustomKind().IsMatch(json);

	[GeneratedRegex(@"""kind""\s*:\s*""custom""")]
	private static partial Regex CustomKind();

	public ImmutableArray<LocalPackage> Local()
	{
		// The user can have added a folder since the last time.
		WatchPackages();
		return files.All();
	}

	private readonly PackageOffers _Offers = new();

	public ImmutableArray<CustomSchema>? OffersOf(string id, string version) => (files.PathOf(id, version) ?? files.CachedPathOf(id, version)) is { } path ? _Offers.Of(path, id) : null;

	public PackageAbout? AboutOf(string id, string version) => files.AboutOf(id, version);
	public bool IsFromFeed(string id, string version) => files.IsFromFeed(id, version);
	public string Library => project.LibraryVersion;

	public bool IsNewer(string version, string than) => PackageVersion.Comparer.Compare(version, than) > 0;
	public bool IsDebug(string version) => PackageVersion.NumberOf(version) is not null;

	public bool IsAllowed(string id, string version) => files.HasDebug(id, version) || _Agreed.Missing([new() { Id = id, Version = version }]).IsEmpty;

	public PackageDto ReadFile(string path, string? name = null) => PackageFiles.ReadFile(path, name);

	public LocalPackage AddFile(string path, string? name = null) => files.AddFile(path, name);

	ExtensionSource? IExtensionPackages.Source(string id)
	{
		if (SolutionOf(custom.Solutions(), id) is not { } solution)
		{
			return null;
		}

		var record = _File.Read().Source(solution.Id);
		lock (_Gate)
		{
			var source = _Sources.GetValueOrDefault(solution.Folder);
			return new()
			{
				Id = solution.Id,
				ProjectVersion = PackageVersion.Release(solution.Version),
				Newest = record.Version is { } version && files.HasDebug(solution.Id, version) ? version : null,
				Status = solution.IsTrusted ? source?.Status ?? CustomBuildStatus.None : null,
				Errors = source?.Errors ?? [],
			};
		}
	}

	/// <summary>Compares the code with what was packed, and starts a build if it is other code.</summary>
	/// <param name="solution">One that may run.</param>
	/// <param name="retry">Also after a failure that wasn't the code's.</param>
	/// <param name="starts">Asked under the gate. With false, this only says what is known, if anything is. Null for true.</param>
	/// <exception cref="ProfileException">The code can't be read.</exception>
	private SourceState UpdateSource(CodeSolution solution, bool retry, Func<bool>? starts = null)
	{
		lock (_Gate)
		{
			if (starts?.Invoke() == false && _Sources.TryGetValue(solution.Folder, out var known) && known.Status != CustomBuildStatus.None)
			{
				return known.State;
			}
		}

		// After an update of the app, its packages are asked for in the version of this app.
		custom.KeepVersions(solution.Folder);
		var content = project.SourceHash(solution);
		var record = _File.Read().Source(solution.Id);
		lock (_Gate)
		{
			if (!_Sources.TryGetValue(solution.Folder, out var source))
			{
				_Sources.Add(solution.Folder, source = new(solution));
			}

			// Reading the files takes a while, and the page may be gone since then.
			if (source.Status != CustomBuildStatus.None && starts?.Invoke() == false)
			{
				return source.State;
			}

			source.Solution = solution;
			if (source.Running is not null
			    || source.Status == CustomBuildStatus.Failed && source.Content == content && (source.IsCodeError || !retry))
			{
				// The one that runs compares the code itself when it is done.
				return source.State;
			}

			source.Version = record.Version is { } version && files.HasDebug(solution.Id, version) ? version : null;
			(source.Content, source.Errors) = (content, []);
			if (source.Version is not null && record.Content == content)
			{
				source.Status = CustomBuildStatus.Ok;
				return source.State;
			}

			if (_Over.IsCancellationRequested)
			{
				(source.Status, source.Errors, source.IsCodeError) = (CustomBuildStatus.Failed, [_Ended], false);
				return source.State;
			}

			source.Status = CustomBuildStatus.Building;
			source.Running = Task.Run(() => RunAsync(source));
			NotifySoon();
			return source.State;
		}
	}

	private async Task RunAsync(Source source)
	{
		await _BuildSlot.WaitAsync().ConfigureAwait(false);
		try
		{
			for (var isDone = false; !isDone;)
			{
				CodeSolution solution;
				lock (_Gate)
				{
					solution = source.Solution;
				}

				string? content = null;
				string? version = null;
				var result = await TryBuildAsync(async () =>
				{
					// It can have waited for another build.
					_Over.Token.ThrowIfCancellationRequested();
					content = project.SourceHash(solution);
					var build = await _Builder.BuildSourceAsync(solution, _Over.Token).ConfigureAwait(false);
					if (!build.Errors.IsEmpty || HasOtherContent(solution, content))
					{
						return build;
					}

					(version, var pack) = await PackDebugAsync(solution, content, build.Output!).ConfigureAwait(false);
					return pack;
				}).ConfigureAwait(false);
				if (content is not null && !_Over.IsCancellationRequested && HasOtherContent(solution, content))
				{
					// Saved again while it was built.
					continue;
				}

				isDone = true;
				lock (_Gate)
				{
					source.Running = null;
					source.Content = content;
					source.IsCodeError = IsCodeError(result);
					source.Errors = result.Errors;
					source.Status = version is null ? CustomBuildStatus.Failed : CustomBuildStatus.Ok;
					source.Version = version ?? source.Version;
					source.End = ++_Ends;
				}
			}

			CleanUp();
		}
		finally
		{
			_BuildSlot.Release();
		}

		Notify();
	}

	private bool HasOtherContent(CodeSolution solution, string content)
	{
		try
		{
			return project.SourceHash(solution) != content;
		}
		catch (ProfileException)
		{
			return false;
		}
	}

	/// <summary>Makes the next debug version, unless the build has made the same as the last time.</summary>
	/// <returns>The version for this code. Null if there is none, and the errors say why.</returns>
	private async Task<(string? Version, HostBuildResult Result)> PackDebugAsync(CodeSolution solution, string content, string output)
	{
		var record = _File.Read().Source(solution.Id);
		if (record.Version is { } same && record.Output == output && files.HasDebug(solution.Id, same))
		{
			// Such as after a change of a comment.
			_File.Update(all => all.With(solution.Id, all.Source(solution.Id) with { Content = content }));
			return (same, new());
		}

		// Stored first: whatever goes wrong afterwards, nobody gets this number again.
		var highest = files.HighestNumber(solution.Id);
		var number = _File.Update(all => all.With(solution.Id, all.Source(solution.Id) with { LastNumber = Math.Max(all.Source(solution.Id).LastNumber, highest) + 1 }))
			.Source(solution.Id).LastNumber;
		var version = PackageVersion.Debug(solution.Version, number);
		var isTaken = false;
		var result = await _Builder.PackSourceAsync(solution, version, isDebug: true, folder =>
		{
			if (!HasOtherContent(solution, content))
			{
				files.Add(folder, isDebug: true);
				KeepSource(new() { Id = solution.Id, Version = version }, solution.Folder, HostProject.AllSources(solution.Folder));
				isTaken = true;
			}
		}, _Over.Token).ConfigureAwait(false);
		if (!isTaken)
		{
			return (null, result.Errors.IsEmpty ? new() { Errors = [new() { Code = CustomBuildReport.FailedCode, Message = "The code was changed while it was packed." }] } : result);
		}

		_File.Update(all => all.With(solution.Id, all.Source(solution.Id) with { Version = version, Content = content, Output = output }));
		return (version, result);
	}

	async Task<string> IExtensionPackages.BuildAsync(string id, CancellationToken cancellation)
	{
		for (var retry = true;; retry = false)
		{
			var source = UpdateSource(MayRun(id), retry);
			if (source.Running is { } running)
			{
				await running.WaitAsync(cancellation).ConfigureAwait(false);
				continue;
			}

			return source is { Status: CustomBuildStatus.Ok, Version: { } version }
				? version
				: throw Refused(CustomBuildReport.FailedCode, $"Your own code can’t be built. {source.Errors.FirstOrDefault()}");
		}
	}

	private CodeSolution MayRun(string id) => SolutionOf(custom.Solutions(), id) switch
	{
		null => throw Refused("extension.unknown", $"There is no code for {id} on this PC."),
		{ IsTrusted: false } => throw Refused("packages.agree", $"Agree to the code of {id} first."),
		var solution => solution,
	};

	public async Task<string> PackAsync(string id, CancellationToken cancellation)
	{
		await ((IExtensionPackages)this).BuildAsync(id, cancellation).ConfigureAwait(false);
		await _BuildSlot.WaitAsync(cancellation).ConfigureAwait(false);
		try
		{
			var solution = MayRun(id);
			var version = PackageVersion.Release(solution.Version);
			if (!PackageVersion.IsVersion(version) || PackageVersion.NumberOf(version) is not null)
			{
				throw Refused("package.version", $"{version} is no version for a release. Set another one in {CustomCodeTemplate.ExtensionsProject}.csproj, such as 1.0.0.");
			}

			// NuGet never looks again at a version that it has seen.
			if (files.HasRelease(solution.Id, version) || files.IsCached(solution.Id, version))
			{
				throw Refused("package.exists", $"{solution.Id} {version} was packed before. Set a new version in {CustomCodeTemplate.ExtensionsProject}.csproj first.");
			}

			var result = await TryBuildAsync(() => _Builder.PackSourceAsync(solution, version, isDebug: false, folder =>
			{
				files.Add(folder, isDebug: false);
				KeepSource(new() { Id = solution.Id, Version = version }, solution.Folder, HostProject.AllSources(solution.Folder));
			}, cancellation)).ConfigureAwait(false);
			cancellation.ThrowIfCancellationRequested();
			if (!result.Errors.IsEmpty)
			{
				throw Refused(CustomBuildReport.FailedCode, $"The release can’t be packed. {result.Errors[0]}");
			}

			_Agreed.Add([new() { Id = solution.Id, Version = version }]);
			return version;
		}
		finally
		{
			_BuildSlot.Release();
		}
	}

	/// <summary>
	/// Deletes the debug versions that nothing names: no profile, branch, draft or kept version, no code of the
	/// user, and not the newest of each package.
	/// </summary>
	private void CleanUp()
	{
		try
		{
			var all = PackageFiles.In(files.DebugFolder);
			var record = _File.Read();
			LocalPackage[] old =
			[
				..all.Where(package => DateTimeOffset.UtcNow - package.At > _KeepAtLeast
				                       && !(record.Source(package.Id).WasGlobal && NewestWithoutRecord is null)
				                       && !string.Equals(record.Source(package.Id).Version, package.Version, StringComparison.OrdinalIgnoreCase)),
			];
			if (Array.Exists(old, package => record.Source(package.Id).WasGlobal) && NewestWithoutRecord?.Invoke() is { } unsure)
			{
				old = [..old.Where(package => !record.Source(package.Id).WasGlobal || package.At > unsure)];
			}

			if (old.Length == 0)
			{
				return;
			}

			var named = NamedVersions();
			lock (_Gate)
			{
				named.UnionWith(_Askers.Values.SelectMany(static asker => (asker.Build?.Packages ?? []).Concat(asker.Profile.Document.Packages ?? [])).Select(static package => package.Version));
			}

			foreach (var package in old.Where(package => !named.Contains(package.Version)))
			{
				files.DeleteDebug(package);
				if (SourceFile(new() { Id = package.Id, Version = package.Version }) is var source && File.Exists(source))
				{
					File.Delete(source);
				}
			}
		}
		// A file that can't be read could name any of them, so all of them stay.
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProfileException)
		{
			Console.Error.WriteLine($"Old packages stay: {exception.Message}");
		}
	}

	/// <summary>Every debug version in a file of the user, whatever package it is of.</summary>
	private HashSet<string> NamedVersions()
	{
		var record = Path.GetFullPath(Path.Combine(customRoot, "..", ExtensionFile.Name));
		// Older versions of the profiles are in folders below, which can be hidden.
		var everywhere = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = false };
		var texts = Files(profileFolder, "*.json", everywhere)
			.Concat(Files(customRoot, "*.props", everywhere)).Concat(Files(customRoot, "*.csproj", everywhere))
			.Append(record).Where(File.Exists).Select(File.ReadAllText);
		return texts.SelectMany(static text => PackageVersion.DebugAnywhere().Matches(text))
			.Select(static match => match.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);

		static IEnumerable<string> Files(string folder, string pattern, EnumerationOptions options) =>
			Directory.Exists(folder) ? Directory.EnumerateFiles(folder, pattern, options) : [];
	}
}
