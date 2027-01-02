namespace SharpSticks.Profiles;

// What is in ModesMore.cs, and settings that are set once.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		private string PreviousLayerStep() => throw NotBuilt("the step “Back to the mode before”");
		private string PreviousLayer(PreviousLayerDto control) => throw NotBuilt("a button for the mode before");

		/// <summary>A setting of a Layer.</summary>
		private static string? TakesOverNothing(LayerDto layer) => layer.TakesOverNothing != true ? null : throw NotBuilt("a mode that takes over nothing");

		/// <summary>Settings of the whole script. One that can't be written is a comment.</summary>
		private IEnumerable<string?[]> WholeProfile()
		{
			if (_Document.StartsIn is not null)
			{
				yield return Try(() => throw NotBuilt("another mode for the start"), "the mode that the profile starts in");
			}

			if (_Document.PausedWhile is not null)
			{
				yield return Try(() => throw NotBuilt("a button for that"), "what pauses the profile");
			}

			foreach (var companion in _Document.Companions.OrEmpty())
			{
				yield return Try(() => throw NotBuilt("an extension that runs with the profile"), $"“{companion.Type}”");
			}

			foreach (var (id, output) in _Document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty)
			{
				foreach (var (axis, position) in output.AtStart ?? ImmutableSortedDictionary<string, double>.Empty)
				{
					yield return Try(() => [AtStart(id, axis, position)], $"where “{axis}” is at the start");
				}
			}

			//TODO: the values themselves at each use, or defaults of the script.
			if (!_Document.Defaults.OrEmpty().IsEmpty || _Document.NamedSettings is { IsEmpty: false } || _Document.Layers.OrEmpty().Any(static layer => !layer.Defaults.OrEmpty().IsEmpty))
			{
				yield return Try(() => throw NotBuilt("settings that are set once"), "what the profile and its modes set for everything");
			}
		}
	}
}
