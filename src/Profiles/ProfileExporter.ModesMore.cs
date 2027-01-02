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

		private ProfileDocument WithModesMore(ProfileDocument document)
		{
			document = document with
			{
				StartsIn = source.LastLayer is not null ? new() { LastUsed = true }
					: source.StartLayer is { } start && !ProfileIds.IsMain(start.LayerName) ? new() { Layer = LayerId(start) } : null,
				PausedWhile = _PausedWhile,
			};

			var companions = ImmutableArray.CreateBuilder<CompanionDto>();
			foreach (var companion in source.Companions.OrEmpty())
			{
				if (KindOf(companion, CustomCategories.Companion) is not { } kind || Values(kind, companion) is not { } values)
				{
					_OwnNotes.Add(new() { Code = "companion.not-exported", Text = $"what runs beside the script: {Describe(companion)}" });
				}
				else if (companions.All(other => other.Key != CompanionDto.KeyOf(kind.Schema.Type, kind.Schema.Package)))
				{
					companions.Add(new() { Type = kind.Schema.Type, Package = kind.Schema.Package, Settings = values });
				}
				else
				{
					_OwnNotes.Add(new() { Code = "companion.twice", Text = $"a second “{kind.Schema.Label ?? kind.Schema.Type}” that runs beside the script. A profile has each only once" });
				}
			}

			return companions.Count == 0 && source.Companions.OrEmpty().IsEmpty ? document : document with
			{
				Companions = companions.Count > 0 ? companions.ToImmutable() : null,
				// Writing them can add to these.
				Packages = _Packages.Count > 0 ? [.._Packages.Values] : null,
				Devices = _Devices.Values.ToImmutableSortedDictionary(static d => d.Alias, static d => d.Dto),
				Outputs = _Outputs.ToImmutableSortedDictionary(static o => o.Value.Id, o => ToOutput(o.Key, o.Value.Names)),
				Origin = document.Origin! with { Notes = Notes() },
			};
		}
	}
}