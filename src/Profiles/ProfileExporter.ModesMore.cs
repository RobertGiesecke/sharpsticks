namespace SharpSticks.Profiles;

// What is in ModesMore.cs.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		//TODO: the library's step back to the mode before.
		/// <returns>Null for everything else.</returns>
		private MacroActionDto? ToModeStep(IMacroAction action) => null;

		//TODO: the library's button for the mode before. CollectUnits has to know it as one of the buttons for modes.
		/// <inheritdoc cref="ToModeStep"/>
		private LayerControlDto? ToPreviousLayer(IConfigurableRoute control) => null;

		//TODO: whether it takes over nothing.
		private LayerDto WithMore(LayerDto dto, Layer layer) => dto;

		//TODO: the mode that it starts in, what pauses it, and what runs together with it.
		private ProfileDocument WithModesMore(ProfileDocument document) => document;
	}
}
