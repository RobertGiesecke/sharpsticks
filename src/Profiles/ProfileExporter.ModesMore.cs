namespace SharpSticks.Profiles;

// What is in ModesMore.cs.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		private ButtonSourceDto? _PausedWhile;

		/// <returns>Null for everything else.</returns>
		private static MacroActionDto? ToModeStep(IMacroAction action) => action is Macros.BackToPreviousLayerAction ? new PreviousLayerActionDto() : null;

		/// <inheritdoc cref="ToModeStep"/>
		private LayerControlDto? ToPreviousLayer(IConfigurableRoute control) => control is not LayerBackRoute back ? null : new PreviousLayerDto
		{
			Id = UniqueId("lc-" + Hash($"previous|{Key(back.Source)}"), _Ids), Source = Source(back.Source),
		};

		private static LayerDto WithMore(LayerDto dto, Layer layer) => layer.TakesOverNothing ? dto with { TakesOverNothing = true } : dto;

		/// <summary>Before the document is made: the button can have a device that nothing else uses.</summary>
		private void ReadModesMore() => _PausedWhile = source.PauseWhilePressed is { } paused ? Condition(paused) : null;

		//TODO: what runs together with it.
		private ProfileDocument WithModesMore(ProfileDocument document) => document with
		{
			StartsIn = source.LastLayer is not null ? new() { LastUsed = true }
				: source.StartLayer is { } start && !ProfileIds.IsMain(start.LayerName) ? new() { Layer = LayerId(start) } : null,
			PausedWhile = _PausedWhile,
		};
	}
}