using System.Collections.Immutable;
using System.Security.Cryptography;
using SharpSticks.Profiles;

namespace SharpSticks.App;

// The branches of a profile and what is known of its versions: the file branches.json next to these (library design, section 6c).
internal sealed partial class ProfileStore
{
	/// <summary>How many versions stay is one of them.</summary>
	public HostSettingsFile Settings { get; } = new(catalog);

	private string BranchesPath(string profileId) => Path.Combine(VersionFolder(profileId), "branches.json");

	public BranchList Branches(string profileId)
	{
		try
		{
			lock (_Gate)
			{
				return ReadBranches(profileId);
			}
		}
		catch (ProfileException)
		{
			// The profile itself is not affected. Whoever wants to change the branches gets the error.
			return BranchList.Default;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return BranchList.Default;
		}
	}

	public BranchList DescribedBranches(string profileId)
	{
		var known = Branches(profileId);
		if (Undescribed(known, Names(profileId)).IsEmpty)
		{
			return known;
		}

		try
		{
			return Change(profileId, _ =>
			{
				var list = Describe(profileId, ReadBranches(profileId));
				WriteBranches(profileId, list);
				return list;
			});
		}
		catch (ProfileException)
		{
			// The versions can be used without it. The next list tries it again.
			return known;
		}
	}

	/// <summary>
	/// Those that don't say yet what they changed, with the version that is listed before each. They are from an older app, or that one is
	/// another one since some were deleted or merged.
	/// </summary>
	private static ImmutableArray<(string Version, string? Before)> Undescribed(BranchList list, IReadOnlyCollection<string> names) =>
	[
		..names.Where(version => !list.IsDropped(version)).Order(StringComparer.Ordinal)
			.Select(version => (Version: version, Before: list.Listed(list.InfoOf(version, names).Parent, names)))
			.Where(item => list.Versions.GetValueOrDefault(item.Version) is var info && (item.Before is null ? info?.About is not null : info?.AboutSince != item.Before)),
	];

	private BranchList Describe(string profileId, BranchList list)
	{
		var names = Names(profileId);
		// Mostly, the one before is the one that was read last.
		(string? Version, ProfileDocument? Document) last = default;
		var versions = list.Versions.ToBuilder();
		foreach (var (version, before) in Undescribed(list, names))
		{
			var one = before is null ? null : before == last.Version ? last.Document : Read(before);
			last = (version, before is null ? null : Read(version));
			versions[version] = list.InfoOf(version, names) with { AboutSince = before, About = one is null || last.Document is null ? null : VersionText.About(one, last.Document) };
		}

		return list with { Versions = versions.ToImmutable() };

		ProfileDocument? Read(string version)
		{
			try
			{
				return ProfileJson.Parse(File.ReadAllText(VersionPath(profileId, version)));
			}
			catch (ProfileException)
			{
				// Broken by hand. It just doesn't say what is new in it.
				return null;
			}
		}
	}

	public string? ReadBranch(string profileId, string branch)
	{
		var list = Branches(profileId);
		if (branch == list.Open)
		{
			return Read(profileId);
		}

		return list.Find(branch)?.State is { } state && StoredVersion.Parse(state) is { } version ? ReadVersion(profileId, version) : null;
	}

	public string CreateBranch(string profileId, string source, string name, string start, string? id = null) => Change(profileId, path =>
	{
		var list = ReadBranches(profileId);
		if (list.Find(source) is null)
		{
			throw NoBranch(source);
		}

		Directory.CreateDirectory(VersionFolder(profileId));
		list = KeepOldState(profileId, path, list);
		var from = list.Find(source)!.State!;
		if (File.ReadAllText(VersionPath(profileId, from)) != start)
		{
			from = NewVersion(profileId);
			list = Keep(profileId, list, from, source, start, VersionInfo.BranchPoint);
		}

		return AddBranch(profileId, list, name, from, id);
	});

	public string CreateBranch(string profileId, StoredVersion from, string name, string? id = null) => Change(profileId, path =>
	{
		// What runs needs a version before there is a second branch, or it would be lost when that one is applied.
		return AddBranch(profileId, KeepOldState(profileId, path, ListWith(profileId, from)), name, from.Version, id);
	});

	private string AddBranch(string profileId, BranchList list, string name, string from, string? id)
	{
		id ??= "b-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
		var free = name;
		for (var number = 2; list.Branches.Any(branch => string.Equals(branch.Name, free, StringComparison.OrdinalIgnoreCase)); number++)
		{
			free = $"{name} {number}";
		}

		WriteBranches(profileId, list with { Branches = [..list.Branches, new() { Id = id, Name = free, From = from }] });
		return id;
	}

	public void RenameBranch(string profileId, string branch, string name) => Change(profileId, _ =>
	{
		var list = ReadBranches(profileId);
		WriteBranches(profileId, list.With((list.Find(branch) ?? throw NoBranch(branch)) with { Name = name }));
		return true;
	});

	public void DeleteBranch(string profileId, string branch) => Change(profileId, _ =>
	{
		var list = ReadBranches(profileId);
		var removed = list.Find(branch) ?? throw NoBranch(branch);
		if (branch == list.Open)
		{
			throw BranchList.Error("branch.open", $"“{removed.Name}” is the branch that runs. Apply another one first.");
		}

		if (list.Branches.FirstOrDefault(other => other.From is { } from && list.BranchOf(from) == branch) is { } child)
		{
			throw BranchList.Error("branch.start", $"“{child.Name}” starts from “{removed.Name}”.");
		}

		// Where it began is of no use without it, unless another branch began there too. Versions with a name or a note stay in the list.
		var names = Names(profileId);
		var gone = names.Where(version => list.BranchOf(version) == branch && list.Versions.GetValueOrDefault(version) is not { IsKeptByUser: true }).ToHashSet();
		if (removed.From is { } start && list.Versions.GetValueOrDefault(start)?.Kind == VersionInfo.BranchPoint
		    && !list.Branches.Any(other => other != removed && other.From == start))
		{
			gone.Add(start);
		}

		// The list first: files that stay behind do no harm, but a list that names missing ones does.
		WriteBranches(profileId, list.Without(gone, names) with { Branches = list.Branches.Remove(removed) });
		File.Delete(DraftPath(profileId, branch));
		foreach (var version in gone)
		{
			File.Delete(VersionPath(profileId, version));
		}

		VersionsGone?.Invoke(profileId);
		return true;
	});

	public StoredVersion KeepVersion(string profileId, string branch, string json, string? name) => Change(profileId, _ =>
	{
		Directory.CreateDirectory(VersionFolder(profileId));
		var list = ReadBranches(profileId);
		if (list.Find(branch) is null)
		{
			throw NoBranch(branch);
		}

		var version = NewVersion(profileId);
		WriteBranches(profileId, Keep(profileId, list, version, branch, json, VersionInfo.Automatic, name));
		Thin(profileId);
		return StoredVersion.Parse(version)!;
	});

	public StoredVersion KeepImport(string profileId, string branch, string json, string script, string name) => Change(profileId, _ =>
	{
		Directory.CreateDirectory(VersionFolder(profileId));
		var list = ReadBranches(profileId);
		var on = list.Find(branch) ?? throw NoBranch(branch);
		var version = NewVersion(profileId);
		list = Keep(profileId, list, version, branch, json, VersionInfo.Automatic, name);
		list = list with { Versions = list.Versions.SetItem(version, list.Versions[version] with { Import = script }) };

		// The branch that runs has its state in the profile's own file.
		WriteBranches(profileId, branch == list.Open ? list : list.With(on with { Applied = version, Import = script }));
		return StoredVersion.Parse(version)!;
	});

	public void NameVersion(string profileId, StoredVersion version, string? name) => ChangeInfo(profileId, version, info => info with { Name = name });

	public void NoteVersion(string profileId, StoredVersion version, string? note) => ChangeInfo(profileId, version, info => info with { Note = note });

	private void ChangeInfo(string profileId, StoredVersion version, Func<VersionInfo, VersionInfo> change) => Change(profileId, _ =>
	{
		var list = ListWith(profileId, version);
		WriteBranches(profileId, list with { Versions = list.Versions.SetItem(version.Version, change(list.InfoOf(version.Version, Names(profileId)))) });
		return true;
	});

	public void NoteMerge(string profileId, StoredVersion into, StoredVersion from) => Change(profileId, _ =>
	{
		ListWith(profileId, from);
		var list = ListWith(profileId, into);
		WriteBranches(profileId, list with { Versions = list.Versions.SetItem(into.Version, list.InfoOf(into.Version, Names(profileId)) with { MergedFrom = from.Version }) });
		return true;
	});

	public void DeleteVersion(string profileId, StoredVersion version) => Change(profileId, _ =>
	{
		WriteBranches(profileId, ListWith(profileId, version).Drop(version.Version, Names(profileId), DateTimeOffset.UtcNow));
		return true;
	});

	public StoredVersion SquashVersions(string profileId, StoredVersion one, StoredVersion other) => Change(profileId, _ =>
	{
		ListWith(profileId, one);
		var names = Names(profileId);
		var (list, stays) = ListWith(profileId, other).Squash(one.Version, other.Version, names, DateTimeOffset.UtcNow);
		WriteBranches(profileId, Describe(profileId, list));
		return StoredVersion.Parse(stays)!;
	});

	public void RestoreVersion(string profileId, StoredVersion version) => Change(profileId, _ =>
	{
		if (!File.Exists(VersionPath(profileId, version.Version)))
		{
			throw NoVersion(version);
		}

		WriteBranches(profileId, ReadBranches(profileId).Restore(version.Version));
		return true;
	});

	/// <summary>The list, if it has this version.</summary>
	private BranchList ListWith(string profileId, StoredVersion version)
	{
		var list = ReadBranches(profileId);
		return File.Exists(VersionPath(profileId, version.Version)) && !list.IsDropped(version.Version) ? list : throw NoVersion(version);
	}

	public void NoteStart(string profileId) => Change(profileId, path =>
	{
		Directory.CreateDirectory(VersionFolder(profileId));
		var list = ReadBranches(profileId);
		var now = KeepOldState(profileId, path, list);
		if (now != list)
		{
			WriteBranches(profileId, now);
			Thin(profileId);
		}

		if (now.Find(now.Open)?.Applied is { } applied)
		{
			Applied?.Invoke(profileId, applied, File.ReadAllText(path));
		}

		return true;
	});

	/// <summary>Does something with the profile's files, alone.</summary>
	/// <param name="change">Gets the path of the profile's own file.</param>
	private T Change<T>(string profileId, Func<string, T> change)
	{
		if (Find(profileId) is not { } entry)
		{
			throw Unreadable(string.Empty, new FileNotFoundException($"There is no profile '{profileId}'."));
		}

		try
		{
			lock (_Gate)
			{
				return change(entry.Path);
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw Unreadable(string.Empty, exception);
		}
	}

	// Under the gate, as all below.
	private BranchList ReadBranches(string profileId)
	{
		// Not taken for empty while the command "editor" beside the app replaces it.
		return SafeRead.TextOrNull(BranchesPath(profileId)) is { } text ? BranchList.Parse(text) : BranchList.Default;
	}

	private void WriteBranches(string profileId, BranchList list)
	{
		// A branch can get its name before there is any version.
		Directory.CreateDirectory(VersionFolder(profileId));
		SafeWrite.Replace(BranchesPath(profileId), list.Write());
	}

	private List<string> Names(string profileId) => [..Versions(profileId).Select(static version => version.Version)];

	/// <summary>Adds a version. The caller writes the list.</summary>
	/// <param name="kind">See <see cref="VersionInfo.Kind"/>.</param>
	private BranchList Keep(string profileId, BranchList list, string version, string branch, string json, string? kind, string? name = null)
	{
		var parent = list.Tip(branch, Names(profileId));
		File.WriteAllText(VersionPath(profileId, version), json);
		var (devices, library) = UsedDevices(json);
		var info = new VersionInfo { Branch = branch, Parent = parent, Kind = kind, Name = name, About = About(profileId, parent, json), AboutSince = parent, Globals = GlobalsOf?.Invoke(json), Devices = devices, Library = library };
		return list with { Versions = list.Versions.SetItem(version, info) };
	}

	/// <summary>See <see cref="VersionInfo.About"/>.</summary>
	private string? About(string profileId, string? parent, string json)
	{
		try
		{
			return parent is null ? null : VersionText.About(ProfileJson.Parse(File.ReadAllText(VersionPath(profileId, parent))), ProfileJson.Parse(json));
		}
		catch (Exception exception) when (exception is ProfileException or IOException or UnauthorizedAccessException)
		{
			// One of them was broken by hand. The version just doesn't say what is new in it.
			return null;
		}
	}

	/// <summary>Deletes the versions beyond the limits.</summary>
	private void Thin(string profileId)
	{
		// With the versions go the pictures that only they have named. It looks at all profiles, so not each time.
		Pictures?.CleanUpSoon();
		var names = Names(profileId);
		BranchList list;
		try
		{
			list = ReadBranches(profileId);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// What the versions are thinned out for is done already, and the next time is early enough.
			return;
		}

		if (Settings.CurrentOrNull is not { } limits)
		{
			return;
		}

		var gone = list.Superfluous(names, limits.KeptApplied, limits.KeptAutomatic, DateTimeOffset.UtcNow);
		if (gone.Count == 0)
		{
			return;
		}

		WriteBranches(profileId, list.Without(gone, names));
		foreach (var version in gone)
		{
			File.Delete(VersionPath(profileId, version));
		}

		VersionsGone?.Invoke(profileId);
	}

	/// <summary>
	/// Keeps what is in the profile's file, unless there is a version of it already. There isn't after edits that
	/// were saved, or if the file was changed by hand. A version that was used with other packages for all profiles is not
	/// the same state.
	/// </summary>
	/// <returns>The list, in which the branch that runs has that version as its applied one.</returns>
	private BranchList KeepOldState(string profileId, string path, BranchList list)
	{
		var open = list.Find(list.Open)!;
		var text = File.ReadAllText(path);
		var globals = GlobalsOf?.Invoke(text) ?? [];
		var hasText = false;
		foreach (var known in (string?[])[open.State, list.Newest(open.Id, Names(profileId))])
		{
			if (known is null || !File.Exists(VersionPath(profileId, known)) || File.ReadAllText(VersionPath(profileId, known)) != text)
			{
				continue;
			}

			hasText = true;
			if ((list.Versions.GetValueOrDefault(known)?.Globals ?? []).SequenceEqual(globals))
			{
				return open.State == known ? list : list.With(open with { Applied = known });
			}
		}

		// It was made when the file was written, unless only the packages are others. The time has to sort before what comes
		// next, and no other version may be overwritten.
		var saved = StoredVersion.NameFor(File.GetLastWriteTimeUtc(path));
		if (hasText || string.CompareOrdinal(saved, StoredVersion.NameFor(DateTimeOffset.UtcNow)) >= 0 || File.Exists(VersionPath(profileId, saved)))
		{
			saved = NewVersion(profileId);
		}

		return Keep(profileId, list, saved, open.Id, text, VersionInfo.Automatic).With(open with { Applied = saved });
	}

	/// <summary>A name that no version has. It sorts after all that were made before.</summary>
	private string NewVersion(string profileId)
	{
		var time = DateTimeOffset.UtcNow;
		while (File.Exists(VersionPath(profileId, StoredVersion.NameFor(time))))
		{
			time = time.AddMilliseconds(1);
		}

		return StoredVersion.NameFor(time);
	}

	private static ProfileException NoVersion(StoredVersion version) => BranchList.Error("version.unknown", $"There is no version '{version.Version}' of this profile.");

	private static ProfileException NoBranch(string branch) => BranchList.Error("branch.unknown", $"There is no branch '{branch}' anymore.");
}
