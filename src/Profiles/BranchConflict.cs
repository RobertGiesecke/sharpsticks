namespace SharpSticks.Profiles;

/// <summary>
/// Two editors have changed the same values of one branch. The one that saved second is on a branch of its own
/// since then, with its edits. If the user takes the other values after all, it goes back to the shared branch
/// (library design, "Keeping several editors in step").
/// </summary>
public sealed record BranchConflict
{
	/// <summary>The branch that both have edited.</summary>
	public required string Shared { get; init; }

	/// <summary>What the other editor has made of it.</summary>
	public required ProfileDocument Theirs { get; init; }

	/// <summary>Everything the other editor did, also what is no conflict.</summary>
	public required ImmutableArray<MergeChange> Changes { get; init; }

	/// <summary>The conflicts that the user hasn't decided for the other editor.</summary>
	/// <param name="document">What this editor shows now.</param>
	public ImmutableArray<MergeChange> Open(ProfileDocument document) =>
		Changes.RemoveAll(change => !change.IsConflict || ProfileMerge.IsIn(document, change.Theirs));

	/// <summary>
	/// What this editor shows on the shared branch when it goes back to it: its own edits, and the values of the
	/// other editor wherever both had changed one.
	/// </summary>
	/// <param name="now">The shared branch as it is now. The other editor may have gone on.</param>
	/// <param name="document">What this editor shows now.</param>
	/// <returns>The profile, and the conflicts with what the other editor did since. It can't go back if there are some.</returns>
	/// <exception cref="ProfileException">The two don't fit together.</exception>
	public (ProfileDocument Document, BranchConflict? Again) GoBack(ProfileDocument now, ProfileDocument document)
	{
		var ours = EditorMemory.Keep(ProfileDiff.Apply(document, Changes.Select(static change => change.Theirs)), now);
		var since = ProfileMerge.Compare(Theirs, now, ours);
		return since.Any(static change => change.IsConflict)
			? (ours, this with { Theirs = now, Changes = since })
			: (ProfileMerge.Combine(ours, since), null);
	}
}
