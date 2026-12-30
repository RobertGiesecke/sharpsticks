using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What another branch has done, as far as this one doesn't have it.</summary>
/// <param name="Start">The last state that both had in common.</param>
/// <param name="Theirs">The other branch as it is now.</param>
/// <param name="Serial">Which state of the other branch that is, for the app.</param>
public sealed record BranchState(ProfileDocument Start, ProfileDocument Theirs, long Serial)
{
	/// <summary>The version that <see cref="Start"/> is. Null if the app doesn't say.</summary>
	public string? Common { get; init; }

	/// <summary>The other branch without its edits that aren't applied. Null if it has none.</summary>
	public ProfileDocument? Applied { get; init; }

	/// <summary>How many items of the other branch have edits that aren't applied.</summary>
	public int NotApplied => Applied is null ? 0 : ProfileDiff.Compare(Applied, Theirs, withOwn: false).Select(VersionChanges.KeyOf).Distinct().Count();
}

/// <summary>An item that taking over would change here.</summary>
/// <param name="Item">From what is here to what the other branch has.</param>
/// <param name="IsConflict">It was also changed here, so the user has to decide.</param>
public sealed record MergeItem(ChangedItem Item, bool IsConflict)
{
	/// <summary>The conflict is that it was removed here. <see cref="Item"/> then says what the other branch did with it, and taking that over brings it back.</summary>
	public bool IsRemovedHere { get; init; }

	/// <summary>The output that a new route there and a new route here both write. That is no conflict, but may not be meant.</summary>
	public string? SharedOutput { get; init; }
}

public static class BranchMerge
{
	/// <summary>Everything that the other branch has is here.</summary>
	public static bool IsDone(ProfileDocument ours, BranchState other) => Changes(ours, other).IsEmpty;

	/// <summary>A profile's name and programs belong to all of its branches, so they aren't compared.</summary>
	public static ImmutableArray<MergeItem> Compare(Workspace work, BranchState other)
	{
		var changes = Changes(work.Document, other);
		var conflicts = changes.Where(static change => change.IsConflict).Select(static change => VersionChanges.KeyOf(change.Theirs)).ToHashSet();
		ImmutableArray<ChangedItem> items;
		try
		{
			items = VersionChanges.Compare(work, work.Document, ProfileDiff.Apply(work.Document, changes.Select(static change => change.Theirs)), other.Start);
		}
		catch (ProfileException)
		{
			// All together don't fit here. One by one they may, so they are shown as they were done there.
			var keys = changes.Select(static change => VersionChanges.KeyOf(change.Theirs)).ToHashSet();
			items = [..VersionChanges.Compare(work, other.Start, other.Theirs).Where(item => keys.Contains(item.Key))];
		}

		// From what is here, an item that is gone would look like a new one.
		var gone = conflicts.Where(key => key.Id.Length > 0 && ProfileDiff.Value(work.Document, [key.Part, key.Id]) is null && ProfileDiff.Value(other.Start, [key.Part, key.Id]) is not null).ToHashSet();
		var theirs = gone.Count == 0 ? null : VersionChanges.Compare(work, other.Start, other.Theirs).Where(item => gone.Contains(item.Key)).ToDictionary(static item => item.Key);
		return
		[
			..items.Select(item => theirs?.GetValueOrDefault(item.Key) is { } done
				? new MergeItem(done, true) { IsRemovedHere = true }
				: new(item, conflicts.Contains(item.Key)) { SharedOutput = SharedOutput(work.Document, other, item) }),
		];
	}

	private static string? SharedOutput(ProfileDocument ours, BranchState other, ChangedItem item)
	{
		if (item is not { Change: ItemChange.Added, Key.Part: "routes" } || Find(other.Theirs, item.Key.Id) is not { } added)
		{
			return null;
		}

		var outputs = new RouteText(other.Theirs).Outputs(added);
		var text = new RouteText(ours);
		return ours.Routes.OrEmpty()
			.Where(route => ProfileIds.Comparer.Equals(route.Layer, added.Layer) && Find(other.Start, route.Id) is null)
			.SelectMany(route => text.Outputs(route))
			.FirstOrDefault(here => outputs.Any(there => there.Control is not null && Equals(there.Control, here.Control)))?.Full;

		static RouteDto? Find(ProfileDocument document, string id) => document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id));
	}

	/// <summary>The changes of one item, together with what it needs.</summary>
	public static ImmutableArray<ProfileChange> Take(ProfileDocument ours, BranchState other, MergeItem item)
	{
		var all = Changes(ours, other);
		return [..all.Where(change => VersionChanges.KeyOf(change.Theirs) == item.Item.Key).SelectMany(change => ProfileMerge.WithNeeded(change.Theirs, all)).Distinct()];
	}

	/// <summary>Everything but the items that were also changed here.</summary>
	public static ImmutableArray<ProfileChange> TakeAll(ProfileDocument ours, BranchState other, ImmutableArray<MergeItem> items) =>
		[..items.Where(static item => !item.IsConflict).SelectMany(item => Take(ours, other, item)).Distinct()];

	private static ImmutableArray<MergeChange> Changes(ProfileDocument ours, BranchState other) => ProfileMerge.Compare(other.Start, other.Theirs, ours, withOwn: false);
}
