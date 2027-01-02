namespace SharpSticks.Profiles;

// What is in ModesMore.cs.
public static partial class ProfileValidator
{
	private sealed partial class Walker
	{
		private void CheckModesMore()
		{
			if (_Document.StartsIn is { } start)
			{
				if (start.Layer is null == start.LastUsed is not true)
				{
					Error("start.mode", "startsIn", "A profile starts in one mode or in the one that was used last.");
				}
				else if (start.Layer is { } layer)
				{
					CheckLayer(layer, "startsIn.layer");
				}
			}

			if (_Document.PausedWhile is { } paused)
			{
				CheckCondition(paused, "pausedWhile");
				if (DependsOnMode(paused, new(ProfileIds.Comparer)))
				{
					// No mode changes while the profile is paused, so the pause might never end.
					Error("paused.mode", "pausedWhile", paused is ComputedButtonSourceDto { Source: var state }
						? $"'{state}' depends on a mode. A mode can’t pause the profile."
						: "A mode can’t pause the profile.");
				}
			}

			var companions = _Document.Companions.OrEmpty();
			for (var index = 0; index < companions.Length; index++)
			{
				var companion = companions[index];
				if (companion.Off != true)
				{
					CheckCustom(companion, CustomCategories.Companion, $"companions[{index}]");
				}

				if (companions.Take(index).Any(other => other.Type == companion.Type && ProfileIds.Comparer.Equals(other.Package ?? string.Empty, companion.Package ?? string.Empty)))
				{
					Error("companion.duplicate", $"companions[{index}]", $"'{companion.Type}' is there twice, and a profile has each only once.");
				}
			}
		}

		/// <summary>Whether a mode is in it, also in the states that it uses.</summary>
		private bool DependsOnMode(ButtonSourceDto source, HashSet<string> seen) => source switch
		{
			LayerSourceDto => true,
			NotSourceDto not => DependsOnMode(not.Source, seen),
			PressSourceDto press => DependsOnMode(press.Source, seen) || press.While is { } condition && DependsOnMode(condition, seen),
			GroupSourceDto group => group.Parts.OrEmpty().Any(part => DependsOnMode(part, seen)),
			ComputedButtonSourceDto computed when _Computed.TryGetValue(computed.Source, out var state) && seen.Add(computed.Source) =>
				(state is { Type: BuiltInSources.Expression, Package: null } ? BuiltInSources.ConditionIn(state) : BuiltInSources.Underlying(state)) is { } inner && DependsOnMode(inner, seen),
			_ => false,
		};

		/// <summary>A mode that takes over nothing has nothing to block. Routes that it names are reported as not inherited.</summary>
		private void CheckTakesOverNothing(LayerDto layer, string path)
		{
			if (layer.TakesOverNothing != true)
			{
				return;
			}

			if (ProfileIds.IsMain(layer.Id))
			{
				Error("takes-nothing.main", $"{path}.takesOverNothing", "The main mode is based on nothing, so there is nothing that it could take over.");
			}
			else if (layer.Blocks.OrEmpty().Any(static block => block.Route is null))
			{
				Warning("takes-nothing.blocks", $"{path}.blocks", $"'{NameOf(layer)}' uses no routes of its parent, so it doesn't have to block anything.");
			}
		}
	}
}
