using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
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

	/// <summary>What is marked as read back on purpose, each with its device.</summary>
	public static ImmutableArray<string> ReadBack(ProfileDocument document)
	{
		var text = new RouteText(document);
		return
		[
			..document.ReadBack.OrEmpty().Select(mark => mark switch
			{
				ReadBackKeyDto key => RouteText.Label(key.Key),
				ReadBackMouseButtonDto button => text.Target(new MouseButtonTargetDto { Button = button.Button }).Name,
				ReadBackMouseAxisDto mouse => text.Source(new MouseAxisSourceDto { Axis = mouse.Axis }).Name,
				ReadBackOutputButtonDto button => text.Target(new OutputButtonTargetDto { Output = button.Output, Button = button.Button }).Full,
				ReadBackOutputAxisDto axis => text.Target(new AxisTargetDto { Output = axis.Output, Axis = axis.Axis }).Full,
				ReadBackOutputHatDto hat => text.Target(new OutputHatTargetDto { Output = hat.Output, Hat = hat.Hat, Direction = hat.Direction }).Full,
				ReadBackOutsideDto outside => outside.State,
				_ => mark.GetType().Name,
			}),
		];
	}

	/// <summary>A modifier as a whole, or all steps of a list of them.</summary>
	/// <param name="path">As in <see cref="ProfileChange.Path"/>.</param>
	/// <returns>Null if the value is something else.</returns>
	public static string? Modifiers(ProfileDocument document, ImmutableArray<string> path, string json)
	{
		if (IsSteps(path))
		{
			return string.Join(", then ", Read(json, ProfileJsonContext.Default.ImmutableArrayModifierDto).OrEmpty().Select(step => Modifier(document, step)));
		}

		if (!IsInModifiers(path) || JsonNode.Parse(json) is not JsonObject)
		{
			return null;
		}

		var isModifier = path[^1] is "modifier" or "normal" or "precision" or "pressed" or "notPressed" or "factorCurve";
		return Read(json, ProfileJsonContext.Default.ModifierDto) switch
		{
			ModifierChainDto chain => Modifier(document, chain),
			{ } modifier when isModifier => Modifier(document, modifier),
			_ => null,
		};
	}

	/// <summary>A modifier by its name, or an own curve by its numbers.</summary>
	/// <param name="isShared">It is in a shared one. That can lead to itself, so another one without a name isn't looked into.</param>
	internal static string Modifier(ProfileDocument document, ModifierDto modifier, bool isShared = false) => modifier switch
	{
		CurveDto { Name: null } curve => CardFacts.Numbers(curve),
		ModifierChainDto { Name: null } chain => RouteModifier.Steps(chain, step => Modifier(document, step, isShared)),
		// Its id says nothing to anybody.
		CurveReferenceDto reference when document.Curves?.GetValueOrDefault(reference.Curve) is not { Name: not null } => document.Curves?.GetValueOrDefault(reference.Curve) switch
		{
			null => "Missing curve",
			CurveReferenceDto => "Shared curve",
			_ when isShared => "Shared curve",
			var shared => Modifier(document, shared, isShared: true),
		},
		_ => RouteModifier.Shape(document, modifier),
	};

	/// <summary>Whether a change is about the levers of a blend or a fine axis. They have no ids either.</summary>
	internal static bool IsLevers(ImmutableArray<string> path) => path[^1] is "factors" or "switchAxes" && IsInModifiers(path);

	/// <summary>Whether a change is about the steps of a list of modifiers. They have no ids, so they are one value.</summary>
	internal static bool IsSteps(ImmutableArray<string> path) => path[^1] == "steps" && IsInModifiers(path);

	// The settings of a custom type have names of their own.
	internal static bool IsInModifiers(ImmutableArray<string> path) => path[0] is "routes" or "curves" && !path.Contains("values");

	private static T? Read<T>(string text, JsonTypeInfo<T> type)
	{
		try
		{
			return ProfileJson.OrJsonException(() => JsonSerializer.Deserialize(text, type));
		}
		catch (JsonException)
		{
			return default;
		}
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
			("source", "deadzone" or "invert" or "counts per unit" or "recenter") => name,
			("source", _) => $"Input, {lower}",
			_ => $"Output, {lower}",
		};
	}

	/// <summary>
	/// The name of a grouped hat is that of the hat, if the device reports one, and else that of the group. Whether a change
	/// only moves it from one to the other, or is told by the name of the group.
	/// </summary>
	public static bool IsMovedName(ProfileDocument before, ProfileDocument after, ProfileChange change)
	{
		if (change.IsOrder || change.Path is not ["devices", var alias, ..]
		    || before.Devices?.GetValueOrDefault(alias) is not { } was || after.Devices?.GetValueOrDefault(alias) is not { } now)
		{
			return false;
		}

		switch (change.Path)
		{
			case [_, _, "groups", var id, "name"]:
				return IsInBoth(id) && InputNames.OfGroup(was, id) == InputNames.OfGroup(now, id);
			case [_, _, "hats"]:
				return (was.Hats?.Keys ?? []).Union(now.Hats?.Keys ?? []).All(IsMoved);
			case [_, _, "hats", var hat, .. var rest] when rest is [] or ["name"]:
				return IsMoved(hat);
			default:
				return false;
		}

		bool IsInBoth(string id) => was.Groups?.ContainsKey(id) == true && now.Groups?.ContainsKey(id) == true;

		bool IsMoved(string hat)
		{
			var (old, own) = (was.Hats?.GetValueOrDefault(hat), now.Hats?.GetValueOrDefault(hat));
			if (!HaveSameDirections(old, own))
			{
				return false;
			}

			// Another name, and not one that came or went, is a change of the user.
			return old?.Name == own?.Name || (old?.Name is null || own?.Name is null)
				&& (old?.Name is null ? now : was).Groups?.FirstOrDefault(group => InputNames.ReportedHat(group.Value)?.ToString(CultureInfo.InvariantCulture) == hat).Key is { } id
				&& IsInBoth(id) && was.Groups![id].Name != now.Groups![id].Name;
		}

		static bool HaveSameDirections(HatDto? one, HatDto? other)
		{
			var (first, second) = (one?.Directions, other?.Directions);
			return (first?.Count ?? 0) == (second?.Count ?? 0) && (first is null || first.All(way => second!.GetValueOrDefault(way.Key)?.Name == way.Value.Name));
		}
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
