using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>A line of work on a profile, with its own applied state and its own draft (library design, section 6c).</summary>
public sealed record StoredBranch
{
	public required string Id { get; init; }
	public required string Name { get; init; }

	/// <summary>The version it starts from. Null for the first branch.</summary>
	public string? From { get; init; }

	/// <summary>
	/// The version that was applied on it last, or that the game was started with. Null if there is none: it is
	/// then as it started. The profile's file can be ahead of it, because edits are saved without a version.
	/// </summary>
	public string? Applied { get; init; }

	/// <summary>The script whose imports are added here (library design, "Importing in the app"). Null for every other branch.</summary>
	public string? Import { get; init; }

	/// <summary>The version that holds its stored state.</summary>
	[JsonIgnore]
	public string? State => Applied ?? From;
}

/// <summary>What the file name of a version doesn't say.</summary>
public sealed record VersionInfo
{
	/// <summary>The state in which a branch began. It may never have been applied, and may have errors.</summary>
	public const string BranchPoint = "branchPoint";

	/// <summary>Kept by the app while the user went on. It may have errors.</summary>
	public const string Automatic = "automatic";

	public required string Branch { get; init; }

	/// <summary>The version it was made from.</summary>
	public string? Parent { get; init; }

	/// <summary>
	/// A version of another branch. The user has decided about everything that was done until then, and has taken it
	/// over or left it. The next merge of the two branches starts there, or it would ask the same again.
	/// </summary>
	public string? MergedFrom { get; init; }

	/// <summary>Null for one that was applied.</summary>
	public string? Kind { get; init; }

	/// <summary>Given by the user. A version with a name is never deleted automatically.</summary>
	public string? Name { get; init; }

	/// <summary>What the user wants to remember of it. It keeps the version like a name does.</summary>
	public string? Note { get; init; }

	/// <summary>
	/// The script that gave this state. The next import is compared with the last one, so these stay like the versions that
	/// branches start from.
	/// </summary>
	public string? Import { get; init; }

	/// <summary>What was changed since its <see cref="Parent"/>, see <see cref="VersionText"/>.</summary>
	public string? About { get; init; }

	/// <summary>The version that <see cref="About"/> compares with. After some were deleted or merged, the list shows another one before this.</summary>
	public string? AboutSince { get; init; }

	/// <summary>The packages for all profiles that it was used with, see <see cref="IExtensionPackages.GlobalsOf"/>. Its document doesn't name them.</summary>
	public ImmutableArray<PackageDto>? Globals { get; init; }

	/// <summary>
	/// The devices of a shared device file that it used, with their names and hardware only. The file is not part of a
	/// version, so they may be gone from it when the user goes back. Null if it had its own devices, or used none.
	/// </summary>
	public ImmutableSortedDictionary<string, DeviceDto>? Devices { get; init; }

	/// <summary>What it had from the device library, see <see cref="DeviceLibrary.Stamp"/>. Null without a library, and for a version from before there was this.</summary>
	public string? Library { get; init; }

	/// <summary>
	/// The user has deleted it, or merged it into <see cref="Into"/>, and it isn't listed since then. It can be brought back
	/// for a while. If something refers to it, it stays, because the next merge of two branches may start there.
	/// </summary>
	public DateTimeOffset? DroppedAt { get; init; }

	/// <summary>The newer version that stands for this one now. Null if it was deleted.</summary>
	public string? Into { get; init; }

	/// <summary>For how many versions it stands, with itself. Null for one that is only itself.</summary>
	public int? Merged { get; init; }

	/// <summary>What the merges of older versions into this one have changed, the last one at the end.</summary>
	public ImmutableArray<MergedVersions>? Merges { get; init; }

	/// <summary>The user wants to keep it, so the limits don't count.</summary>
	[JsonIgnore]
	public bool IsKeptByUser => DroppedAt is null && (Name ?? Note) is not null;
}

/// <summary>A merge of neighboring versions, as far as undoing it needs that.</summary>
public sealed record MergedVersions
{
	/// <summary>Those that aren't listed since then.</summary>
	public required ImmutableArray<string> Versions { get; init; }

	/// <summary>What the version that stayed had before, and what the merge has made of the name and the note.</summary>
	public string? Name { get; init; }

	public string? NewName { get; init; }
	public string? Note { get; init; }
	public string? NewNote { get; init; }
	public string? Parent { get; init; }
	public string? About { get; init; }
	public string? AboutSince { get; init; }
	public int? Merged { get; init; }
}

/// <summary>
/// The branches of a profile and what is known of its versions, as they are stored next to these. A profile
/// that was never edited has no such file.
/// </summary>
public sealed partial record BranchList
{
	public const int CurrentFormatVersion = 1;

	/// <summary>The first branch. It is called "Default", because "Main" is a mode.</summary>
	public const string MainId = "main";

	public static BranchList Default { get; } = new() { FormatVersion = CurrentFormatVersion, Open = MainId, Branches = [new() { Id = MainId, Name = "Default" }] };

	public required int FormatVersion { get; init; }

	/// <summary>The branch that runs. The profile's own file has its state.</summary>
	public required string Open { get; init; }

	public required ImmutableArray<StoredBranch> Branches { get; init; }

	/// <summary>By the name of the version. One that isn't here was applied on the first branch.</summary>
	public ImmutableSortedDictionary<string, VersionInfo> Versions { get; init; } = ImmutableSortedDictionary<string, VersionInfo>.Empty;

	[JsonIgnore]
	public bool HasOnlyMain => Branches is [{ Id: MainId }];

	public StoredBranch? Find(string id) => Branches.FirstOrDefault(branch => branch.Id == id);

	public BranchList With(StoredBranch changed) => this with
	{
		Branches = [..Branches.Select(branch => branch.Id == changed.Id ? changed : branch)],
	};

	public string BranchOf(string version) => Versions.GetValueOrDefault(version)?.Branch ?? MainId;

	/// <summary>
	/// The newest version on a branch, or the one it starts from. Also one that isn't listed anymore: what comes next was made
	/// from it all the same.
	/// </summary>
	/// <param name="versions">The names of all versions of the profile. They sort by time.</param>
	public string? Tip(string branch, IEnumerable<string> versions) =>
		versions.Where(version => BranchOf(version) == branch).Max(StringComparer.Ordinal) ?? Find(branch)?.From;

	/// <summary>
	/// The nearest version that both branches come from, also through a merge. Changes are compared with it, so that
	/// only what was done since then counts.
	/// </summary>
	public string? CommonVersion(string one, string other, IReadOnlyCollection<string> versions)
	{
		var common = Origins(Tip(one, versions), versions);
		common.IntersectWith(Origins(Tip(other, versions), versions));

		// Not simply the newest: the time in a name can be that of a file somebody has copied. It is the one that none of the
		// others comes from. After merges in both directions there can be several, and the newest of them has the most of both.
		var newestFirst = common.OrderDescending(StringComparer.Ordinal).ToList();
		return newestFirst.FirstOrDefault(version => !common.Any(later => later != version && ComesFrom(later, version, versions))) ?? newestFirst.FirstOrDefault();
	}

	/// <summary>Whether a version is another one, or was made from it, also through a merge.</summary>
	public bool ComesFrom(string version, string earlier, IReadOnlyCollection<string> versions) => Origins(version, versions).Contains(earlier);

	/// <summary>The version and all that led to it.</summary>
	private HashSet<string> Origins(string? version, IReadOnlyCollection<string> versions)
	{
		// A file made by hand could have a circle.
		var seen = new HashSet<string>();
		var next = new Stack<string?>([version]);
		var parts = Versions.Where(static entry => entry.Value.Into is not null).ToLookup(static entry => entry.Value.Into, static entry => entry.Key);
		while (next.TryPop(out var one))
		{
			if (one is not null && seen.Add(one))
			{
				next.Push(ParentOf(one, versions));
				next.Push(Versions.GetValueOrDefault(one)?.MergedFrom);

				// It has the parent of the oldest one now, but it was made from all of them.
				foreach (var part in parts[one])
				{
					next.Push(part);
				}
			}
		}

		return seen;
	}

	/// <summary>
	/// Of the versions from before there was a list, each one was made from the one before it. That one can be in the list
	/// by now, because it was given a name.
	/// </summary>
	private string? ParentOf(string version, IReadOnlyCollection<string> versions) => Versions.TryGetValue(version, out var info)
		? info.Parent
		: versions.Where(earlier => BranchOf(earlier) == MainId && string.CompareOrdinal(earlier, version) < 0).Max(StringComparer.Ordinal);

	/// <summary>The newest version that came from a script. Null if there is none.</summary>
	/// <param name="versions">All of the profile.</param>
	public string? LastImport(string script, IEnumerable<string> versions) => versions
		.Where(version => !IsDropped(version) && string.Equals(Versions.GetValueOrDefault(version)?.Import, script, StringComparison.OrdinalIgnoreCase))
		.Max(StringComparer.Ordinal);

	/// <summary>What is known of a version, also if it is from before there was a list.</summary>
	/// <param name="versions">All of the profile.</param>
	public VersionInfo InfoOf(string version, IReadOnlyCollection<string> versions) =>
		Versions.GetValueOrDefault(version) ?? new() { Branch = MainId, Parent = ParentOf(version, versions) };

	/// <summary>
	/// The list without these versions. What was made from one of them is then made from the one before it. A merge with one
	/// of them is forgotten: any other version would say that more or less was merged than it was.
	/// </summary>
	/// <param name="versions">All, also those that go.</param>
	public BranchList Without(IReadOnlySet<string> gone, IReadOnlyCollection<string> versions)
	{
		var left = Versions;
		foreach (var (version, info) in Versions)
		{
			var parent = info.Parent;
			var seen = new HashSet<string>();
			while (parent is not null && gone.Contains(parent) && seen.Add(parent))
			{
				parent = ParentOf(parent, versions);
			}

			left = gone.Contains(version) ? left.Remove(version) : left.SetItem(version, info with
			{
				Parent = parent,
				MergedFrom = info.MergedFrom is { } merged && gone.Contains(merged) ? null : info.MergedFrom,
				Into = info.Into is { } into && gone.Contains(into) ? null : info.Into,

				// Without all of its versions, a merge can't be undone anymore.
				Merges = info.Merges?.RemoveAll(merge => merge.Versions.Any(gone.Contains)) is { IsEmpty: false } merges ? merges : null,
			});
		}

		return this with { Versions = left };
	}

	/// <summary>
	/// The versions beyond the limits, the oldest first to go. Never one with a name or a note, an import, one that a branch starts from, the
	/// last one that was applied on a branch, or the two of a merge. And those that aren't listed anymore, once nobody can
	/// bring them back.
	/// </summary>
	/// <param name="versions">All of the profile.</param>
	/// <param name="applied">How many of those that were applied stay on each branch.</param>
	/// <param name="automatic">The same for the automatic ones, so that they don't push out the others.</param>
	/// <param name="now">The time.</param>
	public HashSet<string> Superfluous(IEnumerable<string> versions, int applied, int automatic, DateTimeOffset now)
	{
		var needed = Branches.SelectMany(static branch => (string?[])[branch.From, branch.Applied])
			.Concat(Versions.Where(static entry => entry.Value.MergedFrom is not null).SelectMany(static entry => (string?[])[entry.Key, entry.Value.MergedFrom]))
			.ToHashSet();
		var free = versions.Where(version => !needed.Contains(version)).ToLookup(IsDropped);
		return
		[
			..free[true].Where(version => now - Versions[version].DroppedAt > DroppedFor),
			..free[false]
				.Where(version => Versions.GetValueOrDefault(version) is not ({ IsKeptByUser: true } or { Kind: VersionInfo.BranchPoint } or { Import: not null }))
				.GroupBy(version => (BranchOf(version), IsAutomatic: Versions.GetValueOrDefault(version)?.Kind == VersionInfo.Automatic))
				.SelectMany(group => group.OrderDescending(StringComparer.Ordinal).Skip(group.Key.IsAutomatic ? automatic : applied)),
		];
	}

	/// <exception cref="ProfileException">This version can't read it.</exception>
	public static BranchList Parse(string json)
	{
		try
		{
			var list = JsonSerializer.Deserialize(json, BranchesJsonContext.Default.BranchList);
			if (list is { FormatVersion: CurrentFormatVersion, Branches.IsDefaultOrEmpty: false } && list.Find(list.Open) is not null)
			{
				return list;
			}
		}
		catch (JsonException)
		{
			// Said below.
		}

		throw Error("branch.unreadable", "The list of branches is damaged, or a newer SharpSticks has written it.");
	}

	public string Write() => JsonSerializer.Serialize(this, BranchesJsonContext.Default.BranchList) + "\n";

	/// <summary>What a store throws if something can't be done with a branch.</summary>
	public static ProfileException Error(string code, string message) =>
		new(new ProfileProblem { Severity = ProblemSeverity.Error, Code = code, Path = string.Empty, Message = message });
}

[JsonSourceGenerationOptions(
	WriteIndented = true,
	NewLine = "\n",
	GenerationMode = JsonSourceGenerationMode.Metadata,
	PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
	DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
	RespectNullableAnnotations = true,
	Converters = [typeof(CamelCaseEnumConverter<Axis>)])]
[JsonSerializable(typeof(BranchList))]
internal sealed partial class BranchesJsonContext : JsonSerializerContext;
