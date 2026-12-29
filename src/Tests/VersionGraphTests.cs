using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using Xunit;

namespace SharpSticks.Tests;

public sealed class VersionGraphTests
{
	private static readonly ListedBranch _Main = new("main", "Default", null);

	private static string[] Paths(VersionGraph graph, int row) => [..graph.StrokesOf(row).Select(static stroke => $"{stroke.Lane}: {stroke.Path}")];

	[Fact]
	public void A_line_goes_from_now_to_the_oldest_version()
	{
		var graph = new VersionGraph([_Main], [new("main", null), new("main", "v2"), new("main", "v1")], static _ => null);

		Assert.Equal(["0: M8 14V28"], Paths(graph, 0));
		Assert.Equal(["0: M8 0V28"], Paths(graph, 1));
		Assert.Equal(["0: M8 0V14"], Paths(graph, 2));
	}

	[Fact]
	public void A_branch_ends_in_the_version_it_starts_from()
	{
		var graph = new VersionGraph([_Main, new("b1", "Try", null, "v1")],
			[new("main", null), new("b1", null), new("b1", "v3"), new("main", "v2"), new("main", "v1"), new("main", "v0")], static _ => null);

		Assert.Equal([0, 1, 1, 0, 0, 0], Enumerable.Range(0, 6).Select(graph.LaneOf));
		Assert.Equal(["0: M8 0V28", "1: M20 14V28"], Paths(graph, 1));
		Assert.Equal(["0: M8 0V28", "1: M20 0C20 9 8 5 8 14"], Paths(graph, 4));
		Assert.Equal(["0: M8 0V14"], Paths(graph, 5));
		Assert.Equal(30, graph.Width);
	}

	[Fact]
	public void A_start_without_a_line_is_drawn_at_the_version_before_it()
	{
		var graph = new VersionGraph([_Main, new("b1", "Try", null, "start")],
			[new("main", null), new("b1", null), new("main", "v1")], static version => version == "start" ? "v1" : null);

		Assert.Contains("1: M20 0C20 9 8 5 8 14", Paths(graph, 2));
	}

	[Fact]
	public void A_circle_of_starts_ends()
	{
		var graph = new VersionGraph([_Main, new("b1", "Try", null, "a")],
			[new("main", null), new("b1", null), new("main", "v1")], static version => version == "a" ? "b" : "a");

		Assert.DoesNotContain(graph.StrokesOf(1), static stroke => stroke.Lane == 1);
	}

	[Fact]
	public void A_version_of_a_removed_branch_has_a_lane_without_a_line()
	{
		var graph = new VersionGraph([_Main], [new("main", null), new(null, "v2"), new("main", "v1")], static _ => null);

		Assert.Equal(1, graph.LaneOf(1));
		Assert.Equal(["0: M8 0V28"], Paths(graph, 1));
		Assert.Equal(30, graph.Width);
	}
}
