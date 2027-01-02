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
			}

			var companions = _Document.Companions.OrEmpty();
			for (var index = 0; index < companions.Length; index++)
			{
				var companion = companions[index];
				CheckCustom(companion, CustomCategories.Companion, $"companions[{index}]");
				if (companions.Take(index).Any(other => other.Type == companion.Type && ProfileIds.Comparer.Equals(other.Package ?? string.Empty, companion.Package ?? string.Empty)))
				{
					Error("companion.duplicate", $"companions[{index}]", $"'{companion.Type}' is switched on twice.");
				}
			}
		}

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
				Warning("takes-nothing.blocks", $"{path}.blocks", $"'{NameOf(layer)}' takes over nothing, so it doesn't have to block anything.");
			}
		}
	}
}
