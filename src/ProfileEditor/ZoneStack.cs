using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Which zones of a picture are above others: the smaller ones, whatever order they were made in. A hat on the head of a stick could not be used otherwise.</summary>
/// <param name="Level">Its place above the larger ones that it lies on, from 1. Null if it lies on none.</param>
/// <param name="HasOthers">Smaller ones lie on it, so it must not come to the front, not even while it is pointed at.</param>
public readonly record struct ZoneStack(int? Level, bool HasOthers)
{
	/// <param name="ratio">The width of the picture by its height.</param>
	/// <returns>One for each zone, in their order.</returns>
	public static ZoneStack[] Of(IReadOnlyList<PictureZone> zones, double ratio = 1.0)
	{
		int[] order = Order(zones);
		var stack = new ZoneStack[zones.Count];
		for (var above = 0; above < order.Length; above++)
		{
			for (var below = 0; below < above; below++)
			{
				if (ZoneCover.Overlap(zones[order[above]], zones[order[below]], ratio))
				{
					stack[order[above]] = stack[order[above]] with { Level = above };
					stack[order[below]] = stack[order[below]] with { HasOthers = true };
				}
			}
		}

		return stack;
	}

	/// <summary>The zones that are above one, wherever they are.</summary>
	public static ImmutableArray<PictureZone> Above(IReadOnlyList<PictureZone> zones, int index) =>
		[..Order(zones).SkipWhile(other => other != index).Skip(1).Select(other => zones[other])];

	/// <summary>The arrows of axes first, which are mostly empty, then the largest one. Of two that are as large, the later one is above, as they are drawn.</summary>
	private static int[] Order(IReadOnlyList<PictureZone> zones) =>
		[..Enumerable.Range(0, zones.Count).OrderByDescending(index => zones[index].Arc is null ? zones[index].Width * zones[index].Height : double.MaxValue)];
}
