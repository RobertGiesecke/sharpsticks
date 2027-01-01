using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>One line of the mode tree.</summary>
/// <param name="Hits">The positions of the letters in the name that the filter found.</param>
public sealed record ModeRow(LayerDto Layer, string Name, int Depth, int[] Hits)
{
	/// <summary>The name in pieces, so that the letters found can be marked.</summary>
	public IEnumerable<(string Text, bool IsHit)> Segments()
	{
		var start = 0;
		for (var index = 1; index <= Name.Length; index++)
		{
			var isHit = Hits.Contains(start);
			if (index == Name.Length || Hits.Contains(index) != isHit)
			{
				yield return (Name[start..index], isHit);
				start = index;
			}
		}
	}
}

/// <summary>Two buttons that can be held together, each for another mode, and which of the modes is active then.</summary>
public sealed record HoldClash(HoldLayerDto Own, HoldLayerDto Other, bool OwnWins)
{
	/// <summary>Both are buttons, and nobody holds an expression.</summary>
	public bool IsHeld => Own.Source is not ExpressionSourceDto && Other.Source is not ExpressionSourceDto;
}

/// <summary>The modes in the order of the tree, and who inherits from whom.</summary>
public static class ModeTree
{
	public static string Name(LayerDto layer) =>
		!string.IsNullOrWhiteSpace(layer.Name) ? layer.Name
		: ProfileIds.IsMain(layer.Id) ? "Main"
		: "Unnamed mode";

	public static string Name(ImmutableArray<LayerDto> layers, string id) =>
		Find(layers, id) is { } layer ? Name(layer)
		: ProfileIds.IsMain(id) ? "Main"
		: "Missing mode";

	public static LayerDto? Find(ImmutableArray<LayerDto> layers, string? id) =>
		layers.FirstOrDefault(layer => ProfileIds.Comparer.Equals(layer.Id, id));

	/// <summary>The mode this one inherits from. Null only for the main mode.</summary>
	public static string? ParentId(LayerDto layer) => ProfileIds.IsMain(layer.Id) ? null : layer.Base ?? LayerDto.MainId;

	/// <summary>Whether the mode is <paramref name="ancestorId"/> or inherits from it.</summary>
	public static bool IsUnder(ImmutableArray<LayerDto> layers, LayerDto layer, string ancestorId)
	{
		// The number of steps is limited because the parents of a broken profile can form a circle.
		var current = layer;
		for (var steps = 0; current is not null && steps <= layers.Length; steps++)
		{
			if (ProfileIds.Comparer.Equals(current.Id, ancestorId))
			{
				return true;
			}

			current = Find(layers, ParentId(current));
		}

		return false;
	}

	public static List<ModeRow> Rows(ImmutableArray<LayerDto> layers, string filter)
	{
		var rows = new List<ModeRow>();
		var seen = new HashSet<LayerDto>(ReferenceEqualityComparer.Instance);
		foreach (var layer in layers.Where(static layer => ProfileIds.IsMain(layer.Id)))
		{
			Add(layer, 0);
		}

		// Modes whose parent is missing can't hang anywhere, so they are shown like children of Main.
		foreach (var layer in layers.Where(layer => Find(layers, ParentId(layer)) is null))
		{
			Add(layer, 1);
		}

		// Whatever is left is part of a circle or below one. Start each circle at its first mode.
		foreach (var layer in layers.Where(layer => IsUnder(layers, Find(layers, ParentId(layer)) ?? layer, layer.Id)))
		{
			Add(layer, 1);
		}

		return rows;

		void Add(LayerDto layer, int depth)
		{
			if (!seen.Add(layer))
			{
				return;
			}

			var name = Name(layer);
			var hits = new int[filter.Length];
			if (Fuzzy.Match(name, filter, hits))
			{
				rows.Add(new(layer, name, depth, hits));
			}

			foreach (var child in layers.Where(child => ProfileIds.Comparer.Equals(ParentId(child), layer.Id)))
			{
				Add(child, depth + 1);
			}
		}
	}

	/// <summary>What switches to the mode, in the order of the profile.</summary>
	public static ImmutableArray<LayerControlDto> Controls(ProfileDocument document, string id) =>
	[
		..document.LayerControls.OrEmpty().Where(control => control switch
		{
			HoldLayerDto hold => ProfileIds.Comparer.Equals(hold.Layer, id),
			CycleLayersDto cycle => cycle.Layers.OrEmpty().Contains(id, ProfileIds.Comparer),
			_ => false,
		}),
	];

	/// <summary>
	/// The buttons of other modes that can be held together with one of this mode. Only one mode is active, and of
	/// several holds the one that is later in the profile wins. A mode and one it inherits from are only listed
	/// when the parent wins, because the other way round is what everybody expects.
	/// </summary>
	public static ImmutableArray<HoldClash> Clashes(ProfileDocument document, string id)
	{
		var layers = document.Layers.OrEmpty();
		var holds = document.LayerControls.OrEmpty().OfType<HoldLayerDto>().ToImmutableArray();
		var found = ImmutableArray.CreateBuilder<HoldClash>();
		if (Find(layers, id) is not { } mode)
		{
			return [];
		}

		foreach (var own in holds.Where(hold => ProfileIds.Comparer.Equals(hold.Layer, id)))
		{
			foreach (var other in holds)
			{
				// One button, held for the one and released for the other, is never both.
				if (ProfileIds.Comparer.Equals(other.Layer, id) || Find(layers, other.Layer) is not { } otherMode
				    || Equals(own.Source, other.Source) && (own.Inverted ?? false) != (other.Inverted ?? false))
				{
					continue;
				}

				var ownWins = holds.IndexOf(own) > holds.IndexOf(other);
				var isChild = IsUnder(layers, mode, otherMode.Id);
				var isParent = IsUnder(layers, otherMode, mode.Id);
				if (isChild && ownWins || isParent && !ownWins)
				{
					continue;
				}

				found.Add(new(own, other, ownWins));
			}
		}

		return found.ToImmutable();
	}

	public static string Note(ProfileDocument document, LayerDto layer) =>
		ProfileIds.IsMain(layer.Id)
			? string.Empty
			: Controls(document, layer.Id).FirstOrDefault() switch
			{
				HoldLayerDto { Source: ExpressionSourceDto, Inverted: true } => "unless",
				HoldLayerDto { Source: ExpressionSourceDto } => "while",
				HoldLayerDto => "hold",
				CycleLayersDto => "cycle",
				_ => string.Empty,
			};

	/// <summary>Whether the mode is there while its button is pressed, and not the other way round.</summary>
	public static bool IsHeld(ProfileDocument document, LayerDto layer) =>
		!ProfileIds.IsMain(layer.Id) && Controls(document, layer.Id).FirstOrDefault() is HoldLayerDto { Inverted: not true };
}
