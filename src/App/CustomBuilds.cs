using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>The program that runs a profile.</summary>
internal sealed record ProfileHost
{
	/// <summary>The app itself, which has no custom types.</summary>
	public static ProfileHost Own { get; } = new();

	/// <summary>Null for the app itself.</summary>
	public HostProgram? Program { get; init; }

	public CustomKinds Kinds { get; init; } = CustomKinds.Empty;

	/// <summary>The program has this profile in it, see <see cref="HostProject.VersionKey"/>. Null for one that reads the file.</summary>
	public string? VersionKey { get; init; }

	/// <summary>The program with the same code that reads the file. Programs with the same one can go on with each other's profiles.</summary>
	public HostProgram? Code { get => field ?? Program; init; }
}

/// <summary>Finds the program for a profile, and builds it if it needs one of its own.</summary>
internal interface IProfileHosts
{
	/// <summary>Completes at once for a profile without custom code, and for one whose program is up to date.</summary>
	/// <exception cref="ProfileException">The build failed.</exception>
	Task<ProfileHost> GetAsync(LoadedProfile profile);

	/// <summary>Null if there is no program yet. It is being built then, unless that has failed already.</summary>
	ProfileHost? TryGet(LoadedProfile profile);

	/// <summary>Says how the program does that <see cref="GetAsync"/> has given.</summary>
	void NoteRun(string profileId, ProfileHost host, ProgramRun what)
	{
	}

	/// <summary>See <see cref="ICustomBuilds.Changed"/>.</summary>
	event Action<CustomBuildReport>? Changed;
}

/// <summary>
/// The programs with extensions. Each has some packages in exact versions, and profiles with the same ones share
/// it. Which versions a profile has loaded is what the profile itself says, so nothing else keeps track of it.
/// </summary>
/// <param name="project">Describes the programs.</param>
/// <param name="cache">Everything that is built goes here.</param>
/// <param name="customRoot">The folder with the user's code.</param>
/// <param name="files">The packages on this PC.</param>
/// <param name="custom">Finds the solutions.</param>
/// <param name="processes">Runs dotnet.</param>
/// <param name="startProxy">Starts a program for questions.</param>
/// <param name="profileFolder">No debug version that is named in a file there is ever deleted.</param>
internal sealed partial class CustomBuilds(
	HostProject project,
	string cache,
	string customRoot,
	PackageFiles files,
	ICustomCode custom,
	IScriptProcessRunner processes,
	Func<HostProgram, IRunnerProcess> startProxy,
	string profileFolder) : ICustomBuilds, IProfileHosts, IDisposable
{
	/// <summary>In the folder of a finished program: its descriptions. Without this file, nobody has loaded the code successfully.</summary>
	private const string KindsFile = "kinds.json";

	/// <summary>An editor writes a file in several steps, and "save all" writes several files.</summary>
	private static readonly TimeSpan _ChangeDelay = TimeSpan.FromMilliseconds(400);

	private readonly HostBuilder _Builder = new(project, cache, customRoot, processes);
	private readonly AgreedPackages _Agreed = new(Path.Combine(cache, "agreed-packages.txt"));
	private readonly CancellationTokenSource _Over = new();

	/// <summary>One build uses the whole PC already.</summary>
	private readonly SemaphoreSlim _BuildSlot = new(1, 1);

	private readonly Lock _Gate = new();

	/// <summary>By the hash of their content.</summary>
	private readonly Dictionary<string, Build> _Builds = [];

	/// <summary>By follower, or by what they asked for if they only did that.</summary>
	private readonly Dictionary<object, Asker> _Askers = [];

	/// <summary>Goes up when a build ends, so that nobody takes an answer from before for a new one.</summary>
	private int _Ends;

	private bool _IsNotifying;
	private bool _NotifyAgain;
	private FileSystemWatcher? _Files;
	private FileSystemWatcher? _RecordFile;
	private Timer? _FilesChanged;
	private bool _IsWatchBroken;

	/// <summary>SHARPSTICKS_CACHE names another folder, for trying things without touching the real one.</summary>
	public static string DefaultCache { get; } =
		Environment.GetEnvironmentVariable("SHARPSTICKS_CACHE") is { Length: > 0 } folder
			? Path.GetFullPath(folder)
			: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SharpSticks", "custom-builds");

	public event Action<CustomBuildReport>? Changed;

	/// <summary>Tells how long the programs take to answer, see <see cref="HostProxy.Clock"/>.</summary>
	public TimeProvider AnswerClock { get; init; } = TimeProvider.System;

	/// <summary>One program. Everything but the packages is guarded by the gate.</summary>
	private sealed class Build(ImmutableArray<PackageDto> packages, string hash)
	{
		public ImmutableArray<PackageDto> Packages => packages;
		public string Hash => hash;
		public CustomBuildStatus Status { get; set; } = CustomBuildStatus.None;
		public ImmutableArray<CustomBuildError> Errors { get; set; } = [];

		/// <summary>The failure is in the code, so the same code fails again.</summary>
		public bool IsCodeError { get; set; }

		/// <summary>What <see cref="_Ends"/> was when it last ended. Zero if it didn't yet.</summary>
		public int End { get; set; }

		public BuiltProgram? Built { get; set; }
		public DateTimeOffset LoadedAt { get; set; }

		/// <summary>Talks to <see cref="Built"/>.</summary>
		public HostProxy? Proxy { get; set; }

		public Task? Running { get; set; }

		/// <summary>Held while a modifier is made in the program and while it is started anew. Not guarded by the gate.</summary>
		public SemaphoreSlim Changing { get; } = new(1, 1);

		public CustomBuildVersion ToVersion() => new() { Id = Hash, BuiltAt = Built!.BuiltAt, Packages = Packages };
	}

	private sealed record BuiltProgram
	{
		public required HostProgram Program { get; init; }
		public required CustomKinds Kinds { get; init; }
		public required DateTimeOffset BuiltAt { get; init; }
	}

	/// <summary>Somebody who wants to know how the code of a profile is doing. Guarded by the gate.</summary>
	private sealed class Asker
	{
		/// <summary>Null for one that only asked.</summary>
		public object? Follower { get; init; }

		public required LoadedProfile Profile { get; set; }

		/// <summary>What it knows. Null if it has to hear of the next state in any case.</summary>
		public CustomBuildState? Known { get; set; }

		public Build? Build { get; set; }

		/// <summary>The packages that were left out because the profile runs without them, see <see cref="CustomCodeNeed.WithoutCompanions"/>.</summary>
		public ImmutableArray<PackageDto> LeftOut { get; set; } = [];
	}

	private sealed record AskedOnly(string ProfileId, bool IsHost, bool IsWithoutCompanions = false);

	/// <summary>How the code of a profile is doing.</summary>
	private sealed record View
	{
		public static View None { get; } = new() { State = CustomBuildState.None };

		public required CustomBuildState State { get; init; }

		/// <summary>The program in use. Null if none can be used yet.</summary>
		public Build? Build { get; init; }

		/// <summary>With the newest packages. Can be the same. Null while those aren't there.</summary>
		public Build? Newest { get; init; }

		public ImmutableArray<Task> Running { get; init; } = [];

		/// <summary>The end of the build that failed last, as in <see cref="_Ends"/>. Zero if none did.</summary>
		public int LastFailure { get; init; }

		/// <summary>Why nothing at all is known.</summary>
		public ProfileException? Exception { get; init; }
	}

	/// <summary>An entry of a profile, or one that all profiles have.</summary>
	/// <param name="Package">As it is in the list.</param>
	/// <param name="IsGlobal">It is one of all profiles.</param>
	/// <param name="Restored">For one of all profiles: the version to use instead, see <see cref="PackageDto.Global"/>.</param>
	private readonly record struct Entry(PackageDto Package, bool IsGlobal, PackageDto? Restored = null);

	public CustomBuildState Get(LoadedProfile profile, bool retry = false) => Ask(profile, retry).State;

	public async Task<CustomBuildState> BuildAsync(LoadedProfile profile, CancellationToken cancellation) =>
		(await ReadyAsync(profile, cancellation).ConfigureAwait(false))?.State ?? CustomBuildState.None;

	/// <summary>What is in use for a profile.</summary>
	private sealed record InUse(Build Build, CustomBuildState State, HostProgram Program, HostProxy Proxy);

	/// <summary>Waits until something is loaded. Null if there is nothing to build. What runs beside a profile is left out if its package can't be had.</summary>
	private async Task<InUse?> ReadyAsync(LoadedProfile profile, CancellationToken cancellation, bool isHost = false)
	{
		try
		{
			return await ReadyAsync(profile, [], cancellation, isHost).ConfigureAwait(false);
		}
		catch (ProfileException) when (WithoutCompanions(profile) is { } rest)
		{
			return CustomCodeNeed.UsesCustomTypes(rest.Profile) ? await ReadyAsync(rest.Profile, rest.LeftOut, cancellation, isHost).ConfigureAwait(false) : null;
		}
	}

	/// <summary>The profile without what it can run without, if that isn't on this PC or not allowed. Mistakes in the user's own code are still told. Null if there is no such thing.</summary>
	private (LoadedProfile Profile, ImmutableArray<PackageDto> LeftOut)? WithoutCompanions(LoadedProfile profile)
	{
		var solutions = custom.Solutions();
		return CustomCodeNeed.WithoutCompanions(profile, id => SolutionOf(solutions, id) is not { IsTrusted: true }) is not { } rest ? null
			: (rest, [..profile.Document.Packages.OrEmpty().Where(package => !rest.Document.Packages.OrEmpty().Contains(package))]);
	}

	private async Task<InUse?> ReadyAsync(LoadedProfile profile, ImmutableArray<PackageDto> leftOut, CancellationToken cancellation, bool isHost)
	{
		int before;
		lock (_Gate)
		{
			before = _Ends;
		}

		var view = Ask(profile, retry: false, isHost: isHost, leftOut: leftOut);
		// A build that this has started itself can be over already, and that one was the chance.
		if (view.State.Status == CustomBuildStatus.Failed && view.LastFailure <= before)
		{
			// Without anything to use, what failed for another reason than the code gets another chance.
			view = Ask(profile, retry: true, isHost: isHost, leftOut: leftOut);
		}

		while (true)
		{
			if (view.State.Status == CustomBuildStatus.None)
			{
				return null;
			}

			if (view.Build is { } build)
			{
				lock (_Gate)
				{
					return new(build, view.State, build.Built!.Program, build.Proxy!);
				}
			}

			if (view.State.Status == CustomBuildStatus.Failed)
			{
				throw view.Exception ?? Failure(view.State, profile);
			}

			await Task.WhenAll(view.Running).WaitAsync(cancellation).ConfigureAwait(false);
			view = Ask(profile, retry: false, isHost: isHost, leftOut: leftOut);
		}
	}

	/// <summary>Where the user is asked, as a sentence. Gets the id of the profile.</summary>
	public Func<string, string> HowToAllow { get; init; } = static _ => "Allow it in the editor first.";

	private ProfileException Failure(CustomBuildState state, LoadedProfile profile) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error,
		Code = CustomBuildReport.FailedCode,
		Path = string.Empty,
		Message = state.PackagesToAgree.IsEmpty
			? $"Your own code can’t be built. {state.Errors.FirstOrDefault()}"
			: $"This profile brings code from others: {string.Join(", ", state.PackagesToAgree.Select(static package => package.Version == CustomBuildState.SourceVersion ? package.Id : $"{package.Id} {package.Version}"))}. {HowToAllow(profile.Document.Id)}",
	});

	public async Task<ImmutableArray<ProfileProblem>> ValidateAsync(LoadedProfile profile, CancellationToken cancellation)
	{
		if (await ReadyAsync(profile, cancellation).ConfigureAwait(false) is not { } ready)
		{
			return ProfileValidator.Validate(profile);
		}

		var reply = await ready.Proxy.AskAsync(new() { Type = HostRequest.Validate, Document = HostRequest.ToElement(profile) }, cancellation).ConfigureAwait(false);
		return [..(reply.Problems ?? []).Select(static problem => problem.ToProblem())];
	}

	public async Task<GridAnswer> PreviewAsync(LoadedProfile profile, GridQuestion question, CancellationToken cancellation)
	{
		if (await ReadyAsync(profile, cancellation).ConfigureAwait(false) is not { } ready)
		{
			throw new ProfileException(new ProfileProblem { Severity = ProblemSeverity.Error, Code = "custom.unavailable", Path = string.Empty, Message = "There is no code that could tell how this looks." });
		}

		return (await ready.Proxy.AskAsync(new() { Type = HostRequest.Preview, Grid = question }, cancellation).ConfigureAwait(false)).Grid ?? new();
	}

	public async Task<JsonElement> EntriesAsync(LoadedProfile profile, ImmutableSortedDictionary<string, DeviceDescription> devices, CancellationToken cancellation) =>
		await ReadyAsync(profile, cancellation).ConfigureAwait(false) is { } ready
		&& (await ready.Proxy.AskAsync(new() { Type = HostRequest.Entries, Devices = devices }, cancellation).ConfigureAwait(false)).Entries is { } entries
			? entries
			: throw new ProfileException(new ProfileProblem { Severity = ProblemSeverity.Error, Code = "custom.unavailable", Path = string.Empty, Message = "There is no code that could tell what it offers." });

	async Task<ProfileHost> IProfileHosts.GetAsync(LoadedProfile profile) =>
		CustomCodeNeed.UsesCustomTypes(profile) && await ReadyAsync(profile, CancellationToken.None, isHost: true).ConfigureAwait(false) is { } ready
			? ProgramFor(profile, ready.Build.Packages) is { } version
				? new() { Program = new(version.Path), Kinds = ready.State.Kinds, VersionKey = version.Key, Code = ready.Program }
				: new() { Program = ready.Program, Kinds = ready.State.Kinds }
			: ProfileHost.Own;

	ProfileHost? IProfileHosts.TryGet(LoadedProfile profile)
	{
		if (!CustomCodeNeed.UsesCustomTypes(profile))
		{
			return ProfileHost.Own;
		}

		var view = Ask(profile, retry: false, isHost: true);
		if (view is { Build: null, State.Status: CustomBuildStatus.Failed } && WithoutCompanions(profile) is { } rest)
		{
			if (!CustomCodeNeed.UsesCustomTypes(rest.Profile))
			{
				return ProfileHost.Own;
			}

			view = Ask(rest.Profile, retry: false, isHost: true, leftOut: rest.LeftOut);
		}

		if (view.Exception is { } exception)
		{
			throw exception;
		}

		if (view.State.Status == CustomBuildStatus.None)
		{
			return ProfileHost.Own;
		}

		lock (_Gate)
		{
			return view.Build is { Built: { } built } ? new() { Program = built.Program, Kinds = built.Kinds } : null;
		}
	}

	// ---- What a profile gets --------------------------------------------------------------------

	/// <summary>Finds out how the code is doing, and remembers who wants to know.</summary>
	private View Ask(LoadedProfile profile, bool retry, object? follower = null, bool isHost = false, ImmutableArray<PackageDto> leftOut = default)
	{
		var key = follower ?? new AskedOnly(profile.Document.Id.ToLowerInvariant(), isHost, !leftOut.IsDefaultOrEmpty);
		while (true)
		{
			int before;
			Asker? asker;
			lock (_Gate)
			{
				before = _Ends;
				if (_Askers.TryGetValue(key, out asker))
				{
					asker.Profile = profile;
				}
				else
				{
					_Askers.Add(key, asker = new() { Follower = follower, Profile = profile });
				}

				asker.LeftOut = leftOut.OrEmpty();
			}

			var view = TryLook(profile, retry);
			lock (_Gate)
			{
				if (_Ends != before)
				{
					retry = false;
					continue;
				}

				// Whatever is on its way to it now could be older than this answer.
				var isFinal = !_IsNotifying && view.Running.IsEmpty;
				(asker.Known, asker.Build) = (isFinal ? view.State : null, view.Build);
				return view;
			}
		}
	}

	/// <param name="startsSources">Whether changed code is built. Asked under the gate, right before a build would start. Null for yes.</param>
	private View TryLook(LoadedProfile profile, bool retry, Func<bool>? startsSources = null)
	{
		try
		{
			return Look(profile, retry, startsSources);
		}
		catch (ProfileException exception)
		{
			return new()
			{
				Exception = exception,
				State = new()
				{
					Status = CustomBuildStatus.Failed,
					Errors = [..exception.Problems.Select(static problem => new CustomBuildError { Code = problem.Code, Message = problem.Message })],
				},
			};
		}
	}

	/// <summary>The packages of the profile and those of all profiles, without two of one id.</summary>
	private ImmutableArray<Entry> EntriesOf(ProfileDocument document, ExtensionRecord record)
	{
		ImmutableArray<PackageDto> listed = [..document.Packages ?? []];
		if (IsForImport(document))
		{
			// Somebody else's code that doesn't build must not keep a file from being read.
			return [..listed.Select(static package => new Entry(package, false))];
		}

		var restored = listed.Where(package => package.Global && IsHere(package)).ToArray();
		return
		[
			..listed.Where(static package => !package.Global).Select(static package => new Entry(package, false))
				.Concat(record.Global.Select(package => new Entry(package, true, restored.FirstOrDefault(other => IsSameId(other, package)))))
				// No profile gets it anymore, but this one had it.
				.Concat(restored.Select(static package => new Entry(package, true)))
				.DistinctBy(static entry => entry.Package.Id, StringComparer.OrdinalIgnoreCase)
				.OrderBy(static entry => entry.Package.Id, StringComparer.OrdinalIgnoreCase),
		];
	}

	private static bool IsSameId(PackageDto one, PackageDto other) => string.Equals(one.Id, other.Id, StringComparison.OrdinalIgnoreCase);

	/// <summary>False for a debug version that is gone. Any other could still be downloaded.</summary>
	private bool IsHere(PackageDto package) => PackageVersion.NumberOf(package.Version) is null || files.HasDebug(package.Id, package.Version);

	/// <summary>The profile with the current versions of the packages for all profiles.</summary>
	private static LoadedProfile WithoutRestored(LoadedProfile profile) =>
		(profile.Document.Packages ?? []).Any(static package => package.Global)
			? profile with { Document = profile.Document with { Packages = [..profile.Document.Packages!.Value.Where(static package => !package.Global)] } }
			: profile;

	/// <summary>Compares what the profile wants with what is there, and starts the builds that are missing.</summary>
	/// <exception cref="ProfileException">The code or the list of extensions can't be read.</exception>
	private View Look(LoadedProfile profile, bool retry, Func<bool>? startsSources)
	{
		var view = LookAt(profile, retry, startsSources);
		ImmutableArray<PackageDto> replaced = [..(profile.Document.Packages ?? []).Where(package => package.Global && !IsHere(package))];
		return replaced.IsEmpty ? view : view with { State = view.State with { Replaced = replaced } };
	}

	private View LookAt(LoadedProfile profile, bool retry, Func<bool>? startsSources)
	{
		var record = _File.Read();
		var entries = EntriesOf(profile.Document, record);
		if (entries.IsEmpty)
		{
			return View.None;
		}

		var solutions = custom.Solutions();
		var toAgree = ImmutableArray.CreateBuilder<PackageDto>();
		var sources = new List<SourceState>();
		var loaded = new PackageDto?[entries.Length];
		var newest = new PackageDto?[entries.Length];
		for (var index = 0; index < entries.Length; index++)
		{
			var package = entries[index].Package;
			var solution = SolutionOf(solutions, package.Id);
			if (package.Follow && solution is not null)
			{
				if (!solution.IsTrusted)
				{
					toAgree.Add(new() { Id = solution.Id, Version = CustomBuildState.SourceVersion, Follow = true });
					continue;
				}

				var source = UpdateSource(solution, retry, startsSources);
				sources.Add(source);
				newest[index] = source.Version is { } version ? new() { Id = solution.Id, Version = version } : null;
				var known = new PackageDto { Id = solution.Id, Version = (entries[index].Restored ?? package).Version };
				loaded[index] = files.HasDebug(known.Id, known.Version) || files.HasRelease(known.Id, known.Version) && _Agreed.Missing([known]).IsEmpty
					? known
					: newest[index];
				continue;
			}

			var current = new PackageDto { Id = solution?.Id ?? package.Id, Version = package.Version };
			var exact = entries[index].Restored is { } restored ? current with { Version = restored.Version } : current;
			// The current one may not have been agreed to, and nothing is built with that.
			(loaded[index], newest[index]) = (exact, files.HasDebug(current.Id, current.Version) || _Agreed.Missing([current]).IsEmpty ? current : exact);
			if (files.HasDebug(exact.Id, exact.Version))
			{
				// Made here, of code that was allowed to run.
				continue;
			}

			// A debug version is only ever on the PC that has made it, so nobody has to be asked about nuget.org.
			if (package.Follow || exact.Version == PackageDto.NothingBuilt || PackageVersion.NumberOf(exact.Version) is not null && (solution is not null || !files.HasRelease(exact.Id, exact.Version)))
			{
				throw Refused(CustomBuildError.MissingCode, exact.Version == PackageDto.NothingBuilt
					? $"There is neither code nor a package for {exact.Id} on this PC."
					: $"{exact.Id} {exact.Version} is not on this PC.");
			}

			toAgree.AddRange(_Agreed.Missing([exact]));
		}

		if (toAgree.Count > 0)
		{
			return new()
			{
				State = new()
				{
					Status = CustomBuildStatus.Failed, PackagesToAgree = toAgree.ToImmutable(),
					Errors = [new() { Code = "packages.agree", Message = "Packages run code on this PC. Agree to them first." }],
				},
			};
		}

		var newestBuild = sources.TrueForAll(static source => source.Status == CustomBuildStatus.Ok) ? UpdateProgram([..newest!], retry) : null;
		var loadedBuild = loaded.Contains(null) ? null : UpdateProgram([..loaded!], retry);
		View view;
		lock (_Gate)
		{
			view = ViewOf(sources, loadedBuild, newestBuild);
		}

		return view.Build is null ? view : WithMoved(view, entries);
	}

	private static CodeSolution? SolutionOf(ImmutableArray<CodeSolution> solutions, string id) =>
		solutions.FirstOrDefault(solution => !solution.IsOld && string.Equals(solution.Id, id, StringComparison.OrdinalIgnoreCase));

	// Under the gate.
	private static View ViewOf(List<SourceState> sources, Build? loaded, Build? newest)
	{
		// Nobody has to stay with what doesn't work.
		var use = loaded is { Status: CustomBuildStatus.Failed } &&newest is { Status: CustomBuildStatus.Ok } ? newest : loaded;
		ImmutableArray<Task> running =
		[
			..sources.Select(static source => source.Running).Append(loaded?.Running).Append(newest?.Running).OfType<Task>().Distinct(),
		];
		var (status, errors) = newest is not null ? (newest.Status, newest.Errors)
			: sources.Exists(static source => source.Status == CustomBuildStatus.Building) ? (CustomBuildStatus.Building, [])
			: (CustomBuildStatus.Failed, [..sources.SelectMany(static source => source.Errors)]);
		if (use is { Status: CustomBuildStatus.Ok })
		{
			return new()
			{
				Build = use, Newest = newest, Running = running,
				State = new()
				{
					Status = CustomBuildStatus.Ok,
					Newer = newest == use ? null : status,
					Loaded = use.ToVersion() with { LoadedAt = use.LoadedAt },
					Built = (newest is { Status: CustomBuildStatus.Ok } ? newest : use).ToVersion(),
					Kinds = use.Built!.Kinds,
					Errors = errors,
				},
			};
		}

		return new()
		{
			Newest = newest, Running = running,
			LastFailure = sources.Where(static source => source.Status == CustomBuildStatus.Failed).Select(static source => source.End)
				.Concat(new[] { loaded, newest }.OfType<Build>().Where(static build => build.Status == CustomBuildStatus.Failed).Select(static build => build.End))
				.DefaultIfEmpty().Max(),
			State = new()
			{
				Status = running.IsEmpty ? CustomBuildStatus.Failed : CustomBuildStatus.Building,
				Errors = !running.IsEmpty ? [] : errors.IsEmpty && use is not null ? use.Errors : errors,
			},
		};
	}

	/// <summary>
	/// Finds the entries that are in use in another version than they name. Those of all profiles are changed
	/// here, and the state tells about those of the profile.
	/// </summary>
	private View WithMoved(View view, ImmutableArray<Entry> entries)
	{
		ImmutableArray<(Entry Before, Entry After)> moves =
		[
			..entries.Where(static entry => entry.Package.Follow && entry.Restored is null)
				.Select(entry => (Before: entry, After: entry with { Package = entry.Package with { Version = VersionIn(view.Build!.Packages, entry.Package) } }))
				.Where(move => !entries.Contains(move.After)),
		];
		MoveGlobal([..moves.Where(static move => move.After.IsGlobal).Select(static move => move.After.Package)]);
		return moves.IsEmpty ? view : view with
		{
			State = view.State with
			{
				Moved = [..moves.Where(static move => !move.After.IsGlobal).Select(static move => move.After.Package)],
				MovedFrom = [..moves.Where(static move => !move.After.IsGlobal).Select(static move => move.Before.Package)],
			},
		};
	}

	private static string VersionIn(ImmutableArray<PackageDto> packages, PackageDto package) =>
		packages.FirstOrDefault(known => string.Equals(known.Id, package.Id, StringComparison.OrdinalIgnoreCase))?.Version ?? package.Version;

	private void MoveGlobal(ImmutableArray<PackageDto> moved)
	{
		if (!moved.IsEmpty)
		{
			_File.Update(record => record with { Global = WithVersions(record.Global, moved) });
		}
	}

	private static ImmutableArray<PackageDto> WithVersions(ImmutableArray<PackageDto> packages, ImmutableArray<PackageDto> versions) =>
		[..packages.Select(package => package.Follow ? package with { Version = VersionIn(versions, package) } : package)];

	private static LoadedProfile WithVersions(LoadedProfile profile, ImmutableArray<PackageDto> versions) =>
		versions.IsEmpty || profile.Document.Packages is null
			? profile
			: profile with { Document = profile.Document with { Packages = [..WithVersions([..profile.Document.Packages], versions)] } };

	// ---- Building -------------------------------------------------------------------------------

	/// <summary>Finds the program with these packages, and starts a build if there is none.</summary>
	private Build UpdateProgram(ImmutableArray<PackageDto> packages, bool retry)
	{
		var hash = project.ContentHash(packages);
		lock (_Gate)
		{
			if (!_Builds.TryGetValue(hash, out var build))
			{
				_Builds.Add(hash, build = new(packages, hash));
			}

			if (build.Running is not null
			    || build.Status == CustomBuildStatus.Ok && Directory.Exists(_Builder.FolderOf(hash))
			    || build.Status == CustomBuildStatus.Failed && (build.IsCodeError || !retry))
			{
				return build;
			}

			if (Finished(hash) is { } finished)
			{
				SetOk(build, finished);
				return build;
			}

			if (_Over.IsCancellationRequested)
			{
				(build.Status, build.Errors, build.IsCodeError) = (CustomBuildStatus.Failed, [_Ended], false);
				return build;
			}

			(build.Status, build.Errors) = (CustomBuildStatus.Building, []);
			build.Running = Task.Run(() => RunAsync(build));
			NotifySoon();
			return build;
		}
	}

	// Under the gate.
	private void SetOk(Build build, BuiltProgram built)
	{
		(build.Built, build.Status, build.Errors) = (built, CustomBuildStatus.Ok, []);
		_Builder.Touch(build.Hash);
		if (build.Proxy is null)
		{
			(build.Proxy, build.LoadedAt) = (NewProxy(build, built), DateTimeOffset.UtcNow);
		}
	}

	/// <summary>Null if this content wasn't built yet, or its code didn't load.</summary>
	private BuiltProgram? Finished(string hash)
	{
		try
		{
			if (ProgramIn(_Builder.FolderOf(hash)) is not { } program)
			{
				return null;
			}

			var kinds = Path.Combine(_Builder.FolderOf(hash), KindsFile);
			using var json = JsonDocument.Parse(File.ReadAllText(kinds));
			return new() { Program = program, Kinds = CustomKinds.ReadSchemas(json.RootElement), BuiltAt = File.GetLastWriteTimeUtc(kinds) };
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
		{
			return null;
		}
	}

	private HostProgram? ProgramIn(string folder) =>
		processes.FindDotnet() is { } dotnet ? new(dotnet, Path.Combine(folder, HostProject.ProgramFile)) : null;

	private async Task RunAsync(Build build)
	{
		await _BuildSlot.WaitAsync().ConfigureAwait(false);
		try
		{
			BuiltProgram? built = null;
			var result = await TryBuildAsync(async () =>
			{
				// It can have waited for another build.
				_Over.Token.ThrowIfCancellationRequested();
				lock (_Gate)
				{
					// However often the user saves, what is in use mustn't be deleted as the oldest one.
					foreach (var used in _Askers.Values.Select(static asker => asker.Build).OfType<Build>().Distinct())
					{
						_Builder.Touch(used.Hash);
					}
				}

				files.EnsureFolders();
				var result = await _Builder.BuildAsync(build.Packages, build.Hash, _Over.Token).ConfigureAwait(false);
				if (result.Folder is { } folder)
				{
					await FirstLoadAsync(folder).ConfigureAwait(false);
					built = Finished(build.Hash) ?? throw new IOException("The program for your own code can’t be read.");
				}

				return result;
			}).ConfigureAwait(false);
			lock (_Gate)
			{
				if (built is not null)
				{
					SetOk(build, built);
				}
				else
				{
					(build.Status, build.Errors, build.IsCodeError) = (CustomBuildStatus.Failed, WithMissing(result.Errors, build.Packages), IsCodeError(result));
				}

				build.Running = null;
				build.End = ++_Ends;
			}
		}
		finally
		{
			_BuildSlot.Release();
		}

		Notify();
	}

	/// <summary>The compiler's own errors. The others can go away without a change, such as those of a download.</summary>
	private static bool IsCodeError(HostBuildResult result) => result.Errors.Any(static error => error.Code.StartsWith("CS", StringComparison.Ordinal));

	/// <summary>NuGet doesn't find a package that the user has: the words say which one to ask for, in which version.</summary>
	private static ImmutableArray<CustomBuildError> WithMissing(ImmutableArray<CustomBuildError> errors, ImmutableArray<PackageDto> packages) =>
	[
		..errors.Select(error => error.Code is "NU1101" or "NU1102"
		                         && packages.FirstOrDefault(package => $"{error.Message} ".Replace(". ", " ").Contains($" {package.Id} ", StringComparison.OrdinalIgnoreCase)) is { } missing
			? new() { Code = CustomBuildError.MissingCode, Message = $"{missing.Id} {missing.Version} is neither on this PC nor on nuget.org." }
			: error).Distinct(),
	];

	private static readonly CustomBuildError _Ended = new() { Code = "custom.cancelled", Message = "SharpSticks ended." };

	/// <summary>Whatever goes wrong, somebody waits for the end of this build.</summary>
	private static async Task<HostBuildResult> TryBuildAsync(Func<Task<HostBuildResult>> build)
	{
		try
		{
			return await build().ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			return new() { Errors = [_Ended] };
		}
		catch (ProfileException exception)
		{
			return new() { Errors = [..exception.Problems.Select(static problem => new CustomBuildError { Code = problem.Code, Message = problem.Message })] };
		}
		catch (Exception exception)
		{
			return new() { Errors = [new() { Code = CustomBuildReport.FailedCode, Message = exception.Message }] };
		}
	}

	/// <summary>Loads the code for the first time and keeps what it says about its types.</summary>
	/// <exception cref="ProfileException">The code doesn't load.</exception>
	private async Task FirstLoadAsync(string folder)
	{
		var json = await AskForKindsAsync(ProgramIn(folder)!, _Over.Token).ConfigureAwait(false);
		var file = Path.Combine(folder, KindsFile);
		await File.WriteAllTextAsync(file + ".new", json.GetRawText()).ConfigureAwait(false);
		File.Move(file + ".new", file, overwrite: true);
	}

	/// <exception cref="ProfileException">The code doesn't load.</exception>
	private async Task<JsonElement> AskForKindsAsync(HostProgram program, CancellationToken cancellation)
	{
		using var proxy = new HostProxy(() => startProxy(program)) { Clock = AnswerClock };
		var reply = await proxy.AskAsync(new() { Type = HostRequest.Kinds }, cancellation).ConfigureAwait(false);
		return reply.Kinds ?? throw new ProfileException([..(reply.Problems ?? []).Select(static problem => problem.ToProblem())]);
	}

	// ---- Telling about it -----------------------------------------------------------------------

	private void NotifySoon() => _ = Task.Run(Notify);

	/// <summary>Tells everybody whose state is another one than they know. One at a time, so that nobody gets an older one last.</summary>
	private void Notify()
	{
		lock (_Gate)
		{
			if (_IsNotifying)
			{
				_NotifyAgain = true;
				return;
			}

			_IsNotifying = true;
		}

		while (true)
		{
			KeyValuePair<object, Asker>[] askers;
			lock (_Gate)
			{
				_NotifyAgain = false;
				// The followers first: changed code is only built for them.
				askers = [.._Askers.OrderBy(static asker => asker.Value.Follower is null)];
			}

			foreach (var (key, asker) in askers)
			{
				try
				{
					Tell(key, asker);
				}
				// It runs on a timer and at the end of builds, where an exception would end the app or a build.
				catch (Exception exception)
				{
					Console.Error.WriteLine($"Can't tell about your own code: {exception.Message}");
				}
			}

			lock (_Gate)
			{
				if (!_NotifyAgain || _Over.IsCancellationRequested)
				{
					_IsNotifying = false;
					return;
				}
			}
		}
	}

	private void Tell(object key, Asker asker)
	{
		LoadedProfile profile;
		lock (_Gate)
		{
			if (_Over.IsCancellationRequested || _Askers.GetValueOrDefault(key) != asker)
			{
				return;
			}

			profile = asker.Profile;
		}

		var view = TryLook(profile, retry: false, startsSources: () => asker.Follower is not null && _Askers.GetValueOrDefault(key) == asker);
		lock (_Gate)
		{
			if (_Askers.GetValueOrDefault(key) != asker || asker.Profile != profile || asker.Known is { } known && IsSame(known, view.State))
			{
				return;
			}

			(asker.Known, asker.Build) = (view.State, view.Build);
		}

		// It runs, and the user is still asked for the rest.
		var waiting = asker.LeftOut.IsEmpty ? [] : _Agreed.Missing([..asker.LeftOut]);
		Changed?.Invoke(new() { Follower = asker.Follower, ProfileId = profile.Document.Id, State = waiting.IsEmpty ? view.State : view.State with { PackagesToAgree = [..waiting] } });
	}

	private static bool IsSame(CustomBuildState one, CustomBuildState other) =>
		one.Status == other.Status && one.Newer == other.Newer && one.Loaded == other.Loaded && one.Built == other.Built
		&& one.Errors.SequenceEqual(other.Errors) && one.PackagesToAgree.SequenceEqual(other.PackagesToAgree) && one.Moved.SequenceEqual(other.Moved) && one.MovedFrom.SequenceEqual(other.MovedFrom)
		&& one.Replaced.SequenceEqual(other.Replaced);

	// ---- Packages of others ---------------------------------------------------------------------

	public string? AllowedVersionOf(string packageId) => _Agreed.NewestOf(packageId);

	public void Agree(ImmutableArray<PackageDto> packages)
	{
		ImmutableArray<PackageDto> sources = [..packages.Where(static package => package.Version == CustomBuildState.SourceVersion)];
		_Agreed.Add([..packages.Except(sources)]);
		if (!sources.IsEmpty)
		{
			var solutions = custom.Solutions();
			foreach (var source in sources)
			{
				var solution = SolutionOf(solutions, source.Id) ?? throw Refused("extension.unknown", $"There is no code for {source.Id} on this PC.");
				custom.Trust(solution.Id, solution.Folder);
			}
		}

		NotifySoon();
	}

	private static ProfileException Refused(string code, string message) =>
		new(new ProfileProblem { Severity = ProblemSeverity.Error, Code = code, Path = string.Empty, Message = message });

	// ---- Saved files ----------------------------------------------------------------------------

	public void Follow(object follower, LoadedProfile profile)
	{
		Ask(profile, retry: false, follower);
		lock (_Gate)
		{
			if (_Files is not null || _Over.IsCancellationRequested)
			{
				return;
			}

			Watch();
		}

		WatchScripts();
		WatchPackages();
	}

	/// <summary>
	/// Watches the folder of all solutions, so it also notices a new one, whoever creates it, and the list of the
	/// extensions, which another process of the app can change. Under the gate.
	/// </summary>
	private void Watch()
	{
		try
		{
			// Only a folder that exists can be watched.
			Directory.CreateDirectory(customRoot);
			_Files = new(customRoot) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
			_RecordFile = new(Path.GetDirectoryName(Path.GetFullPath(customRoot))!, ExtensionFile.Name);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
		{
			Console.Error.WriteLine($"Can't watch your own code: {exception.Message}");
			return;
		}

		_FilesChanged ??= new(_ => FilesChanged());
		foreach (var watcher in new[] { _Files, _RecordFile })
		{
			watcher.Changed += (_, _) => Wait();
			watcher.Created += (_, _) => Wait();
			watcher.Deleted += (_, _) => Wait();
			watcher.Renamed += (_, _) => Wait();
			// Too much at once, as when a whole folder is replaced, or the folder itself is gone.
			watcher.Error += (_, _) => Wait(isBroken: true);
			watcher.EnableRaisingEvents = true;
		}

		void Wait(bool isBroken = false)
		{
			lock (_Gate)
			{
				_IsWatchBroken |= isBroken;
				_FilesChanged?.Change(_ChangeDelay, Timeout.InfiniteTimeSpan);
			}
		}
	}

	public void Unfollow(object follower)
	{
		IDisposable?[] watchers = [];
		lock (_Gate)
		{
			if (_Askers.Remove(follower) && _Askers.Values.All(static asker => asker.Follower is null))
			{
				watchers = EndWatching();
			}
		}

		// Not under the gate: they wait for their events.
		Array.ForEach(watchers, static watcher => watcher?.Dispose());
	}

	// Under the gate.
	private IDisposable?[] EndWatching()
	{
		_FilesChanged?.Dispose();
		_FilesChanged = null;
		IDisposable?[] watchers = [_Files, _RecordFile, ..EndWatchingScripts()];
		(_Files, _RecordFile) = (null, null);
		return watchers;
	}

	private void FilesChanged()
	{
		IDisposable?[] broken = [];
		lock (_Gate)
		{
			if (_IsWatchBroken && _Files is not null)
			{
				(broken, _IsWatchBroken) = ([_Files, _RecordFile], false);
				Watch();
			}
		}

		Array.ForEach(broken, static watcher => watcher?.Dispose());
		WatchScripts();
		WatchPackages();
		Notify();
	}

	/// <summary>The builds of packages and programs that are going on or wait for another one. After <see cref="Dispose"/> none is added.</summary>
	internal ImmutableArray<Task> RunningBuilds()
	{
		lock (_Gate)
		{
			return [.._Builds.Values.Select(static build => build.Running).Concat(_Sources.Values.Select(static source => source.Running)).OfType<Task>()];
		}
	}

	/// <summary>No build starts anymore. Those that run are cancelled, but this doesn't wait for them, see <see cref="RunningBuilds"/>.</summary>
	public void Dispose()
	{
		_Over.Cancel();
		IDisposable?[] watchers;
		lock (_Gate)
		{
			_Askers.Clear();
			watchers = EndWatching();
			foreach (var build in _Builds.Values)
			{
				build.Proxy?.Dispose();
			}
		}

		Array.ForEach(watchers, static watcher => watcher?.Dispose());
	}
}

/// <summary>
/// The packages whose code the user lets run on this PC, each in one version. A profile can come from
/// anybody, and a package runs code already while it is built in.
/// </summary>
internal sealed class AgreedPackages(string file)
{
	private readonly Lock _Gate = new();

	public ImmutableArray<PackageDto> Missing(ImmutableArray<PackageDto> packages)
	{
		if (packages.IsEmpty)
		{
			return [];
		}

		lock (_Gate)
		{
			var agreed = Read();
			return [..packages.Where(package => !agreed.Contains(Line(package)))];
		}
	}

	/// <summary>The version that was allowed last. Null if there is none.</summary>
	public string? NewestOf(string id)
	{
		lock (_Gate)
		{
			try
			{
				var start = $"{id} ".ToLowerInvariant();
				return File.ReadLines(file).LastOrDefault(line => line.StartsWith(start, StringComparison.Ordinal))?[start.Length..];
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				return null;
			}
		}
	}

	/// <exception cref="ProfileException">They can't be stored, or one isn't a package.</exception>
	public void Add(ImmutableArray<PackageDto> packages)
	{
		if (packages.Any(static package => !IsText(package.Id) || !IsText(package.Version)))
		{
			throw Failure("package.id", "This is not a package.");
		}

		lock (_Gate)
		{
			try
			{
				Directory.CreateDirectory(Path.GetDirectoryName(file)!);
				File.AppendAllLines(file, Missing(packages).Select(Line));
			}
			catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
			{
				throw Failure("packages.agree", $"This can’t be stored: {exception.Message}");
			}
		}
	}

	private HashSet<string> Read()
	{
		try
		{
			return [..File.ReadAllLines(file)];
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return [];
		}
	}

	private static string Line(PackageDto package) => $"{package.Id} {package.Version}".ToLowerInvariant();

	// A line break would make a second entry.
	private static bool IsText(string text) =>
		text.Length is > 0 and <= 100 && text.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' or '+');

	private static ProfileException Failure(string code, string message) =>
		new(new ProfileProblem { Severity = ProblemSeverity.Error, Code = code, Path = string.Empty, Message = message });
}
