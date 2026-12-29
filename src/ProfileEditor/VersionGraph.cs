using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A line in the list of versions, as far as the graph needs it.</summary>
/// <param name="Branch">Null for a version whose branch was removed.</param>
/// <param name="Version">Null for a branch as it is now.</param>
public readonly record struct GraphLine(string? Branch, string? Version);

/// <param name="Lane">Whose color it has.</param>
/// <param name="Path">For the "d" of a path.</param>
public readonly record struct GraphStroke(int Lane, string Path);

/// <summary>
/// The column in front of the list of versions. Each branch has a lane, with a line from what it is now down to the
/// version it starts from.
/// </summary>
public sealed class VersionGraph
{
	public const int RowHeight = 28;
	private const int Middle = RowHeight / 2;

	private readonly ImmutableArray<(int Lane, ImmutableArray<GraphStroke> Strokes)> _Rows;

	/// <param name="branches">In the order of their lanes.</param>
	/// <param name="lines">From top to bottom: first the branches as they are now, then the versions, newest first.</param>
	/// <param name="parentOf">The version that a version was made from. It is asked for those that have no line too.</param>
	public VersionGraph(IReadOnlyList<ListedBranch> branches, IReadOnlyList<GraphLine> lines, Func<string, string?> parentOf)
	{
		var laneOf = branches.Select(static (branch, lane) => (branch.Id, lane)).ToDictionary(static entry => entry.Id, static entry => entry.lane);

		// The versions of removed branches have the last lane, without a line: nothing says anymore where they were.
		var lanes = lines.Select(line => line.Branch is not null && laneOf.TryGetValue(line.Branch, out var lane) ? lane : branches.Count).ToArray();
		var rowOf = lines.Select(static (line, row) => (line.Version, row)).Where(static entry => entry.Version is not null).ToDictionary(static entry => entry.Version!, static entry => entry.row);
		var strokes = lines.Select(static _ => ImmutableArray.CreateBuilder<GraphStroke>()).ToArray();
		for (var lane = 0; lane < branches.Count; lane++)
		{
			var top = Array.IndexOf(lanes, lane);
			var start = StartOf(branches[lane].From);
			var bottom = start ?? Array.LastIndexOf(lanes, lane);
			if (top < 0 || bottom <= top)
			{
				continue;
			}

			var x = X(lane);
			strokes[top].Add(new(lane, Path($"M{x} {Middle}V{RowHeight}")));
			for (var row = top + 1; row < bottom; row++)
			{
				strokes[row].Add(new(lane, Path($"M{x} 0V{RowHeight}")));
			}

			strokes[bottom].Add(new(lane, start is null ? Path($"M{x} 0V{Middle}") : Path($"M{x} 0C{x} 9 {X(lanes[bottom])} 5 {X(lanes[bottom])} {Middle}")));
		}

		_Rows = [..lanes.Select((lane, row) => (lane, strokes[row].ToImmutable()))];
		Width = 6 + (Math.Max(branches.Count, lanes.DefaultIfEmpty().Max() + 1) * 12);

		// The state that a branch was started with has no line of its own if nobody kept it as a version.
		int? StartOf(string? version)
		{
			var seen = new HashSet<string>();
			while (version is not null && seen.Add(version))
			{
				if (rowOf.TryGetValue(version, out var row))
				{
					return row;
				}

				version = parentOf(version);
			}

			return null;
		}
	}

	public int Width { get; }

	public int LaneOf(int row) => _Rows[row].Lane;

	public ImmutableArray<GraphStroke> StrokesOf(int row) => _Rows[row].Strokes;

	/// <summary>The middle of a lane.</summary>
	public static int X(int lane) => 8 + (lane * 12);

	private static string Path(FormattableString path) => path.ToString(CultureInfo.InvariantCulture);
}
