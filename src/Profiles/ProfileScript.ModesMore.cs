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

			if (_Document.Defaults.OrEmpty() is { IsEmpty: false } defaults)
			{
				string[] written = [..defaults.SelectMany(one => Try(() => [Default(one)], $"what the profile sets once for “{one.Type}”")).OfType<string>()];
				var found = written.Where(static text => !text.StartsWith("//", StringComparison.Ordinal)).ToArray();
				yield return [..written.Except(found), found.Length == 0 ? null : Setting("Defaults", List(found))];
			}

			if (profile.DefaultsOfThisPc?.Defaults.OrEmpty() is { IsEmpty: false } ofThisPc
			    && SharedSettingUses.Of(_Document, customTypes).Any(use => ofThisPc.Any(one => one.IsFor(use.Kind.Schema.Type, use.Kind.Schema.Package))))
			{
				yield return ["// What the app has for all profiles on this PC. Without this line, the script does the same on every PC.", "DefaultsOfThisPc = SharedSettings.ReadThisPc()"];
			}
		}
	}
}
