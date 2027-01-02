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

		/// <summary>What the whole profile says about what runs with it.</summary>
		//TODO: each becomes a property of CompiledProfile. Until then, such a profile must not run without it.
		private void CheckModesMore()
		{
			if (!_Document.Companions.OrEmpty().IsEmpty)
			{
				throw NotBuiltYet.Of("An extension that runs together with the profile");
			}
		}
	}
}