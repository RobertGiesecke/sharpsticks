using System.Globalization;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <remarks>
/// The extensions are made up too, and only in memory: nothing is written, built or opened. The file can say what is there
/// at the start, all of it optional. The requests of the page change that, until this part of the file is another one:
/// <code>
/// "extensions": {
///   "sources": [ { "package": "", "version": "1.0.0", "folder": "", "agreed": false, "old": true, "profile": "" } ],
///   "packages": [ { "package": "", "version": "", "at": "", "agreed": true, "offers": [], "by": "", "about": "", "title": "", "tags": [ "" ], "notes": "", "needs": "" } ],
///   "online": [ { "package": "", "versions": [ "" ], "by": "", "about": "", "title": "", "tags": [ "" ], "tagged": true, "owners": [ "" ], "verified": false, "downloads": 0, "agreed": false, "notes": "", "needs": "" } ],
///   "offline": false,
///   "library": "1.0.0",
///   "global": [ { "package": "", "version": "", "follow": true } ],
///   "created": [],
///   "programs": [ { "id": "", "name": "" } ]
/// }
/// </code>
/// A source without a debug version among the packages is built when something uses it, which takes a moment. With
/// <c>"newer": "ready"</c>, all sources get another version. The types in <c>created</c> are in every source that was
/// built here. One that is <c>old</c> has to be migrated: it belongs to all profiles, or to <c>profile</c>, and the
/// types without a package are its own. What is <c>online</c> takes the place of nuget.org, which can't be reached
/// while <c>offline</c> is true. Once one of those is allowed, it counts as downloaded. <c>library</c> is the version of
/// SharpSticks that a package can need, and <c>notes</c> says what is new.
/// </remarks>
internal sealed partial class SimulatedBuilds : IExtensionPackages, IPackageFeed
{
	private ImmutableArray<(FoundPackage Package, bool HasTag)> _Online = [];
	private bool _IsOffline;

	/// <summary>By id and version, with a space in between.</summary>
	private readonly Dictionary<string, PackageAbout> _About = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>By id.</summary>
	private readonly Dictionary<string, PackageAbout> _OnlineAbout = new(StringComparer.OrdinalIgnoreCase);

	private readonly SimulatedCode _Code;
	private readonly List<Source> _Sources = [];
	private readonly List<LocalPackage> _Local = [];
	private ImmutableArray<PackageDto> _Global = [];
	private ImmutableArray<CustomSchema> _Created = [];
	private readonly Dictionary<string, ImmutableArray<CustomSchema>> _Offers = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _NotAllowed = new(StringComparer.OrdinalIgnoreCase);
	private ImmutableArray<CodeProgram>? _Programs;
	private string _Extensions = string.Empty;

	/// <summary>The migrated package that has the types without one.</summary>
	private string? _Migrated;

	/// <summary>How long a build takes.</summary>
	public TimeSpan BuildTime { get; init; } = TimeSpan.FromSeconds(1);

	/// <summary>The folders with code.</summary>
	public ICustomCode Code => _Code;

	IExtensionPackages ICustomBuilds.Packages => this;

	private sealed class Source
	{
		public required CodeSolution Solution { get; set; }

		/// <summary>Of the last debug version.</summary>
		public int Number { get; set; }

		public string? Newest { get; set; }
		public DateTimeOffset? ReadyAt { get; set; }

		/// <summary>It has the types that a new extension has.</summary>
		public bool IsMade { get; set; }
	}

	private static ProfileException Refused(string code, string message) =>
		new(new ProfileProblem { Severity = ProblemSeverity.Error, Code = code, Path = string.Empty, Message = message });

	private static bool IsSame(string? one, string? other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

	// Under the gate, as everything down to the public members.
	private void ReadExtensions(JsonElement root)
	{
		var text = root.TryGetProperty("extensions", out var given) ? given.GetRawText() : string.Empty;
		if (text == _Extensions)
		{
			return;
		}

		_Extensions = text;
		_Sources.Clear();
		_Local.Clear();
		_Offers.Clear();
		_About.Clear();
		_OnlineAbout.Clear();
		_OnlineOffers.Clear();
		_OnlineImporters.Clear();
		_NotAllowed.Clear();
		_Scripts.Clear();
		_Migrated = null;
		var now = DateTimeOffset.UtcNow;
		_Local.AddRange(Items("packages").Select(item => new LocalPackage
		{
			Id = Required(item, "package"), Version = Required(item, "version"), IsDebug = PackageVersion.NumberOf(Required(item, "version")) is not null,
			At = Optional(item, "at") is { } at ? DateTimeOffset.Parse(at, CultureInfo.InvariantCulture) : now,
		}));
		foreach (var item in Items("packages"))
		{
			if (item.TryGetProperty("offers", out var offers))
			{
				_Offers[Required(item, "package")] = [..offers.EnumerateArray().Select(CustomSchema.Read)];
			}

			if (Optional(item, "script") is { } script)
			{
				_Scripts[Required(item, "package")] = new() { Path = script, State = Enum.Parse<ScriptState>(Optional(item, "scriptState") ?? nameof(ScriptState.Same), ignoreCase: true) };
			}

			if (!Is(item, "agreed", true))
			{
				_NotAllowed.Add(Required(item, "package"));
			}

			_About[$"{Required(item, "package")} {Required(item, "version")}"] = About(item);
		}

		foreach (var item in Items("online"))
		{
			_OnlineAbout[Required(item, "package")] = About(item);
			if (item.TryGetProperty("offers", out var offers))
			{
				_OnlineOffers[Required(item, "package")] = [..offers.EnumerateArray().Select(CustomSchema.Read)];
			}

			if (Is(item, "importer", false))
			{
				_OnlineImporters.Add(Required(item, "package"));
			}

			if (Is(item, "agreed", false))
			{
				_Agreed.Add(Required(item, "package"));
			}
		}

		Library = (given.ValueKind == JsonValueKind.Object ? Optional(given, "library") : null) ?? "1.0.0";
		_IsOffline = given.ValueKind == JsonValueKind.Object && Is(given, "offline", false);
		_Online =
		[
			..Items("online").Select(static item => (new FoundPackage
			{
				Id = Required(item, "package"), Versions = [..item.GetProperty("versions").EnumerateArray().Select(static version => version.GetString()!)],
				By = Optional(item, "by") ?? string.Join(", ", Owners(item)), About = Optional(item, "about") ?? string.Empty, Title = Optional(item, "title") ?? string.Empty, Tags = Tags(item),
				Owners = Owners(item), IsVerified = Is(item, "verified", false), Downloads = item.TryGetProperty("downloads", out var downloads) ? downloads.GetInt64() : 0,
			}, Is(item, "tagged", true))),
		];

		foreach (var item in Items("sources"))
		{
			var id = Required(item, "package");
			var isOld = Is(item, "old", false);
			var newest = _Local.Where(package => package.IsDebug && IsSame(package.Id, id)).OrderBy(static package => PackageVersion.NumberOf(package.Version)).LastOrDefault()?.Version;
			_Sources.Add(new()
			{
				Solution = new()
				{
					Id = id, Version = Optional(item, "version") ?? "1.0.0", Folder = _Code.FolderOf(Optional(item, "folder") ?? id.ToLowerInvariant()),
					IsOld = isOld, IsTrusted = !isOld && Is(item, "agreed", true), OldOwner = isOld ? Optional(item, "profile") : null,
				},
				Newest = newest, Number = newest is null ? 0 : PackageVersion.NumberOf(newest)!.Value,
			});
		}

		_Global = [..Items("global").Select(static item => new PackageDto { Id = Required(item, "package"), Version = Required(item, "version"), Follow = Is(item, "follow", false) })];
		_Created = [..Items("created").Select(CustomSchema.Read)];
		_Programs = given.ValueKind == JsonValueKind.Object && given.TryGetProperty("programs", out _)
			? [..Items("programs").Select(static item => new CodeProgram { Id = Required(item, "id"), Name = Required(item, "name") })]
			: null;

		JsonElement[] Items(string name) => given.ValueKind == JsonValueKind.Object && given.TryGetProperty(name, out var items) ? [..items.EnumerateArray()] : [];
		static PackageAbout About(JsonElement item) => new()
		{
			By = Optional(item, "by") ?? string.Empty, About = Optional(item, "about") ?? string.Empty, Notes = Optional(item, "notes") ?? string.Empty, Needs = Optional(item, "needs"),
			Title = Optional(item, "title") ?? string.Empty, Tags = Tags(item),
		};

		static ImmutableArray<string> Owners(JsonElement item) => item.TryGetProperty("owners", out var owners) ? [..owners.EnumerateArray().Select(static owner => owner.GetString()!)] : [];

		static ImmutableArray<string> Tags(JsonElement item) =>
			item.TryGetProperty("tags", out var tags) ? ExtensionTags.Of(tags.EnumerateArray().Select(static tag => tag.GetString()!)) : [];

		static string Required(JsonElement item, string name) => item.GetProperty(name).GetString()!;
		static string? Optional(JsonElement item, string name) => item.TryGetProperty(name, out var value) ? value.GetString() : null;
		static bool Is(JsonElement item, string name, bool otherwise) => item.TryGetProperty(name, out var value) ? value.GetBoolean() : otherwise;
	}

	private Source? SourceOf(string id) => _Sources.Find(source => !source.Solution.IsOld && IsSame(source.Solution.Id, id));

	private bool IsHere(PackageDto package) => _Local.Exists(local => IsSame(package.Id, local.Id) && IsSame(package.Version, local.Version));

	/// <summary>Starts the first build of a source that is used.</summary>
	private void Use(Source source)
	{
		if (source is { Newest: null, ReadyAt: null, Solution.IsTrusted: true })
		{
			source.ReadyAt = DateTimeOffset.UtcNow + BuildTime;
			source.IsMade = !IsSame(source.Solution.Id, _Migrated);
		}
	}

	private void AddVersion(Source source)
	{
		source.ReadyAt = null;
		source.Newest = PackageVersion.Debug(source.Solution.Version, ++source.Number);
		_Local.Add(new() { Id = source.Solution.Id, Version = source.Newest, At = DateTimeOffset.UtcNow, IsDebug = true });
	}

	/// <returns>Whether a build has ended.</returns>
	private bool EndBuilds()
	{
		// As with real code, errors in the file keep all builds from ending well.
		if (_State.Status != CustomBuildStatus.Ok || _State.Newer is CustomBuildStatus.Building or CustomBuildStatus.Failed)
		{
			return false;
		}

		Source[] ready = [.._Sources.Where(static source => source.ReadyAt <= DateTimeOffset.UtcNow)];
		Array.ForEach(ready, AddVersion);
		_Global = [.._Global.Select(package => package is { Follow: true, Version: PackageDto.NothingBuilt } ? package with { Version = SourceOf(package.Id)?.Newest ?? package.Version } : package)];
		return ready.Length > 0;
	}

	private (PackageDto Package, bool IsGlobal)[] EntriesOf(ProfileDocument document)
	{
		ImmutableArray<PackageDto> all = document.Packages ?? [];
		return
		[
			..all.Where(static package => !package.Global).Select(static package => (package, false)),
			.._Global.Where(package => !all.Any(own => !own.Global && IsSame(own.Id, package.Id)))
				.Select(package => (all.FirstOrDefault(restored => restored.Global && IsSame(restored.Id, package.Id) && IsHere(restored)) is { } old ? package with { Version = old.Version } : package, true)),
		];
	}

	/// <summary>The state in the file, without the errors about packages that have come here since then, or that the profile no longer names.</summary>
	private CustomBuildState WithoutFound(IEnumerable<PackageDto> packages)
	{
		string[] missing = [..packages.Where(package => !IsHere(package)).Select(static package => $"{package.Id} {package.Version} ")];
		ImmutableArray<CustomBuildError> errors =
			[.._State.Errors.Where(error => error.Code != CustomBuildError.MissingCode || missing.Any(start => error.Message.StartsWith(start, StringComparison.OrdinalIgnoreCase)))];
		return errors.Length == _State.Errors.Length ? _State
			: errors.IsEmpty ? _State with { Status = CustomBuildStatus.Ok, Errors = errors, Loaded = _FirstVersion, Built = _FirstVersion }
			: _State with { Errors = errors };
	}

	/// <summary>The state in the file, with the extensions of this profile.</summary>
	private CustomBuildState StateOf(LoadedProfile profile)
	{
		var entries = EntriesOf(profile.Document);
		foreach (var (package, _) in entries.Where(static entry => entry.Package.Follow))
		{
			if (SourceOf(package.Id) is { } used)
			{
				Use(used);
			}
		}

		Source[] sources = [..entries.Select(entry => entry.Package.Follow ? SourceOf(entry.Package.Id) : null).OfType<Source>()];
		PackageDto[] loaded =
		[
			..entries.Select(entry => entry.Package.Follow && !IsHere(entry.Package) && SourceOf(entry.Package.Id)?.Newest is { } newest ? entry.Package with { Version = newest } : entry.Package),
		];
		var file = WithoutFound(entries.Select(static entry => entry.Package));
		var schemas = file.Kinds.Select(kind => kind.Schema.Package is null && _Migrated is { } id ? kind.Schema with { Package = id } : kind.Schema)
			.Concat(_Sources.Where(source => source is { IsMade: true, Newest: not null } && loaded.Any(package => IsSame(package.Id, source.Solution.Id)))
				.SelectMany(source => _Created.Select(schema => schema with { Package = source.Solution.Id })));
		var state = file with
		{
			Kinds = CustomKinds.FromSchemas(schemas),
			Moved = [..loaded.Where((package, index) => IsMoved(index))],
			MovedFrom = [..entries.Where((_, index) => IsMoved(index)).Select(static entry => entry.Package)],
			Replaced = [..(profile.Document.Packages ?? []).Where(package => package.Global && !IsHere(package) && _Global.Any(now => IsSame(now.Id, package.Id)))],
			Loaded = file.Loaded is { } version ? version with { Packages = [..loaded] } : null,
			Built = file.Built is { } built ? built with { Packages = [..loaded.Select(package => package.Follow && SourceOf(package.Id)?.Newest is { } newest ? package with { Version = newest } : package)] } : null,
		};
		ImmutableArray<PackageDto> toAgree =
		[
			..sources.Where(static source => !source.Solution.IsTrusted).Select(static source => new PackageDto { Id = source.Solution.Id, Version = CustomBuildState.SourceVersion, Follow = true }),
			..loaded.Where(package => !IsHere(package) && !_Agreed.Contains(package.Id) && _Online.Any(online => IsSame(online.Package.Id, package.Id))),
		];
		if (!toAgree.IsEmpty)
		{
			return state with { Status = CustomBuildStatus.Failed, Loaded = null, Built = null, PackagesToAgree = [..state.PackagesToAgree, ..toAgree] };
		}

		if (sources.Length == 0 || state.Status != CustomBuildStatus.Ok)
		{
			return state;
		}

		if (loaded.Any(static package => package.Version == PackageDto.NothingBuilt))
		{
			return state with
			{
				Status = _State.Newer == CustomBuildStatus.Failed ? CustomBuildStatus.Failed : CustomBuildStatus.Building,
				Newer = null, Loaded = null, Built = null, Kinds = CustomKinds.Empty,
			};
		}

		var isOutdated = entries.Any(entry => entry.Package.Follow && SourceOf(entry.Package.Id)?.Newest is { } newest && loaded.First(package => IsSame(package.Id, entry.Package.Id)).Version != newest);
		return state with
		{
			Newer = _State.Newer is CustomBuildStatus.Building or CustomBuildStatus.Failed ? _State.Newer
				: isOutdated ? CustomBuildStatus.Ok
				: null,
		};

		bool IsMoved(int index) => !entries[index].IsGlobal && loaded[index].Version != entries[index].Package.Version;
	}

	/// <summary>The profile with the newest versions of what it follows, as after a reload.</summary>
	private LoadedProfile Reloaded(LoadedProfile profile)
	{
		_Global = Newest(_Global);
		return profile.Document.Packages is { } packages
			? profile with { Document = profile.Document with { Packages = Newest([..packages.Where(static package => !package.Global)]) } }
			: profile;

		ImmutableArray<PackageDto> Newest(ImmutableArray<PackageDto> all) =>
			[..all.Select(package => package.Follow && SourceOf(package.Id)?.Newest is { } newest ? package with { Version = newest } : package)];
	}

	// ---- The packages, as the page asks for them --------------------------------------------------

	public ImmutableArray<PackageDto> Global
	{
		get
		{
			lock (_Gate)
			{
				return _Global;
			}
		}
	}

	public void ChangeGlobal(Func<ImmutableArray<PackageDto>, ImmutableArray<PackageDto>> change)
	{
		lock (_Gate)
		{
			_Global = change(_Global);
		}

		ReportSoon();
	}

	public ImmutableArray<PackageDto>? GlobalsOf(string json)
	{
		try
		{
			var document = ProfileJson.Parse(json);
			lock (_Gate)
			{
				ImmutableArray<PackageDto> used =
				[
					..EntriesOf(document).Where(static entry => entry.IsGlobal && entry.Package.Version != PackageDto.NothingBuilt)
						.Select(static entry => new PackageDto { Id = entry.Package.Id, Version = entry.Package.Version, Global = true }),
				];
				return used.IsEmpty ? null : used;
			}
		}
		catch (ProfileException)
		{
			return null;
		}
	}

	public ImmutableArray<LocalPackage> Local()
	{
		lock (_Gate)
		{
			return [.._Local.OrderBy(static package => package.Id, StringComparer.OrdinalIgnoreCase).ThenByDescending(static package => package.Version, PackageVersion.Comparer)];
		}
	}

	/// <summary>The types in the list of the package, or for a source those in <c>created</c>. Else those in <c>kinds</c> that name the package.</summary>
	public ImmutableArray<CustomSchema>? OffersOf(string id, string version)
	{
		lock (_Gate)
		{
			if (!_Local.Exists(package => IsSame(package.Id, id) && IsSame(package.Version, version)))
			{
				return _Agreed.Contains(id) && _OnlineOffers.TryGetValue(id, out var online) ? [..online.Select(schema => schema with { Package = id })] : null;
			}

			ImmutableArray<CustomSchema> types = _Offers.TryGetValue(id, out var listed) ? listed
				: SourceOf(id) is { IsMade: true } ? _Created
				: [.._State.Kinds.Select(static kind => kind.Schema).Where(schema => IsSame(schema.Package ?? _Migrated, id))];
			return types.IsEmpty ? null : [..types.Select(schema => schema with { Package = id })];
		}
	}

	public PackageAbout? AboutOf(string id, string version)
	{
		lock (_Gate)
		{
			return _About.GetValueOrDefault($"{id} {version}");
		}
	}

	/// <summary>What was allowed was downloaded for the build.</summary>
	public bool IsFromFeed(string id, string version)
	{
		lock (_Gate)
		{
			return _Agreed.Contains(id) && _OnlineAbout.ContainsKey(id) && !IsHere(new() { Id = id, Version = version });
		}
	}

	public string Library { get; private set; } = "1.0.0";

	public bool IsNewer(string version, string than) => PackageVersion.Comparer.Compare(version, than) > 0;
	public bool IsDebug(string version) => PackageVersion.NumberOf(version) is not null;

	/// <summary>The texts that nuget.org was asked for, for tests.</summary>
	internal System.Collections.Concurrent.ConcurrentQueue<string> Searched { get; } = new();

	public async Task<ImmutableArray<FoundPackage>> SearchAsync(string text, CancellationToken cancellation)
	{
		Searched.Enqueue(text);
		return [..(await OnlineAsync(online => Fits(online, text), cancellation, withPreviews: true).ConfigureAwait(false)).Select(NuGetFeed.Useful).OfType<FoundPackage>()];
	}

	private static bool Fits((FoundPackage Package, bool HasTag) online, string text) => online.HasTag
		&& text.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => $"{online.Package.Id} {online.Package.About}".Contains(word, StringComparison.OrdinalIgnoreCase));

	public async Task<FoundPackage?> FindAsync(string id, CancellationToken cancellation) =>
		(await OnlineAsync(online => IsSame(online.Package.Id, id), cancellation, withPreviews: false).ConfigureAwait(false)).FirstOrDefault();

	/// <summary>The packages that nuget.org was asked about, for tests.</summary>
	internal System.Collections.Concurrent.ConcurrentQueue<string> Looked { get; } = new();

	public async Task<FoundPackage?> LookAsync(string id, CancellationToken cancellation)
	{
		Looked.Enqueue(id);
		return (await OnlineAsync(online => IsSame(online.Package.Id, id), cancellation, withPreviews: true).ConfigureAwait(false)).FirstOrDefault();
	}

	/// <summary>All versions say the same.</summary>
	public Task<PackageAbout?> AboutAsync(string id, string version, CancellationToken cancellation)
	{
		lock (_Gate)
		{
			return Task.FromResult(_OnlineAbout.GetValueOrDefault(id));
		}
	}

	public async Task<bool> HasVersionAsync(string id, string version, CancellationToken cancellation) =>
		(await OnlineAsync(online => IsSame(online.Package.Id, id), cancellation, withPreviews: true).ConfigureAwait(false)).FirstOrDefault() is { } found
		&& found.Versions.Contains(version, StringComparer.OrdinalIgnoreCase);

	/// <summary>See <see cref="EditorServices.PackageFolder"/>. The folder is made up as well.</summary>
	public string? FolderOf(string id, string version)
	{
		lock (_Gate)
		{
			return IsHere(new() { Id = id, Version = version }) ? "packages" : null;
		}
	}

	private async Task<ImmutableArray<FoundPackage>> OnlineAsync(Func<(FoundPackage Package, bool HasTag), bool> fits, CancellationToken cancellation, bool withPreviews)
	{
		await Task.Delay(_Interval, cancellation).ConfigureAwait(false);
		lock (_Gate)
		{
			return _IsOffline ? throw Refused("feed.unavailable", "nuget.org doesn’t answer.") :
			[
				.._Online.Where(fits).Select(online => withPreviews ? online.Package : online.Package with { Versions = [..online.Package.Versions.Where(static version => !PackageLook.IsPreview(version))] })
					.Where(static package => !package.Versions.IsEmpty),
			];
		}
	}

	public bool IsAllowed(string id, string version)
	{
		lock (_Gate)
		{
			return !_NotAllowed.Contains(id) || _Agreed.Contains(id);
		}
	}

	/// <summary>Only the name of the file counts, unless there really is one, as after the page has sent it.</summary>
	public PackageDto ReadFile(string path, string? name = null) => File.Exists(path) ? PackageFiles.ReadFile(path, name) :
		PackageVersion.FileName().Match(Path.GetFileName(path)) is { Success: true } parts && Path.IsPathFullyQualified(path)
			? new() { Id = parts.Groups["id"].Value, Version = parts.Groups["version"].Value }
			: throw Refused("package.file", "Choose a .nupkg file on this PC.");

	/// <summary>Nothing is copied.</summary>
	public LocalPackage AddFile(string path, string? name = null)
	{
		var file = ReadFile(path, name);
		lock (_Gate)
		{
			if (_Local.Find(package => IsSame(package.Id, file.Id) && IsSame(package.Version, file.Version)) is { } known)
			{
				return known;
			}

			var added = new LocalPackage { Id = file.Id, Version = file.Version, At = DateTimeOffset.UtcNow };
			_Local.Add(added);
			ReportSoon();
			return added;
		}
	}

	ExtensionSource? IExtensionPackages.Source(string id)
	{
		lock (_Gate)
		{
			if (SourceOf(id) is not { } source)
			{
				return null;
			}

			var ofFile = _State.Newer is { } newer and not CustomBuildStatus.Ok ? newer : _State.Status;
			return new()
			{
				Id = source.Solution.Id, ProjectVersion = source.Solution.Version, Newest = source.Newest,
				Status = !source.Solution.IsTrusted ? null : ofFile == CustomBuildStatus.Ok && source.ReadyAt is not null ? CustomBuildStatus.Building : ofFile,
				Errors = ofFile == CustomBuildStatus.Failed ? _State.Errors : [],
			};
		}
	}

	/// <summary>Only a migration asks for this.</summary>
	async Task<string> IExtensionPackages.BuildAsync(string id, CancellationToken cancellation)
	{
		lock (_Gate)
		{
			_Migrated ??= id;
		}

		try
		{
			while (true)
			{
				lock (_Gate)
				{
					var source = SourceOf(id) ?? throw Refused("extension.unknown", $"There is no code for {id} on this PC.");
					Use(source);
					ThrowIfFailed();
					if (source.Newest is { } version)
					{
						return version;
					}
				}

				await Task.Delay(_Interval, cancellation).ConfigureAwait(false);
			}
		}
		catch
		{
			lock (_Gate)
			{
				_Migrated = null;
			}

			throw;
		}
	}

	public async Task<string> PackAsync(string id, CancellationToken cancellation)
	{
		await Task.Delay(BuildTime, cancellation).ConfigureAwait(false);
		lock (_Gate)
		{
			var source = SourceOf(id) ?? throw Refused("extension.unknown", $"There is no code for {id} on this PC.");
			ThrowIfFailed();
			var version = PackageVersion.Release(source.Solution.Version);
			if (_Local.Exists(package => IsSame(package.Id, id) && IsSame(package.Version, version)))
			{
				throw Refused("package.exists", $"{source.Solution.Id} {version} was packed before. Set a new version in {CustomCodeTemplate.ExtensionsProject}.csproj first.");
			}

			_Local.Add(new() { Id = source.Solution.Id, Version = version, At = DateTimeOffset.UtcNow });
			return version;
		}
	}

	/// <summary>Those that <c>packages</c> names with <c>script</c>, a path, and with <c>scriptState</c>. No file is looked at.</summary>
	private readonly Dictionary<string, PackedScript> _Scripts = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>Nobody watches here.</summary>
	event Action? IExtensionPackages.PackageFilesChanged { add { } remove { } }

	public PackedScript? ScriptOf(string id)
	{
		lock (_Gate)
		{
			return _Scripts.GetValueOrDefault(id);
		}
	}

	public string? WhyNotScript(string id, string path) =>
		!Path.IsPathFullyQualified(path) || !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? "Choose a .cs file on this PC."
		: ScriptOf(id) is { } known && IsSame(known.Path, path) ? null
		: _Code.WhyNot(id);

	/// <summary>A script with "main" in its name has a main program.</summary>
	public async Task<string> PackScriptAsync(string id, string? path, CancellationToken cancellation)
	{
		path ??= ScriptOf(id)?.Path ?? throw Refused("extension.unknown", $"{id} wasn’t made from a script.");
		if (WhyNotScript(id, path) is { } reason)
		{
			throw Refused("package.script", reason);
		}

		await Task.Delay(BuildTime, cancellation).ConfigureAwait(false);
		if (Path.GetFileName(path).Contains("main", StringComparison.OrdinalIgnoreCase))
		{
			throw Refused("package.script", "This script has a main program. Only a script with nothing but classes can be an extension.");
		}

		lock (_Gate)
		{
			var number = _Local.Where(package => IsSame(package.Id, id)).Select(static package => PackageFiles.PatchOf(package.Version, "1.0.")).DefaultIfEmpty().Max() + 1;
			var version = $"1.0.{number.ToString(CultureInfo.InvariantCulture)}";
			_Local.Add(new() { Id = id, Version = version, At = DateTimeOffset.UtcNow });
			_Scripts[id] = new() { Path = path, State = ScriptState.Same };
			_Agreed.Add(id);
			return version;
		}
	}

	private void ThrowIfFailed()
	{
		if (_State.Status == CustomBuildStatus.Failed || _State.Newer == CustomBuildStatus.Failed)
		{
			throw Refused(CustomBuildReport.FailedCode, $"Your own code can’t be built. {_State.Errors.FirstOrDefault()}");
		}
	}

	/// <summary>Not at once, because the page may be in the middle of a request.</summary>
	private void ReportSoon() => _ = Task.Run(Report);

	/// <summary>The folders with code, which exist only here.</summary>
	private sealed class SimulatedCode(SimulatedBuilds builds, ICustomCode real) : ICustomCode
	{
		/// <summary>As they were before <see cref="Convert"/>, by folder.</summary>
		private readonly Dictionary<string, CodeSolution> _Before = [];

		public string FolderOf(string name) => Path.Combine(Path.GetTempPath(), "sharpsticks-simulated", name);

		public ImmutableArray<CodeProgram> Programs()
		{
			lock (builds._Gate)
			{
				return builds._Programs ?? real.Programs();
			}
		}

		public ImmutableArray<CodeSolution> Solutions()
		{
			lock (builds._Gate)
			{
				return [..builds._Sources.Select(static source => source.Solution)];
			}
		}

		public string Suggest(string? name)
		{
			return ExtensionId.Suggest(name, Solutions().Where(static solution => !solution.IsOld).Select(static solution => solution.Id), id => WhyNot(id) is null);
		}

		public string? WhyNot(string id)
		{
			lock (builds._Gate)
			{
				return ExtensionId.WhyNot(id) ?? (builds.SourceOf(id) is not null || builds._Local.Exists(package => IsSame(package.Id, id)) ? "There is an extension with this id already." : null);
			}
		}

		public CodeSolution CreateFrom(string id, ScriptClasses script, bool isCopy) =>
			Change(Create(id).Folder, solution => solution with { Script = new() { Path = script.Path, IsCopy = isCopy } });

		public void TakeScript(CodeSolution solution, ScriptClasses script) =>
			Change(solution.Folder, static solution => solution with { Script = solution.Script! with { State = ScriptState.Same } });

		public CodeSolution Create(string id)
		{
			lock (builds._Gate)
			{
				if (WhyNot(id) is { } reason)
				{
					throw Refused("package.id", reason);
				}

				var solution = new CodeSolution { Id = id, Version = "1.0.0", Folder = FolderOf(id.ToLowerInvariant()), IsTrusted = true };
				builds._Sources.Add(new() { Solution = solution });
				return solution;
			}
		}

		public string? WhyNotClass(string? folder, CustomClassKind kind, string name) => CustomCodeTemplate.WhyNotClass(kind, CustomCode.ClassNameOf(name), null);

		/// <summary>Nothing is written. Whoever checks the page sees here that it would have been.</summary>
		public CustomCodePlace AddClass(string folder, CustomClassKind kind, string name)
		{
			if (WhyNotClass(folder, kind, name) is { } reason)
			{
				throw Refused("custom.class", reason);
			}

			Console.Error.WriteLine($"simulated: add {kind} {CustomCode.ClassNameOf(name)} to {Path.GetFileName(folder)}");
			return new() { File = $"{Path.GetFileName(folder)}/Extensions/{CustomCode.ClassNameOf(name)}.cs" };
		}

		public void Trust(string id, string folder) => Change(folder, static solution => solution with { IsTrusted = true });

		public CodeSolution Convert(string folder, string id)
		{
			lock (builds._Gate)
			{
				var old = builds._Sources.Find(source => source.Solution.IsOld && source.Solution.Folder == folder)?.Solution
				          ?? throw Refused("custom.folder", "This folder has no code that needs an id.");
				if (WhyNot(id) is { } reason)
				{
					throw Refused("package.id", reason);
				}

				_Before[folder] = old;
				return Change(folder, solution => solution with { Id = id, IsOld = false, IsTrusted = true, OldOwner = null });
			}
		}

		public void FinishConversion(CodeSolution solution, string? restore)
		{
			lock (builds._Gate)
			{
				if (_Before.Remove(solution.Folder, out var old) && restore is not null)
				{
					Change(solution.Folder, _ => old);
				}
			}
		}

		public string ReadProject(string folder) => string.Empty;

		public void KeepVersions(string folder)
		{
		}

		/// <summary>Nothing opens. Whoever checks the page sees here that it would have.</summary>
		public string? Open(string folder, string program, CustomCodePlace? place = null)
		{
			Console.Error.WriteLine($"simulated: open {Path.GetFileName(folder)} {place?.File} with {program}");
			return place is not null && program is CodePrograms.Files or CodePrograms.Default ? $"{place?.File}:{place?.Line}" : null;
		}

		private CodeSolution Change(string folder, Func<CodeSolution, CodeSolution> change)
		{
			lock (builds._Gate)
			{
				var source = builds._Sources.Find(source => source.Solution.Folder == folder) ?? throw Refused("custom.folder", "This folder has no code.");
				return source.Solution = change(source.Solution);
			}
		}
	}
}
