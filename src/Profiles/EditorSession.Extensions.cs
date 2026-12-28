using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

// The packages with custom types that a profile or all profiles use: where they come from, in which version, and
// how the user changes that (app design, "The user's code is a package"). The entries of a profile are part of its
// document, so each branch has its own, and a change of one is an edit like any other.
public sealed partial class EditorSession
{
	private const string ProfileScope = "profile";
	private const string GlobalScope = "global";

	private string? Extensions(string type, JsonElement root, long? id)
	{
		if (!type.StartsWith("extensions.", StringComparison.Ordinal))
		{
			return null;
		}

		if (Services.Custom is not { } custom || Services.Builds is not { Packages: { } packages } builds)
		{
			return Error(id, "custom.unavailable", "Extensions can’t be changed from here.");
		}

		return type switch
		{
			"extensions.list" => ListExtensions(custom, builds, packages, root, id),
			"extensions.check" => CheckExtension(custom, root, id),
			"extensions.create" => CreateExtension(custom, root, id),
			"extensions.add" => AddExtension(custom, packages, root, id),
			"extensions.addFile" => AddExtensionFile(packages, root, id),
			"extensions.scope" => ScopeExtension(packages, root, id),
			"extensions.remove" => RemoveExtension(packages, builds, root, id),
			"extensions.pin" => PinExtension(packages, builds, root, id),
			"extensions.follow" => FollowExtension(custom, packages, root, id),
			"extensions.pack" => PackExtension(packages, root, id),
			"extensions.migrate" => MigrateExtension(custom, builds, packages, root, id),
			//TODO: search on nuget.org ({ "text" } gives { "found": [{ "package", "version", "about" }] }), and update to the newest release there ({ "package", "profile" } gives { "version" }).
			"extensions.search" or "extensions.update" => Error(id, "request.unsupported", "SharpSticks can’t look on nuget.org yet."),
			_ => null,
		};
	}

	// ---- The profile's document -----------------------------------------------------------------

	private ImmutableArray<PackageDto> GlobalPackages() => Services.Builds?.Packages?.Global ?? [];

	/// <summary>The branch of the profile that this page shows. The one that runs if it shows another profile.</summary>
	private string BranchShown(string profileId) =>
		Shown is { } shown && ProfileIds.Comparer.Equals(shown.ProfileId, profileId) ? shown.Branch : store.Branches(profileId).Open;

	private string BranchOf(JsonElement root, string profileId) => Text(root, "branch") ?? BranchShown(profileId);

	/// <summary>A branch with its edits, applied or not.</summary>
	private (BranchState State, ProfileDocument Document, string? Base) Current(string profileId, string branch)
	{
		var state = StateOf(store, profileId, branch) ?? throw Refused("profile.unknown", $"There is no profile '{profileId}'.");
		return ReadDraft(store, state) is { } draft ? (state, draft.Document, draft.Base) : (state, state.Read(), null);
	}

	/// <summary>Edits a branch as a page would, so that all pages hear of it, and what runs only changes with an Apply.</summary>
	/// <param name="change">Gets the branch with its edits.</param>
	/// <returns>Whether that changed anything.</returns>
	private bool Change(string profileId, string branch, Func<ProfileDocument, ProfileDocument> change)
	{
		lock (Sessions.Gate)
		{
			Sessions.NoticeFiles(store);
			var (state, before, draftOf) = Current(profileId, branch);
			var after = change(before);
			var text = ProfileJson.Write(after);
			if (text == ProfileJson.Write(before))
			{
				return false;
			}

			// Of its own, so that the page that has asked for it hears of the edit too.
			using var editor = new EditorSession(store, NewToken()) { Services = Services };
			editor._Given[state.Key] = (state.Revision, draftOf ?? HashOf(state.Text));
			using var request = JsonDocument.Parse(
				$$"""{ "profile": {{JsonValue.Create(profileId).ToJsonString()}}, "branch": {{JsonValue.Create(branch).ToJsonString()}}, "baseRevision": {{state.Revision}}, "document": {{text}} }""");
			using var reply = JsonDocument.Parse(editor.SaveDraft(request.RootElement, null));
			if (Text(reply.RootElement, "type") == "error")
			{
				throw Refused(Text(reply.RootElement, "code")!, Text(reply.RootElement, "message")!);
			}
		}

		FollowAgain(profileId, branch);
		return true;
	}

	private bool ChangePackages(string profileId, string branch, Func<ImmutableArray<PackageDto>, ImmutableArray<PackageDto>> change) =>
		Change(profileId, branch, document =>
		{
			var after = change(document.Packages.OrEmpty());
			return document with { Packages = after.IsEmpty ? null : after };
		});

	/// <summary>The pages that show this branch get the state of the code that it has now.</summary>
	private void FollowAgain(string profileId, string branch)
	{
		if (Services.Builds is not { } builds)
		{
			return;
		}

		EditorSession[] showing;
		lock (Sessions.Gate)
		{
			showing = [..Sessions.Others(null).Where(session => session._Follows is { } follows && follows.Branch == branch && ProfileIds.Comparer.Equals(follows.ProfileId, profileId))];
		}

		if (showing.Length == 0)
		{
			return;
		}

		var profile = LoadedProfile.FromDocument(Current(profileId, branch).Document with { Id = profileId }, store.ReadDeviceFile);
		foreach (var session in showing)
		{
			builds.Follow(session, profile);
			session.PushState(profileId, builds.Get(profile));
		}
	}

	/// <summary>The versions that are in use belong into the profile. Goes on by itself.</summary>
	private void SaveMoved(string profileId, string branch, ImmutableArray<PackageDto> moved)
	{
		if (!moved.IsEmpty)
		{
			_ = Task.Run(() =>
			{
				try
				{
					ChangePackages(profileId, branch, packages => Moved(packages, moved));
				}
				catch (ProfileException)
				{
					// The profile or the branch is gone, or can't be written. The next state says it again.
				}
			});
		}
	}

	private static ImmutableArray<PackageDto> Moved(ImmutableArray<PackageDto> packages, ImmutableArray<PackageDto> moved) =>
		[..packages.Select(package => package.Follow && moved.FirstOrDefault(other => other.Is(package.Id)) is { } now ? package with { Version = now.Version } : package)];

	/// <summary>The entries of the profile itself, without those that <see cref="Restored"/> has added.</summary>
	private static ImmutableArray<PackageDto> OwnPackages(ProfileDocument document) => [..document.Packages.OrEmpty().Where(static package => !package.Global)];

	/// <summary>
	/// A kept state of the profile, as it can be used again: with the versions of the packages for all profiles that it ran
	/// with, where these are others now, and with the package of each type that was used before types had one.
	/// </summary>
	/// <param name="profileId">The profile.</param>
	/// <param name="document">The kept text.</param>
	/// <param name="globals">What <see cref="IExtensionPackages.GlobalsOf"/> has said when it was kept.</param>
	internal ProfileDocument Restored(string profileId, ProfileDocument document, ImmutableArray<PackageDto>? globals)
	{
		if (Services.Builds is not { Packages: { } packages } builds || WithCustomCode(document) is null)
		{
			return document;
		}

		try
		{
			var now = packages.Global;
			var own = OwnPackages(document);
			ImmutableArray<PackageDto> others = [..document.Packages.OrEmpty().Where(static package => package.Global)];
			others =
			[
				..others.Concat(globals.OrEmpty().Where(package => !others.Any(other => other.Is(package.Id))))
					.Where(package => !own.Any(other => other.Is(package.Id)) && !now.Any(other => other.Is(package.Id) && other.Version == package.Version))
					.Select(static package => package with { Global = true, Follow = false }),
			];
			ImmutableArray<PackageDto> all = [..own, ..others];
			document = document with { Packages = all.IsEmpty ? null : all };

			// Only the packages of the branch that is shown can say what such an old type is.
			var shown = Current(profileId, BranchShown(profileId)).Document;
			foreach (var types in builds.Get(LoadedProfile.FromDocument(shown, store.ReadDeviceFile)).Kinds.Select(static kind => kind.Schema)
				         .Where(static schema => schema.Package is not null).GroupBy(static schema => schema.Package!, ProfileIds.Comparer))
			{
				var before = ProfileJson.Write(document);
				var named = WithPackage(document, types.Key, [..types]);
				if (ProfileJson.Write(named) == before)
				{
					continue;
				}

				document = named;
				if (!document.Packages.OrEmpty().Any(package => package.Is(types.Key)) && OwnPackages(shown).FirstOrDefault(package => package.Is(types.Key)) is { } entry)
				{
					document = document with { Packages = document.Packages.OrEmpty().Add(entry) };
				}
			}
		}
		catch (ProfileException)
		{
			// The state as it was kept is still better than none.
		}

		return document;
	}

	private static ImmutableArray<PackageDto> With(ImmutableArray<PackageDto> packages, PackageDto package) =>
		packages.Any(known => known.Is(package.Id))
			? [..packages.Select(known => known.Is(package.Id) ? package : known)]
			: packages.Add(package);

	private static ImmutableArray<PackageDto> Without(ImmutableArray<PackageDto> packages, string packageId) =>
		[..packages.Where(package => !package.Is(packageId))];

	private void TellExtensions()
	{
		var message = Message("extensions.changed", null, static _ => { });
		EditorSession[] all;
		lock (Sessions.Gate)
		{
			all = [..Sessions.Others(null)];
		}

		foreach (var session in all)
		{
			session.Push?.Invoke(message);
		}
	}

	// ---- Reading requests -----------------------------------------------------------------------

	private static string PackageId(JsonElement root) => Text(root, "package") is { Length: > 0 } id ? id : throw Invalid("The request needs the id of a package.");

	private static string PathOf(JsonElement root, string name) => Text(root, name) is { Length: > 0 } text ? text : throw Invalid($"The request needs '{name}'.");

	/// <summary>The profile of the request. Null if it is about all profiles.</summary>
	private string? ScopeOf(JsonElement root) => Text(root, "scope") switch
	{
		GlobalScope => null,
		ProfileScope => KnownProfile(root),
		_ => throw Invalid("The scope is global or profile."),
	};

	private string KnownProfile(JsonElement root) =>
		ProfileId(root) is var profileId && store.Read(profileId) is not null ? profileId : throw Refused("profile.unknown", $"There is no profile '{profileId}'.");

	private static bool IsPackageText(string text, string more) =>
		text.Length is > 0 and <= 100 && text.All(c => char.IsAsciiLetterOrDigit(c) || more.Contains(c));

	// ---- The list -------------------------------------------------------------------------------

	private string ListExtensions(ICustomCode custom, ICustomBuilds builds, IExtensionPackages packages, JsonElement root, long? id)
	{
		var profileId = KnownProfile(root);
		var profile = NamedProfile(root);
		var state = builds.Get(profile);
		var own = OwnPackages(profile.Document);
		var entries = own.Select(static package => (Package: package, IsGlobal: false))
			.Concat(packages.Global.Where(package => !own.Any(other => other.Is(package.Id))).Select(static package => (Package: package, IsGlobal: true))).ToArray();
		var local = packages.Local();
		var solutions = custom.Solutions();
		var json = ProfileJson.Write(profile.Document);
		return Reply(id, reply =>
		{
			reply.WriteString("profile", profileId);
			reply.WriteStartArray("extensions");
			foreach (var (package, isGlobal) in entries)
			{
				var solution = SolutionOf(custom, package.Id);
				var source = solution is null ? null : packages.Source(package.Id);
				var versions = local.Where(known => package.Is(known.Id)).ToArray();
				var types = TypesOf(state.Kinds, package.Id);
				var loaded = state.Loaded?.Packages.FirstOrDefault(other => other.Is(package.Id))?.Version ?? package.Version;
				reply.WriteStartObject();
				reply.WriteString("package", solution?.Id ?? package.Id);
				reply.WriteString("scope", isGlobal ? GlobalScope : ProfileScope);
				reply.WriteBoolean("follow", package.Follow);
				if (isGlobal && profile.Document.Packages.OrEmpty().Any(other => other.Global && other.Is(package.Id)))
				{
					// The version is that of a restored state, until a reload.
					reply.WriteBoolean("restored", true);
				}

				// Null before the first good build.
				reply.WriteString("version", loaded == PackageDto.NothingBuilt ? null : loaded);
				reply.WriteString("newest", source?.Newest ?? versions.FirstOrDefault()?.Version);
				reply.WriteString("origin", solution is not null ? "source" : versions.Length > 0 ? "file" : "nuget");
				reply.WriteString("state", state.PackagesToAgree.Any(other => other.Is(package.Id)) ? "agree"
					: package.Follow && source is not null ? Name(source.Status ?? CustomBuildStatus.None)
					: "ok");
				WriteErrors(reply, package.Follow && source is not null ? source.Errors : []);
				if (solution is not null)
				{
					reply.WriteString("folder", Path.GetFileName(solution.Folder));
					reply.WriteString("projectVersion", source?.ProjectVersion ?? solution.Version);
				}

				WriteVersions(reply, versions);
				reply.WriteStartArray("offers");
				foreach (var type in types)
				{
					reply.WriteStartObject();
					reply.WriteString("type", type.Type);
					reply.WriteString("category", type.Category);
					reply.WriteEndObject();
				}

				reply.WriteEndArray();
				reply.WriteStartArray("uses");
				foreach (var path in UsesIn(json, package.Id, types))
				{
					reply.WriteStringValue(path);
				}

				reply.WriteEndArray();
				reply.WriteEndObject();
			}

			reply.WriteEndArray();
			reply.WriteStartArray("available");
			var others = solutions.Where(static solution => !solution.IsOld).Select(static solution => solution.Id).Concat(local.Select(static package => package.Id))
				.Distinct(ProfileIds.Comparer).Where(name => !entries.Any(entry => entry.Package.Is(name))).Order(ProfileIds.Comparer);
			foreach (var name in others)
			{
				reply.WriteStartObject();
				reply.WriteString("package", name);
				reply.WriteString("origin", solutions.Any(solution => !solution.IsOld && ProfileIds.Comparer.Equals(solution.Id, name)) ? "source" : "file");
				WriteVersions(reply, [..local.Where(package => ProfileIds.Comparer.Equals(package.Id, name))]);
				reply.WriteEndObject();
			}

			reply.WriteEndArray();
			// Code from before it was packages. It needs an id before it can be built again.
			reply.WriteStartArray("migrate");
			foreach (var solution in solutions.Where(solution => solution.IsOld && (solution.OldOwner is not { } owner || ProfileIds.Comparer.Equals(owner, profileId))))
			{
				reply.WriteStartObject();
				reply.WriteString("folder", Path.GetFileName(solution.Folder));
				reply.WriteString("package", solution.Id);
				reply.WriteString("scope", solution.OldOwner is null ? GlobalScope : ProfileScope);
				reply.WriteEndObject();
			}

			reply.WriteEndArray();
			reply.WriteString("suggested", custom.Suggest(NameOf(profileId)));
			WritePrograms(reply, custom.Programs());
		});
	}

	private static void WriteVersions(Utf8JsonWriter json, LocalPackage[] versions)
	{
		json.WriteStartArray("versions");
		foreach (var version in versions)
		{
			json.WriteStartObject();
			json.WriteString("version", version.Version);
			json.WriteString("at", version.At);
			json.WriteString("kind", version.IsDebug ? "debug" : "release");
			json.WriteEndObject();
		}

		json.WriteEndArray();
	}

	private static ImmutableArray<CustomSchema> TypesOf(CustomKinds kinds, string packageId) =>
		[..kinds.Select(static kind => kind.Schema).Where(schema => ProfileIds.Comparer.Equals(schema.Package, packageId))];

	/// <summary>Where a profile uses something of a package, as in <see cref="ProfileProblem.Path"/>.</summary>
	/// <param name="types">Entries can also name only one of these, without the package.</param>
	private static ImmutableArray<string> UsesIn(string json, string packageId, ImmutableArray<CustomSchema> types)
	{
		var uses = ImmutableArray.CreateBuilder<string>();
		using var document = JsonDocument.Parse(json);
		foreach (var part in document.RootElement.EnumerateObject().Where(static part => part.Name is not ("packages" or "ui")))
		{
			Look(part.Value, part.Name);
		}

		return uses.ToImmutable();

		void Look(JsonElement element, string path)
		{
			if (element.ValueKind == JsonValueKind.Array)
			{
				var index = 0;
				foreach (var item in element.EnumerateArray())
				{
					Look(item, $"{path}[{index++}]");
				}
			}
			else if (element.ValueKind == JsonValueKind.Object)
			{
				if (Text(element, "type") is { } type
				    && (Text(element, "package") is { } package ? ProfileIds.Comparer.Equals(package, packageId) : types.Any(known => known.Type == type)))
				{
					uses.Add(path);
				}

				foreach (var property in element.EnumerateObject())
				{
					Look(property.Value, $"{path}.{property.Name}");
				}
			}
		}
	}

	// ---- Changing it ----------------------------------------------------------------------------

	/// <summary>With <c>package</c>, why no new extension can have this id. With <c>name</c>, an id that can be used.</summary>
	private static string CheckExtension(ICustomCode custom, JsonElement root, long? id) => Reply(id, json =>
	{
		if (Text(root, "package") is { } package)
		{
			json.WriteString("problem", custom.WhyNot(package));
		}

		if (Text(root, "name") is { } name)
		{
			json.WriteString("suggested", custom.Suggest(name));
		}
	});

	private string CreateExtension(ICustomCode custom, JsonElement root, long? id)
	{
		var packageId = PackageId(root);
		var profileId = ScopeOf(root);
		// Checked before anything is created.
		var program = Text(root, "with") is null ? null : Program(custom, root);
		var solution = CreateExtension(custom, packageId, profileId, profileId is null ? null : BranchOf(root, profileId));
		if (program is not null)
		{
			custom.Open(solution.Folder, program);
		}

		return Reply(id, json =>
		{
			json.WriteString("package", solution.Id);
			json.WriteString("folder", solution.Folder);
		});
	}

	/// <summary>Creates the code for a package, and has it used.</summary>
	/// <param name="profileId">Null for all profiles.</param>
	private CodeSolution CreateExtension(ICustomCode custom, string packageId, string? profileId, string? branch = null)
	{
		var solution = custom.Create(packageId);
		Use(new() { Id = solution.Id, Version = PackageDto.NothingBuilt, Follow = true }, profileId, branch);
		return solution;
	}

	private void Use(PackageDto package, string? profileId, string? branch)
	{
		if (profileId is null)
		{
			Services.Builds?.Packages?.ChangeGlobal(all => With(all, package));
		}
		else
		{
			ChangePackages(profileId, branch ?? BranchShown(profileId), all => With(all, package));
		}

		TellExtensions();
	}

	/// <summary>Adds a package that is here or on nuget.org. The user's own code is followed unless a version is given.</summary>
	private string AddExtension(ICustomCode custom, IExtensionPackages packages, JsonElement root, long? id)
	{
		var packageId = PackageId(root);
		var profileId = ScopeOf(root);
		var solution = SolutionOf(custom, packageId);
		var version = Text(root, "version");
		var package = version is null && solution is not null
			? new PackageDto { Id = solution.Id, Version = packages.Source(packageId)?.Newest ?? PackageDto.NothingBuilt, Follow = true }
			: new PackageDto
			{
				Id = packageId,
				Version = version ?? packages.Local().FirstOrDefault(known => ProfileIds.Comparer.Equals(known.Id, packageId))?.Version
					?? throw Refused("package.missing", $"There is no package {packageId} on this PC."),
			};
		return Added(package, profileId, root, id);
	}

	private string AddExtensionFile(IExtensionPackages packages, JsonElement root, long? id)
	{
		var profileId = ScopeOf(root);
		var file = packages.AddFile(PathOf(root, "path"));
		return Added(new() { Id = file.Id, Version = file.Version }, profileId, root, id);
	}

	private string Added(PackageDto package, string? profileId, JsonElement root, long? id)
	{
		if (!IsPackageText(package.Id, "._-") || !IsPackageText(package.Version, ".-+") || !char.IsAsciiDigit(package.Version[0]))
		{
			throw Refused("package.id", "This is not a package with one exact version.");
		}

		Use(package, profileId, profileId is null ? null : BranchOf(root, profileId));
		return ReplyVersion(id, package);
	}

	private static string ReplyVersion(long? id, PackageDto package) => Reply(id, json =>
	{
		json.WriteString("package", package.Id);
		json.WriteString("version", package.Version == PackageDto.NothingBuilt ? null : package.Version);
		json.WriteBoolean("follow", package.Follow);
	});

	/// <summary>
	/// Gives a package to all profiles, or takes it back to one. Every other profile that uses it gets an entry of its
	/// own then, so that none of them breaks.
	/// </summary>
	private string ScopeExtension(IExtensionPackages packages, JsonElement root, long? id)
	{
		var packageId = PackageId(root);
		var isGlobal = ScopeOf(root) is null;
		var profileId = KnownProfile(root);
		var branch = BranchOf(root, profileId);
		var own = OwnPackages(Current(profileId, branch).Document).FirstOrDefault(package => package.Is(packageId));
		var shared = packages.Global.FirstOrDefault(package => package.Is(packageId));
		if (isGlobal)
		{
			if ((own ?? shared) is not { } package)
			{
				throw UnknownExtension(packageId);
			}

			// The other branches and profiles keep an entry of their own, which wins.
			packages.ChangeGlobal(all => With(all, package));
			ChangePackages(profileId, branch, all => Without(all, packageId));
		}
		else
		{
			if (shared is null)
			{
				throw own is null ? UnknownExtension(packageId) : Refused("extension.scope", $"Only this profile has {packageId} already.");
			}

			foreach (var use in GlobalUses(packageId))
			{
				ChangePackages(use.ProfileId, use.Branch, OfItsOwn);
			}

			ChangePackages(profileId, branch, OfItsOwn);
			packages.ChangeGlobal(all => Without(all, packageId));
		}

		TellExtensions();
		return Reply(id, static _ => { });

		ImmutableArray<PackageDto> OfItsOwn(ImmutableArray<PackageDto> all) => all.Any(package => !package.Global && package.Is(packageId)) ? all : With(all, shared);
	}

	private static ProfileException UnknownExtension(string packageId) => Refused("extension.unknown", $"{packageId} is not in the list.");

	private sealed record ExtensionUse(string ProfileId, string Name, string Branch, string BranchName, ImmutableArray<string> Paths);

	/// <summary>The branches of all profiles that use a package without an entry of their own.</summary>
	private ImmutableArray<ExtensionUse> GlobalUses(string packageId)
	{
		var uses = ImmutableArray.CreateBuilder<ExtensionUse>();
		foreach (var profile in store.List())
		{
			foreach (var branch in store.Branches(profile.Id).Branches)
			{
				try
				{
					var (state, document, draftOf) = Current(profile.Id, branch.Id);
					// What is applied can run, whatever the edits say.
					ProfileDocument[] documents = draftOf is null ? [document] : [document, state.Read()];
					var paths = documents.Where(one => !OwnPackages(one).Any(package => package.Is(packageId)))
						.SelectMany(one => UsesIn(ProfileJson.Write(one), packageId, KnownTypes(packageId))).Distinct().ToImmutableArray();
					if (!paths.IsEmpty)
					{
						uses.Add(new(profile.Id, profile.Name, branch.Id, branch.Name, paths));
					}
				}
				catch (ProfileException)
				{
					// One that can't be read uses nothing as long as that is so.
				}
			}
		}

		return uses.ToImmutable();
	}

	/// <summary>The types of a package, as far as the code of the profile that the page shows has them.</summary>
	private ImmutableArray<CustomSchema> KnownTypes(string packageId)
	{
		if (Services.Builds is not { } builds || _Follows is not { } follows)
		{
			return [];
		}

		return TypesOf(builds.Get(LoadedProfile.FromDocument(Current(follows.ProfileId, follows.Branch).Document, store.ReadDeviceFile)).Kinds, packageId);
	}

	/// <summary>Takes a package out of the list. Its code and its files stay.</summary>
	private string RemoveExtension(IExtensionPackages packages, ICustomBuilds builds, JsonElement root, long? id)
	{
		var packageId = PackageId(root);
		var profileId = ScopeOf(root);
		if (profileId is null)
		{
			if (!packages.Global.Any(package => package.Is(packageId)))
			{
				throw UnknownExtension(packageId);
			}

			if (GlobalUses(packageId) is { IsEmpty: false } uses)
			{
				return StillUsed(id, packageId, uses);
			}

			packages.ChangeGlobal(all => Without(all, packageId));
		}
		else
		{
			var branch = BranchOf(root, profileId);
			var document = Current(profileId, branch).Document;
			if (!OwnPackages(document).Any(package => package.Is(packageId)))
			{
				throw UnknownExtension(packageId);
			}

			// If all profiles have it, this one just goes over to theirs.
			var types = TypesOf(builds.Get(LoadedProfile.FromDocument(document, store.ReadDeviceFile)).Kinds, packageId);
			if (!packages.Global.Any(package => package.Is(packageId)) && UsesIn(ProfileJson.Write(document), packageId, types) is { IsEmpty: false } paths)
			{
				var branchName = store.Branches(profileId).Find(branch)?.Name ?? branch;
				return StillUsed(id, packageId, [new(profileId, NameOf(profileId) ?? profileId, branch, branchName, paths)]);
			}

			ChangePackages(profileId, branch, all => Without(all, packageId));
		}

		TellExtensions();
		return Reply(id, static _ => { });
	}

	private static string StillUsed(long? id, string packageId, ImmutableArray<ExtensionUse> uses) => Message("error", id, json =>
	{
		json.WriteString("code", "extension.used");
		json.WriteString("message", $"{packageId} is still used by {string.Join(", ", uses.Select(static use => use.Name).Distinct())}.");
		json.WriteStartArray("uses");
		foreach (var use in uses)
		{
			json.WriteStartObject();
			json.WriteString("profile", use.ProfileId);
			json.WriteString("name", use.Name);
			json.WriteString("branch", use.Branch);
			json.WriteString("branchName", use.BranchName);
			json.WriteStartArray("paths");
			foreach (var path in use.Paths)
			{
				json.WriteStringValue(path);
			}

			json.WriteEndArray();
			json.WriteEndObject();
		}

		json.WriteEndArray();
		WriteProblems(json, []);
	});

	// ---- Versions -------------------------------------------------------------------------------

	/// <summary>
	/// Stays with one version until the user changes that. With the scope <c>profile</c>, a package of all profiles gets
	/// an entry on this branch.
	/// </summary>
	private string PinExtension(IExtensionPackages packages, ICustomBuilds builds, JsonElement root, long? id)
	{
		var (package, profileId, branch, isOwn) = Listed(packages, root);
		var document = Current(profileId, branch).Document;
		// What is in use can be newer than the entry for a moment.
		var version = Text(root, "version")
		              ?? builds.Get(LoadedProfile.FromDocument(document, store.ReadDeviceFile)).Loaded?.Packages.FirstOrDefault(other => other.Is(package.Id))?.Version
		              ?? package.Version;
		if (version == PackageDto.NothingBuilt)
		{
			throw Refused("package.missing", $"There is no version of {package.Id} yet.");
		}

		if (version != package.Version && !packages.Local().Any(known => package.Is(known.Id) && ProfileIds.Comparer.Equals(known.Version, version)))
		{
			throw Refused("package.missing", $"{package.Id} {version} is not on this PC.");
		}

		return Changed(package with { Version = version, Follow = false }, isOwn || Text(root, "scope") == ProfileScope, profileId, branch, id);
	}

	/// <summary>Goes on with the newest version, which is loaded with the next custom.reload.</summary>
	private string FollowExtension(ICustomCode custom, IExtensionPackages packages, JsonElement root, long? id)
	{
		var (package, profileId, branch, isOwn) = Listed(packages, root);
		if (SolutionOf(custom, package.Id) is null)
		{
			throw Refused("extension.unknown", $"There is no code for '{package.Id}' on this PC, so it has no newer versions.");
		}

		return Changed(package with { Follow = true }, isOwn || Text(root, "scope") == ProfileScope, profileId, branch, id);
	}

	private (PackageDto Package, string ProfileId, string Branch, bool IsOwn) Listed(IExtensionPackages packages, JsonElement root)
	{
		var packageId = PackageId(root);
		var profileId = KnownProfile(root);
		var branch = BranchOf(root, profileId);
		var own = OwnPackages(Current(profileId, branch).Document).FirstOrDefault(package => package.Is(packageId));
		return (own ?? packages.Global.FirstOrDefault(package => package.Is(packageId)) ?? throw UnknownExtension(packageId), profileId, branch, own is not null);
	}

	private string Changed(PackageDto package, bool isOwn, string profileId, string branch, long? id)
	{
		if (!isOwn)
		{
			// What the user has chosen now counts here too, not the version of a restored state.
			ChangePackages(profileId, branch, all => [..all.Where(other => !other.Global || !other.Is(package.Id))]);
		}

		Use(package, isOwn ? profileId : null, branch);
		return ReplyVersion(id, package);
	}

	private string PackExtension(IExtensionPackages packages, JsonElement root, long? id)
	{
		var packageId = PackageId(root);
		return Later(id, async cancellation =>
		{
			var version = await packages.PackAsync(packageId, cancellation).ConfigureAwait(false);
			TellExtensions();
			return ReplyVersion(id, new() { Id = packageId, Version = version });
		});
	}

	// ---- Code from before it was packages -------------------------------------------------------

	/// <summary>
	/// Gives the code an id, packs it, and names the package wherever its types are used. If the code doesn't build,
	/// everything is as before.
	/// </summary>
	/// <remarks>Kept versions of the profile stay as they are. <see cref="Restored"/> names the package in them.</remarks>
	private string MigrateExtension(ICustomCode custom, ICustomBuilds builds, IExtensionPackages packages, JsonElement root, long? id)
	{
		var packageId = PackageId(root);
		var profileId = KnownProfile(root);
		var folder = PathOf(root, "folder");
		var old = custom.Solutions().FirstOrDefault(solution => solution.IsOld && ProfileIds.Comparer.Equals(Path.GetFileName(solution.Folder), folder))
		          ?? throw Refused("custom.folder", "This folder has no code that needs an id.");
		if (old.OldOwner is { } owner && !ProfileIds.Comparer.Equals(owner, profileId))
		{
			throw Refused("custom.folder", "This code belongs to another profile.");
		}

		return Later(id, async cancellation => ReplyVersion(id, await MigrateAsync(custom, builds, packages, old, packageId, profileId, cancellation).ConfigureAwait(false)));
	}

	/// <summary>
	/// For a page that doesn't know extensions.migrate: it gets old code in <c>packagesToAgree</c>, with the name of its
	/// assembly as the id, and allowing that is the answer to the question.
	/// </summary>
	/// <returns>Null if there is no old code among them.</returns>
	//TODO: remove it, and the part of CustomBuilds that puts them in, once the page asks for the id.
	private string? AgreeToOld(ICustomBuilds builds, ImmutableArray<PackageDto> agreed, JsonElement root, long? id)
	{
		if (Services.Custom is not { } custom || builds.Packages is not { } packages)
		{
			return null;
		}

		var profileId = KnownProfile(root);
		ImmutableArray<CodeSolution> old =
		[
			..custom.Solutions().Where(solution => solution.IsOld && (solution.OldOwner is not { } owner || ProfileIds.Comparer.Equals(owner, profileId))
			                                                      && agreed.Any(package => package.Version == CustomBuildState.SourceVersion && package.Is(solution.Id))),
		];
		if (old.IsEmpty)
		{
			return null;
		}

		return Later(id, async cancellation =>
		{
			builds.Agree([..agreed.Where(package => !old.Any(solution => package.Is(solution.Id)))]);
			foreach (var solution in old)
			{
				await MigrateAsync(custom, builds, packages, solution, solution.Id, profileId, cancellation).ConfigureAwait(false);
			}

			return Reply(id, static _ => { });
		});
	}

	private async Task<PackageDto> MigrateAsync(ICustomCode custom, ICustomBuilds builds, IExtensionPackages packages, CodeSolution old, string packageId, string profileId,
		CancellationToken cancellation)
	{
		var before = custom.ReadProject(old.Folder);
		var solution = custom.Convert(old.Folder, packageId);
		PackageDto package;
		ImmutableArray<CustomSchema> types;
		try
		{
			package = new() { Id = solution.Id, Version = await packages.BuildAsync(solution.Id, cancellation).ConfigureAwait(false), Follow = true };
			var alone = new ProfileDocument { FormatVersion = ProfileDocument.CurrentFormatVersion, Id = profileId, Packages = [package] };
			types = TypesOf((await builds.BuildAsync(LoadedProfile.FromDocument(alone), cancellation).ConfigureAwait(false)).Kinds, solution.Id);
		}
		catch
		{
			custom.FinishConversion(solution, before);
			throw;
		}

		custom.FinishConversion(solution, null);
		if (old.OldOwner is null)
		{
			packages.ChangeGlobal(all => With(all, package));
			foreach (var profile in store.List())
			{
				Fill(profile.Id, static document => document);
			}
		}
		else
		{
			Fill(profileId, document => document with { Packages = With(document.Packages.OrEmpty(), package) });
		}

		TellExtensions();
		return package;

		void Fill(string filled, Func<ProfileDocument, ProfileDocument> change)
		{
			foreach (var branch in store.Branches(filled).Branches)
			{
				try
				{
					Change(filled, branch.Id, document => WithPackage(change(document), solution.Id, types));
				}
				catch (ProfileException) when (old.OldOwner is null)
				{
					// Another profile that can't be read. The user sees its unknown types once it can be.
				}
			}
		}
	}

	/// <summary>Names the package at each use of one of its types that has none.</summary>
	private static ProfileDocument WithPackage(ProfileDocument document, string packageId, ImmutableArray<CustomSchema> types)
	{
		var json = JsonNode.Parse(ProfileJson.Write(document))!;
		Fill(json);
		return ProfileJson.Parse(json.ToJsonString());

		void Fill(JsonNode? node)
		{
			switch (node)
			{
				case JsonArray array:
					foreach (var item in array)
					{
						Fill(item);
					}

					break;
				case JsonObject entry:
					if (!entry.ContainsKey("package") && entry["type"] is JsonValue value && value.TryGetValue(out string? type) && types.Any(known => known.Type == type))
					{
						entry["package"] = packageId;
					}

					foreach (var (_, item) in entry.ToArray())
					{
						Fill(item);
					}

					break;
			}
		}
	}
}
