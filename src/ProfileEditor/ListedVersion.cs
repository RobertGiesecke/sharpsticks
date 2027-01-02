using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A line in the list of versions.</summary>
public sealed record ListedVersion
{
	public required StoredVersion Stored { get; init; }

	/// <summary>Given by the user. Null for one that is called by its time.</summary>
	public string? Name { get; init; }

	public string? Note { get; init; }

	/// <summary>What was changed since the one before it.</summary>
	public string? About { get; init; }

	/// <summary>The app has kept it by itself. All others were applied.</summary>
	public bool IsAutomatic { get; init; }

	/// <summary>The game runs it now.</summary>
	public bool Runs { get; init; }

	/// <summary>An import has saved it, so it is what the importer has made of the file.</summary>
	public bool IsImport { get; init; }

	/// <summary>Null for one whose branch was removed. It then belongs to all.</summary>
	public string? Branch { get; init; }

	/// <summary>The version it was made from, which can be one of another branch. Null for the first one.</summary>
	public string? Parent { get; init; }

	/// <summary>The version of another branch that was merged into this one.</summary>
	public string? MergedFrom { get; init; }

	/// <summary>How many versions it stands for, if neighbors were merged into it. Otherwise 1.</summary>
	public int Merged { get; init; } = 1;

	/// <summary>The ones that were merged into it can still be brought back.</summary>
	public bool CanRestore { get; init; }

	/// <summary>Only the state with which a branch was started. The user has not kept it, so it has no line.</summary>
	public bool IsStart { get; init; }

	public string Id => Stored.Version;

	/// <summary>What it is called if it has no name.</summary>
	public string Kind => IsStart ? "Start of the branch" : IsAutomatic ? "Automatic" : "Applied";

	/// <summary>What the lists call it: "Good one", or without a name by what it changed most: "Applied, 5 routes in Main".</summary>
	public string Title => Name ?? (Changes is null ? Kind : $"{Kind}, {Changes}");

	/// <summary>What <see cref="Title"/> says behind its first word, which a narrow list leaves out. Null if it is a name, or only that word.</summary>
	public string? Changes => Name is null && !IsStart ? About : null;

	/// <summary>Kept because the user, or something that the user did, gave it a name.</summary>
	public bool IsSaved => IsAutomatic && Name is not null;

	/// <summary>"Today, 14:05"</summary>
	public string Time(DateTime now) => TimeText.When(Stored.SavedAt.LocalDateTime, now);

	/// <summary>"Good one" or "Applied, 5 routes in Main, Today, 14:02".</summary>
	public string Label(DateTime now) => Name ?? $"{Title}, {Time(now)}";
}

/// <summary>An entry of the field "Compare with".</summary>
/// <param name="Value">Empty for where a branch starts, <see cref="CompareChoices.Now"/>, <see cref="CompareChoices.Previous"/> or the id of a version.</param>
public readonly record struct CompareChoice(string Value, string Text);

/// <summary>What another branch, or a version of it, can be compared with.</summary>
public static class CompareChoices
{
	/// <summary>The profile as this window shows it.</summary>
	public const string Now = "now";

	/// <summary>The version before the selected one, so that the differences are what that one changed.</summary>
	public const string Previous = "previous";

	/// <summary>
	/// A version starts with the one before it, so that the differences are what it changed. A branch starts with the state that
	/// the two last had in common, which is where taking over starts. Then every other version.
	/// </summary>
	/// <param name="selected">Null for the branch as it is now.</param>
	/// <param name="common">What the common state is called. Null while that isn't known.</param>
	/// <param name="previous">The version before the selected one, if there is one.</param>
	/// <param name="versions">Of all branches, newest first.</param>
	public static ImmutableArray<CompareChoice> ForBranch(ListedVersion? selected, string? common, ListedVersion? previous, IEnumerable<ListedVersion> versions, DateTime now) =>
	[
		..previous is null || selected is null ? [] : new[] { new CompareChoice(Previous, $"Previous version, {previous.Label(now)}") },
		new(string.Empty, common is null ? "Where it branched off" : $"Where it branched off, {common}"),
		new(Now, "Now"),
		..versions.Where(version => version.Id != selected?.Id).Select(version => new CompareChoice(version.Id, $"{version.Title}, {version.Time(now)}")),
	];

	/// <summary>The choice that is made, which is where the branch starts if the wanted one isn't offered.</summary>
	public static string Among(ImmutableArray<CompareChoice> choices, string wanted) => choices.Any(choice => choice.Value == wanted) ? wanted : string.Empty;
}
