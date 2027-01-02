namespace SharpSticks.Profiles;

// What is in ModesMore.cs.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		private static IMacroAction ToPreviousLayer() => Macros.BackToPreviousLayer();

		private LayerBackRoute ToPreviousLayer(PreviousLayerDto control) => Source(control.Source).BackToPreviousLayer();

		/// <summary>Null for the main one, and for the one that was used last.</summary>
		private LayerReference? StartLayer() => _Document.StartsIn?.Layer is { } layer && !ProfileIds.IsMain(layer) ? (LayerReference)layer : default(LayerReference?);

		/// <summary>What runs beside the profile, without what is switched off or isn't on this PC. Nothing that only looks at a profile starts any.</summary>
		private ImmutableArray<WantedCompanion> Companions() => IsLenient ? [] :
		[
			.._Document.Companions.OrEmpty().Where(companion => companion.Off != true && customTypes.Find(companion, CustomCategories.Companion) is not null).Select(companion => new WantedCompanion((IProfileCompanion)ToCustom(companion))
			{
				Key = companion.Key,
				Name = customTypes.Find(companion, CustomCategories.Companion)?.Schema.Label ?? companion.Type,
				// A new version of the package is a new program anyway.
				State = companion.Settings.ToJsonString(),
			}),
		];
	}
}