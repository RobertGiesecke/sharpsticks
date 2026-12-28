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

	/// <summary>Null for one that was applied.</summary>
	public string? Kind { get; init; }

	/// <summary>Given by the user. A version with a name is never deleted automatically.</summary>
	public string? Name { get; init; }

	/// <summary>What was changed since its <see cref="Parent"/>, see <see cref="VersionText"/>.</summary>
	public string? About { get; init; }

	/// <summary>The packages for all profiles that it was used with, see <see cref="IExtensionPackages.GlobalsOf"/>. Its document doesn't name them.</summary>
	public ImmutableArray<PackageDto>? Globals { get; init; }
}

/// <summary>
/// The branches of a profile and what is known of its versions, as they are stored next to these. A profile
/// that was never edited has no such file.
/// </summary>
//TODO: note of a version and mergedFrom (library design, section 6c) belong into Versions.
public sealed record BranchList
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

	/// <summary>The newest version on a branch, or the one it starts from.</summary>
	/// <param name="versions">The names of all versions of the profile. They sort by time.</param>
	public string? Tip(string branch, IEnumerable<string> versions) =>
		versions.Where(version => BranchOf(version) == branch).Max(StringComparer.Ordinal) ?? Find(branch)?.From;

	/// <summary>
	/// The nearest version that both branches come from. Changes are compared with it, so that only what was
	/// done since then counts.
	/// </summary>
	public string? CommonVersion(string one, string other, IReadOnlyCollection<string> versions)
	{
		var others = Line(other, versions).ToHashSet();
		return Line(one, versions).FirstOrDefault(others.Contains);
	}

	/// <summary>The versions that led to the state of a branch, newest first.</summary>
	private IEnumerable<string> Line(string branch, IReadOnlyCollection<string> versions)
	{
		// A file made by hand could have a circle.
		var seen = new HashSet<string>();
		for (var version = Tip(branch, versions); version is not null && seen.Add(version);)
		{
			yield return version;
			version = ParentOf(version, versions);
		}
	}

	/// <summary>Of the versions from before there was a list, each one was made from the one before it.</summary>
	private string? ParentOf(string version, IReadOnlyCollection<string> versions) => Versions.TryGetValue(version, out var info)
		? info.Parent
		: versions.Where(earlier => !Versions.ContainsKey(earlier) && string.CompareOrdinal(earlier, version) < 0).Max(StringComparer.Ordinal);

	/// <summary>What is known of a version, also if it is from before there was a list.</summary>
	/// <param name="versions">All of the profile.</param>
	public VersionInfo InfoOf(string version, IReadOnlyCollection<string> versions) =>
		Versions.GetValueOrDefault(version) ?? new() { Branch = MainId, Parent = ParentOf(version, versions) };

	/// <summary>The list without these versions.What was made from one of them is then made from the one before it.</summary>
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

			left = gone.Contains(version) ? left.Remove(version) : left.SetItem(version, info with { Parent = parent });
		}

		return this with { Versions = left };
	}

	/// <summary>
	/// The versions beyond the limits, the oldest first to go. Never one with a name, one that a branch starts from, or the
	/// last one that was applied on a branch.
	/// </summary>
	/// <param name="versions">All of the profile.</param>
	/// <param name="applied">How many of those that were applied stay on each branch.</param>
	/// <param name="automatic">The same for the automatic ones, so that they don't push out the others.</param>
	public HashSet<string> Superfluous(IEnumerable<string> versions, int applied, int automatic)
	{
		var needed = Branches.SelectMany(static branch => (string?[])[branch.From, branch.Applied]).ToHashSet();
		return
		[
			..versions
				.Where(version => !needed.Contains(version) && Versions.GetValueOrDefault(version) is not ({ Name: not null } or { Kind: VersionInfo.BranchPoint }))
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
	RespectNullableAnnotations = true)]
[JsonSerializable(typeof(BranchList))]
internal sealed partial class BranchesJsonContext : JsonSerializerContext;
