namespace SharpSticks.Profiles;

// What is in ModesMore.cs, and settings that are set once.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		private static string PreviousLayerStep() => "BackToPreviousLayer()";

		private string PreviousLayer(PreviousLayerDto control) => $"{(Source(control.Source) is var button && IsJoined(button) ? $"({button})" : button)}.BackToPreviousLayer()";

		/// <summary>A setting of a Layer.</summary>
		private static string? TakesOverNothing(LayerDto layer) => Setting("TakesOverNothing", layer.TakesOverNothing == true ? "true" : null);

		/// <summary>Settings of the whole script. One that can't be written is a comment.</summary>
		private IEnumerable<string?[]> WholeProfile()
		{
			if (_Document.StartsIn is { } start)
			{
				// Beside the script: the folder of the app is for the profiles that run there.
				yield return start.LastUsed == true
					? [$"LastLayer = new LastLayerFile({ScriptNames.Literal(Path.ChangeExtension(FileName(profile), ".mode"))})"]
					: Try(() => [Setting("StartLayer", start.Layer is { } layer && !ProfileIds.IsMain(layer) ? LayerVariable(layer) : null)], "the mode that the profile starts in");
			}

			if (_Document.PausedWhile is { } paused)
			{
				yield return Try(() => [$"PauseWhilePressed = {Source(paused)}"], "what pauses the profile");
			}

			// A script has no switch: what is off isn't in it.
			var companions = Lines(_Document.Companions.OrEmpty().Where(static companion => companion.Off != true).Select(companion =>
				Try(() => [Custom(companion)], $"“{customTypes.Find(companion, CustomCategories.Companion)?.Schema.Label ?? companion.Type}”")), 1);
			if (companions.Length > 0)
			{
				yield return [$"Companions =\n[\n{companions}]"];
			}

			yield return [AtStart()];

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
			else if (SharedMargins.DifferInCode(_Document, profile.Devices, customTypes))
			{
				yield return ["// As in the profile, the margin of a zone is 1 % of the travel. Without this line it is 0.02, also for an axis from 0 to 1.", "DefaultsOfThisPc = SharedSettings.AsInProfiles"];
			}
		}
	}
}
