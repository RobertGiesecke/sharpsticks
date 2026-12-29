using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>One block that a mode has in one state of a profile and not, or differently, in another.</summary>
/// <param name="IsAdded">Null if the mode blocks it in both, with another choice for the output.</param>
/// <param name="Text">"Blocks Seesaw", "No longer blocks Seesaw", or for another choice "Blocks Seesaw, output".</param>
/// <param name="Before">The choice for the output before, if only that differs.</param>
/// <param name="After">The choice now, if only that differs.</param>
public readonly record struct BlockLine(bool? IsAdded, string Text, string? Before, string? After);

/// <summary>Words for the changes of a profile that its JSON says badly.</summary>
public static class ChangeWords
{
	/// <summary>What a mode blocks in one state and not in the other, a line for each: a list of blocks says little as one value.</summary>
	public static ImmutableArray<BlockLine> Blocks(ProfileDocument before, ProfileDocument after, string mode)
	{
		var (was, now) = (Of(before, mode), Of(after, mode));
		var lines = ImmutableArray.CreateBuilder<BlockLine>();
		foreach (var block in was)
		{
			if (Find(now, block) is not { } kept)
			{
				lines.Add(new(false, $"No longer blocks {Name(before, block)}", null, null));
			}
			else if (Output(kept) != Output(block))
			{
				lines.Add(new(null, $"Blocks {Name(after, kept)}, output", Output(block), Output(kept)));
			}
		}

		foreach (var block in now)
		{
			if (Find(was, block) is null)
			{
				// The choice for the output is said only if somebody made one.
				lines.Add(new(true, $"Blocks {Name(after, block)}{(block.Output is null or BlockedAxisBehavior.Center ? null : $", output {Output(block)}")}", null, null));
			}
		}

		return lines.ToImmutable();
	}

	/// <summary>
	/// A setting of a route's input or output. What only one of them can have is called by its name alone. The rest says
	/// whose it is, in the words of the page and not of the file.
	/// </summary>
	/// <param name="end">"source" or "target".</param>
	/// <param name="name">The setting, already in words.</param>
	public static string OfEnd(string end, string name)
	{
		var lower = name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];
		return (end, lower) switch
		{
			("source", "deadzone" or "invert" or "base" or "counts per unit" or "recenter") => name,
			("source", _) => $"Input, {lower}",
			_ => $"Output, {lower}",
		};
	}

	private static ImmutableArray<BlockDto> Of(ProfileDocument document, string mode) => ModeTree.Find(document.Layers ?? [], mode)?.Blocks.OrEmpty() ?? [];

	private static BlockDto? Find(ImmutableArray<BlockDto> blocks, BlockDto block) =>
		blocks.FirstOrDefault(other => ProfileIds.Comparer.Equals(other.Route ?? string.Empty, block.Route ?? string.Empty) && Equals(other.Axis, block.Axis) && Equals(other.Button, block.Button));

	/// <summary>A route by the name of its output, an input by its own.</summary>
	private static string Name(ProfileDocument document, BlockDto block)
	{
		var text = new RouteText(document);
		return block switch
		{
			{ Route: { } id } => document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is { } route ? text.Name(route) : "a part of a route",
			{ Axis: { } axis } => $"all of {text.Source(axis).Full}",
			{ Button: { } button } => $"all of {text.Source(button).Full}",
			_ => "nothing",
		};
	}

	private static string Output(BlockDto block) => block.Output switch
	{
		BlockedAxisBehavior.Keep => "keeps value",
		BlockedAxisBehavior.Min => "to minimum",
		BlockedAxisBehavior.Max => "to maximum",
		BlockedAxisBehavior.Value => $"to {DetailsText.Number(block.Value ?? 0.0).Replace('-', '−')}",
		_ => "to center",
	};
}
