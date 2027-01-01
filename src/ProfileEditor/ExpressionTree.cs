using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Changes of an expression, see <see cref="ExpressionSourceDto"/>. A part is found by the numbers of the groups' parts on the way to it;
/// the expression itself has none.
/// </summary>
public static class ExpressionTree
{
	/// <summary>Whether each group has something in it.</summary>
	public static bool IsComplete(ButtonSourceDto tree) => tree switch
	{
		GroupSourceDto group => !group.Parts.OrEmpty().IsEmpty && group.Parts.All(IsComplete),
		NotSourceDto not => IsComplete(not.Source),
		_ => true,
	};

	/// <summary>A group around everything, in which the list adds its first part.</summary>
	public static GroupSourceDto Around(ButtonSourceDto tree) => tree as GroupSourceDto ?? new() { Of = CombinationKind.All, Parts = [tree] };

	/// <summary>Without a "not" around what has an opposite of its own, as somebody can have written it by hand.</summary>
	public static ButtonSourceDto Tidy(ButtonSourceDto tree) => tree switch
	{
		GroupSourceDto group => group with { Parts = [..group.Parts.OrEmpty().Select(Tidy)] },
		NotSourceDto not => Expressions.Not(Tidy(not.Source)),
		_ => tree,
	};

	/// <summary>What is true or false for a part that is turned around: "Trigger" of "not Trigger".</summary>
	public static ButtonSourceDto Plain(ButtonSourceDto part) => part is NotSourceDto not ? not.Source : part;

	/// <summary>A new part with this input: true, or an axis that is past its middle.</summary>
	public static ButtonSourceDto PartOf(object input) => input is AxisSourceDto axis
		? new CompareSourceDto { Value = axis, Sign = CompareSign.Greater, Number = 0.5 }
		: (ButtonSourceDto)input;

	/// <summary>The part with another input. How it is compared, or that it is turned around, stays where the other one has that too.</summary>
	public static ButtonSourceDto WithInput(ButtonSourceDto part, object input) => (part, input) switch
	{
		(CompareSourceDto compare, AxisSourceDto axis) => compare with { Value = axis, Other = axis.Equals(compare.Other) ? null : compare.Other, Number = axis.Equals(compare.Other) ? 0.5 : compare.Number },
		(NotSourceDto, ButtonSourceDto button) => Expressions.Not(button),
		_ => PartOf(input),
	};

	public static ButtonSourceDto? Find(ButtonSourceDto tree, ReadOnlySpan<int> path) => path.IsEmpty ? tree
		: tree is GroupSourceDto group && path[0] >= 0 && path[0] < group.Parts.OrEmpty().Length ? Find(group.Parts[path[0]], path[1..])
		: null;

	public static ButtonSourceDto Change(ButtonSourceDto tree, ReadOnlySpan<int> path, Func<ButtonSourceDto, ButtonSourceDto> change) => path.IsEmpty ? change(tree)
		: tree is GroupSourceDto group && path[0] < group.Parts.OrEmpty().Length ? group with { Parts = group.Parts.SetItem(path[0], Change(group.Parts[path[0]], path[1..], change)) }
		: tree;

	/// <param name="group">Where the group is that gets it.</param>
	public static ButtonSourceDto Insert(ButtonSourceDto tree, ReadOnlySpan<int> group, int index, ButtonSourceDto part) =>
		Change(tree, group, found => found is GroupSourceDto into ? into with { Parts = into.Parts.OrEmpty().Insert(Math.Min(index, into.Parts.OrEmpty().Length), part) } : found);

	/// <summary>A group that has lost its last part goes too. Only the outermost one stays.</summary>
	public static ButtonSourceDto Remove(ButtonSourceDto tree, ReadOnlySpan<int> path)
	{
		if (path.IsEmpty)
		{
			return tree;
		}

		var index = path[^1];
		var left = Change(tree, path[..^1], found => found is GroupSourceDto group && index < group.Parts.OrEmpty().Length ? group with { Parts = group.Parts.RemoveAt(index) } : found);
		return Find(left, path[..^1]) is GroupSourceDto { Parts: { IsDefaultOrEmpty: true } } ? Remove(left, path[..^1]) : left;
	}

	/// <summary>Whether a part can go to a group: not into itself.</summary>
	public static bool CanMove(ReadOnlySpan<int> from, ReadOnlySpan<int> group) => !from.IsEmpty && !group.StartsWith(from);

	/// <param name="tree">The expression.</param>
	/// <param name="from">The part.</param>
	/// <param name="group">The group that gets it.</param>
	/// <param name="index">Before which of its parts, as they are now.</param>
	/// <param name="isCopy">It also stays where it is.</param>
	/// <returns>The expression, and where the part is in it.</returns>
	public static (ButtonSourceDto Tree, ImmutableArray<int> Path) Move(ButtonSourceDto tree, ImmutableArray<int> from, ImmutableArray<int> group, int index, bool isCopy)
	{
		if (Find(tree, from.AsSpan()) is not { } part || from.IsEmpty || !isCopy && !CanMove(from.AsSpan(), group.AsSpan()))
		{
			return (tree, from);
		}

		var moved = Insert(tree, group.AsSpan(), index, part);
		if (isCopy)
		{
			return (moved, group.Add(index));
		}

		// What is behind the new place in the same group has moved on by one.
		var old = from.Length > group.Length && from.AsSpan()[..group.Length].SequenceEqual(group.AsSpan()) && from[group.Length] >= index ? from.SetItem(group.Length, from[group.Length] + 1) : from;
		var left = Remove(moved, old.AsSpan());

		// Found again by itself: groups on the way to it can have gone.
		var path = group.Add(index);
		for (var depth = 0; depth < path.Length; depth++)
		{
			if (old.Length > depth && old.AsSpan()[..depth].SequenceEqual(path.AsSpan()[..depth]) && old[depth] < path[depth] && IsGone(old.AsSpan()[..(depth + 1)]))
			{
				path = path.SetItem(depth, path[depth] - 1);
				break;
			}
		}

		return (left, path);

		// The part itself, or a group that only had this one part.
		bool IsGone(ReadOnlySpan<int> at)
		{
			for (var length = at.Length; length < old.Length; length++)
			{
				if (Find(moved, old.AsSpan()[..length]) is not GroupSourceDto { Parts.Length: 1 })
				{
					return false;
				}
			}

			return true;
		}
	}

	/// <summary>One place up or down in the list, also into the group that is there, or out of its own.</summary>
	/// <returns>Null if it is the first or last of all.</returns>
	public static (ImmutableArray<int> Group, int Index)? Step(ButtonSourceDto tree, ImmutableArray<int> path, bool isUp)
	{
		if (path.IsEmpty)
		{
			return null;
		}

		var (group, index) = (path.RemoveAt(path.Length - 1), path[^1]);
		var next = isUp ? index - 1 : index + 1;
		return Find(tree, group.AsSpan()) is not GroupSourceDto { Parts: var parts } ? null
			: next >= 0 && next < parts.Length ? parts[next] is GroupSourceDto into ? (group.Add(next), isUp ? into.Parts.OrEmpty().Length : 0) : (group, isUp ? next : next + 1)
			: group.IsEmpty ? null
			: (group.RemoveAt(group.Length - 1), isUp ? group[^1] : group[^1] + 1);
	}

	/// <summary>All parts from top to bottom as the list shows them, each after its group.</summary>
	public static IEnumerable<ImmutableArray<int>> Paths(ButtonSourceDto tree) => Paths(tree, []);

	private static IEnumerable<ImmutableArray<int>> Paths(ButtonSourceDto tree, ImmutableArray<int> at) =>
		tree is GroupSourceDto group ? group.Parts.OrEmpty().SelectMany((part, index) => Paths(part, at.Add(index))).Prepend(at) : [at];
}
