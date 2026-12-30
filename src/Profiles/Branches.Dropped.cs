namespace SharpSticks.Profiles;

// Versions that the user has deleted, or merged into a newer one. They aren't listed, but their files stay for a while
// (library design, section 6c, "Merging neighbours").
public sealed partial record BranchList
{
	/// <summary>How long they can be brought back.</summary>
	public static readonly TimeSpan DroppedFor = TimeSpan.FromDays(30);

	public bool IsDropped(string version) => Versions.GetValueOrDefault(version)?.DroppedAt is not null;

	/// <summary>The newest version that is listed on a branch, or the one it starts from.</summary>
	/// <param name="versions">All of the profile.</param>
	public string? Newest(string branch, IEnumerable<string> versions) => Tip(branch, versions.Where(version => !IsDropped(version)));

	/// <summary>The version that the list shows in place of one: itself, the one it was merged into, or else the one it was made from.</summary>
	/// <param name="versions">All of the profile.</param>
	public string? Listed(string? version, IReadOnlyCollection<string> versions)
	{
		// A file made by hand could have a circle.
		var seen = new HashSet<string>();
		while (version is not null && IsDropped(version))
		{
			version = seen.Add(version) ? Versions[version].Into ?? ParentOf(version, versions) : null;
		}

		return version;
	}

	/// <summary>The list without a version, until it is restored. What was made from it still knows that.</summary>
	/// <param name="versions">All of the profile.</param>
	/// <exception cref="ProfileException">A branch needs it.</exception>
	public BranchList Drop(string version, IReadOnlyCollection<string> versions, DateTimeOffset now)
	{
		if (Branches.FirstOrDefault(branch => branch.From == version) is { } started)
		{
			throw Error("version.start", $"“{started.Name}” starts from this version.");
		}

		if (Branches.FirstOrDefault(branch => Listed(branch.Applied, versions) == version) is { } applied)
		{
			throw Error("version.applied", $"This is the version that was applied last on “{applied.Name}”.");
		}

		return With(version, InfoOf(version, versions) with { DroppedAt = now });
	}

	/// <summary>
	/// Makes one version of neighbors on a branch. The newest one stays, because it has everything of the older ones, and
	/// gets the newest name. Its <see cref="VersionInfo.About"/> is that of before: the store has the documents, and sees by <see cref="VersionInfo.AboutSince"/> that it is.
	/// </summary>
	/// <param name="one">One end.</param>
	/// <param name="other">The other one.</param>
	/// <param name="versions">All of the profile.</param>
	/// <returns>The list, and the version that stays.</returns>
	/// <exception cref="ProfileException">They are not on one branch, or one of the older ones is needed.</exception>
	public (BranchList List, string Stays) Squash(string one, string other, IReadOnlyCollection<string> versions, DateTimeOffset now)
	{
		var branch = BranchOf(one);
		if (one == other || BranchOf(other) != branch)
		{
			throw Error("version.neighbors", "Only versions of one branch can become one.");
		}

		var (oldest, stays) = string.CompareOrdinal(one, other) < 0 ? (one, other) : (other, one);
		string[] range =
		[
			..versions.Where(version => BranchOf(version) == branch && !IsDropped(version)
					&& string.CompareOrdinal(oldest, version) <= 0 && string.CompareOrdinal(version, stays) <= 0)
				.OrderDescending(StringComparer.Ordinal),
		];
		string[] dropped = [..range.Skip(1)];
		if (Branches.FirstOrDefault(started => started.From is { } from && dropped.Contains(from)) is { } child)
		{
			throw Error("version.start", $"“{child.Name}” starts from one of the older ones, so that one has to stay.");
		}

		if (dropped.Any(version => Versions.GetValueOrDefault(version)?.Import is not null))
		{
			throw Error("version.import", "One of the older ones came from a script. The next import is compared with it, so it has to stay.");
		}

		var infos = range.Select(version => InfoOf(version, versions)).ToArray();
		var before = infos[0];
		var notes = infos.Reverse().Select(static info => info.Note).OfType<string>().ToArray();
		var after = before with
		{
			Name = infos.Select(static info => info.Name).FirstOrDefault(static name => name is not null),
			Note = notes.Length == 0 ? null : string.Join(' ', notes),
			Parent = infos[^1].Parent,
			Merged = infos.Sum(static info => info.Merged ?? 1),
		};
		var merge = new MergedVersions
		{
			Versions = [..dropped], Name = before.Name, NewName = after.Name, Note = before.Note, NewNote = after.Note,
			Parent = before.Parent, About = before.About, AboutSince = before.AboutSince, Merged = before.Merged,
		};
		var list = With(stays, after with { Merges = [..before.Merges ?? [], merge] });
		foreach (var (version, info) in dropped.Zip(infos.Skip(1)))
		{
			list = list.With(version, info with { DroppedAt = now, Into = stays });
		}

		return (list, stays);
	}

	/// <summary>Brings a deleted version back, or those that were merged into this one last.</summary>
	/// <exception cref="ProfileException">There is nothing to bring back.</exception>
	public BranchList Restore(string version)
	{
		var info = Versions.GetValueOrDefault(version);
		if (info is { DroppedAt: not null, Into: null })
		{
			return With(version, info with { DroppedAt = null });
		}

		if (info is { DroppedAt: not null })
		{
			throw Error("version.squashed", "This version was merged into another one. Undo that merge first.");
		}

		if (info?.Merges is not [.., var last])
		{
			throw Error("version.gone", "There is nothing to bring back anymore.");
		}

		// A name or a note that the user has written since then stays.
		var list = With(version, info with
		{
			Name = info.Name == last.NewName ? last.Name : info.Name,
			Note = info.Note == last.NewNote ? last.Note : info.Note,
			Parent = last.Parent, About = last.About, AboutSince = last.AboutSince, Merged = last.Merged,
			Merges = info.Merges.Value.Length == 1 ? null : info.Merges.Value[..^1],
		});
		return last.Versions.Where(list.IsDropped).Aggregate(list, static (left, part) => left.With(part, left.Versions[part] with { DroppedAt = null, Into = null }));
	}

	private BranchList With(string version, VersionInfo info) => this with { Versions = Versions.SetItem(version, info) };
}
