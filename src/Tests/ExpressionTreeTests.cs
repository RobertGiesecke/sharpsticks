using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What the list of an expression changes.</summary>
public sealed class ExpressionTreeTests
{
	private static ButtonSourceDto Leaf(int number) => new DeviceButtonSourceDto { Device = "stick", Button = number };
	private static GroupSourceDto Group(CombinationKind of, params ButtonSourceDto[] parts) => new() { Of = of, Parts = [..parts] };

	private static string Text(ButtonSourceDto tree) => tree switch
	{
		GroupSourceDto group => $"{group.Of}({string.Join(' ', group.Parts.Select(Text))})",
		DeviceButtonSourceDto button => button.Button.ToString(),
		_ => "?",
	};

	// 1 (2 3) 4 (5)
	private static readonly GroupSourceDto _Tree = Group(CombinationKind.All, Leaf(1), Group(CombinationKind.Any, Leaf(2), Leaf(3)), Leaf(4), Group(CombinationKind.None, Leaf(5)));

	[Theory]
	[InlineData("0", "", 3, "All(Any(2 3) 4 1 None(5))")]
	[InlineData("0", "", 1, "All(1 Any(2 3) 4 None(5))")]
	[InlineData("2", "", 0, "All(4 1 Any(2 3) None(5))")]
	[InlineData("0", "1", 1, "All(Any(2 1 3) 4 None(5))")]
	[InlineData("1 0", "1", 2, "All(1 Any(3 2) 4 None(5))")]
	[InlineData("1", "3", 1, "All(1 4 None(5 Any(2 3)))")]
	// A group that is empty then goes too.
	[InlineData("3 0", "", 0, "All(5 1 Any(2 3) 4)")]
	[InlineData("3 0", "1", 0, "All(1 Any(5 2 3) 4)")]
	public void APart_Moves_AndIsFoundAgain(string from, string group, int index, string expected)
	{
		var (tree, path) = ExpressionTree.Move(_Tree, Path(from), Path(group), index, isCopy: false);
		Assert.Equal(expected, Text(tree));
		Assert.Same(ExpressionTree.Find(_Tree, Path(from).AsSpan()), ExpressionTree.Find(tree, path.AsSpan()));
	}

	[Fact]
	public void AGroup_DoesNotGoIntoItself_ButACopyDoes()
	{
		Assert.False(ExpressionTree.CanMove([1], [1]));
		Assert.Same(_Tree, ExpressionTree.Move(_Tree, [1], [1], 0, isCopy: false).Tree);
		Assert.Equal("All(1 Any(Any(2 3) 2 3) 4 None(5))", Text(ExpressionTree.Move(_Tree, [1], [1], 0, isCopy: true).Tree));
	}

	/// <summary>Whatever is moved where, nothing gets lost, and it is where it is said to be.</summary>
	[Fact]
	public void AnyMove_KeepsEveryPart()
	{
		var random = new Random(5);
		for (var round = 0; round < 3000; round++)
		{
			var number = 0;
			var tree = (GroupSourceDto)Make(0);
			var paths = ExpressionTree.Paths(tree).ToArray();
			var from = paths[random.Next(paths.Length)];
			var groups = paths.Where(path => ExpressionTree.Find(tree, path.AsSpan()) is GroupSourceDto).ToArray();
			var group = groups[random.Next(groups.Length)];
			if (!ExpressionTree.CanMove(from.AsSpan(), group.AsSpan()))
			{
				continue;
			}

			var index = random.Next(((GroupSourceDto)ExpressionTree.Find(tree, group.AsSpan())!).Parts.Length + 1);
			var (moved, path) = ExpressionTree.Move(tree, from, group, index, isCopy: false);
			Assert.True(ReferenceEquals(ExpressionTree.Find(tree, from.AsSpan()), ExpressionTree.Find(moved, path.AsSpan())), $"{Text(tree)}: {string.Join(' ', from)} to {string.Join(' ', group)} at {index} gives {Text(moved)}, found at {string.Join(' ', path)}");
			Assert.Equal(Numbers(tree), Numbers(moved));

			ButtonSourceDto Make(int depth) => depth == 0 || depth < 3 && random.Next(3) == 0 ? Group(CombinationKind.Any, [..Enumerable.Range(0, random.Next(1, 4)).Select(_ => Make(depth + 1))]) : Leaf(++number);
		}

		static IEnumerable<int> Numbers(ButtonSourceDto tree) => Expressions.Leaves(tree).Cast<DeviceButtonSourceDto>().Select(static leaf => leaf.Button).Order();
	}

	[Fact]
	public void StepByStep_APartGoesThroughTheWholeList()
	{
		ButtonSourceDto tree = _Tree;
		ImmutableArray<int> path = [0];
		List<string> seen = [];
		while (ExpressionTree.Step(tree, path, isUp: false) is var (group, index))
		{
			(tree, path) = ExpressionTree.Move(tree, path, group, index, isCopy: false);
			seen.Add(Text(tree));
		}

		Assert.Equal(["All(Any(1 2 3) 4 None(5))", "All(Any(2 1 3) 4 None(5))", "All(Any(2 3 1) 4 None(5))", "All(Any(2 3) 1 4 None(5))", "All(Any(2 3) 4 1 None(5))", "All(Any(2 3) 4 None(1 5))", "All(Any(2 3) 4 None(5 1))", "All(Any(2 3) 4 None(5) 1)"], seen);
		while (ExpressionTree.Step(tree, path, isUp: true) is var (group, index))
		{
			(tree, path) = ExpressionTree.Move(tree, path, group, index, isCopy: false);
		}

		Assert.Equal(Text(_Tree), Text(tree));
	}

	private static ImmutableArray<int> Path(string text) => [..text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)];
}
