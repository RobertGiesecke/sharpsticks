using System.Text.Json;

namespace SharpSticks.Profiles;

// Sources that are worked out from other inputs, also the states that the library has itself.
public static partial class ProfileValidator
{
	private sealed partial class Walker
	{
		private readonly ImmutableSortedDictionary<string, ComputedSourceDto> _Computed =
			profile.Document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty;

		private void CheckComputedSources()
		{
			foreach (var (id, source) in _Computed)
			{
				var path = $"computed.{id}";
				CheckCustom(source, CustomCategories.Source, path);
				if (source.Inverted == true && OutputOf(source) is CustomOutputs.Axis or CustomOutputs.Value)
				{
					Error("computed.inverted.axis", $"{path}.inverted", "Only a button can be inverted here. Invert the axis where it is used.");
				}

				if (source is { Type: BuiltInSources.AxisZone, Package: null })
				{
					CheckZone(CustomValueJson.ToElement(source.Settings), $"{path}.settings");
				}

				if (source is { Type: BuiltInSources.ValueZone, Package: null })
				{
					CheckValueZone(source, $"{path}.settings");
				}

				if (source is { Type: BuiltInSources.MovedAxis, Package: null })
				{
					CheckMovedAxis(source, $"{path}.settings");
				}

				if (BuiltInSources.IsAxis(source) && BuiltInSources.PointsIn(source) is { } points && BuiltInSources.FaultOf(points, source.Type == BuiltInSources.CenteredValueAxis) is var (at, fault))
				{
					Error("computed.axis.points", points.IsEmpty ? $"{path}.settings.{BuiltInSources.Settings.Points}" : $"{path}.settings.{BuiltInSources.Settings.Points}[{at}]", fault);
				}

				if (source.IsListed is not null && !BuiltInSources.IsZone(source))
				{
					Error("state.listed", $"{path}.isListed", "Only a zone can be left out of the states.");
				}

				if (!knowsWindowInFront && FocusWarnings.AsksForFront(source))
				{
					Warning(FocusWarnings.StateCode, path, FocusWarnings.State(source.Inverted == true));
				}
			}
		}

		private string? OutputOf(ComputedSourceDto source) => customTypes.Find(source, CustomCategories.Source)?.Schema.Output;

		/// <summary>Only what its description doesn't cover. A value of another type is reported already.</summary>
		private void CheckZone(JsonElement settings, string path)
		{
			var (min, max) = (Number(BuiltInSources.Settings.Min), Number(BuiltInSources.Settings.Max));
			if (min > max)
			{
				Error("state.zone.range", $"{path}.{BuiltInSources.Settings.Min}", "The zone starts above its end.");
			}
			else if (RangeOf(settings) is var (low, high) && (min < low || max > high))
			{
				Error("state.zone.range", $"{path}.{(min < low ? BuiltInSources.Settings.Min : BuiltInSources.Settings.Max)}",
					$"This axis goes from {Text(low)} to {Text(high)}.");
			}

			if (Number(BuiltInSources.Settings.Margin) < 0)
			{
				Error("state.zone.margin", $"{path}.{BuiltInSources.Settings.Margin}", "The margin can't be below 0.");
			}

			double? Number(string name) =>
				settings.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;
		}

		private void CheckValueZone(ComputedSourceDto zone, string path)
		{
			var settings = CustomValueJson.ToElement(zone.Settings);
			if (Number(BuiltInSources.Settings.Min) is not { } min || Number(BuiltInSources.Settings.Max) is not { } max)
			{
				return;
			}

			// Without the code of the extension, nobody knows. The runtime asks it.
			var isWhole = BuiltInSources.AxisIn(zone) is { } value ? NumberOf(value)?.IsWhole : null;
			if (min > max || min == max && isWhole == false)
			{
				Error("state.zone.range", $"{path}.{BuiltInSources.Settings.Min}", min > max ? "The zone starts above its end." : "The zone ends where it starts.");
			}
			else if (isWhole == true && Math.Ceiling(min) > Math.Floor(max))
			{
				Error("state.zone.range", $"{path}.{BuiltInSources.Settings.Min}", "No whole number fits between them.");
			}

			double? Number(string name) => settings.TryGetProperty(name, out var number) && number.ValueKind == JsonValueKind.Number ? number.GetDouble() : null;
		}

		/// <summary>The range that the axis of a zone is read in. Null if it has none, or if something is wrong with the axis.</summary>
		private (double Low, double High)? RangeOf(JsonElement zone)
		{
			AxisSourceDto source;
			try
			{
				source = CustomValueJson.Read(zone.GetProperty(BuiltInSources.Settings.Axis), ProfileJsonContext.Default.AxisSourceDto);
			}
			catch (Exception exception) when (exception is JsonException or ProfileException or KeyNotFoundException or InvalidOperationException)
			{
				return null;
			}

			return RangeOf(source);
		}

		/// <summary>The same for an axis that is compared.</summary>
		private (double Low, double High)? RangeOf(AxisSourceDto source)
		{
			return source switch
			{
				DeviceAxisSourceDto axis when AxisReading.InModifier(profile.Devices, axis) is { IsChoiceMissing: false } reading =>
					reading.Mode == AxisMode.Unsigned ? (0, 1) : (-1, 1),
				MouseAxisSourceDto { Mode: not MouseAxisMode.Delta } => (-1, 1),
				ComputedAxisSourceDto computed when _Computed.TryGetValue(computed.Source, out var entry)
				                                    && customTypes.Find(entry, CustomCategories.Source)?.Schema is { Output: CustomOutputs.Axis } schema =>
					schema.Centered ? (-1, 1) : (0, 1),
				_ => null,
			};
		}

		/// <param name="id">Which one is used.</param>
		/// <param name="output">What it has to give here, one of <see cref="CustomOutputs"/>.</param>
		/// <param name="path">Where it is used.</param>
		private void CheckComputed(string id, string output, string path)
		{
			if (!_Computed.TryGetValue(id, out var source))
			{
				Error("computed.unknown", $"{path}.source", $"There is no computed source '{id}'.");
				return;
			}

			// An unknown type is reported at the source itself.
			if (OutputOf(source) is { } actual && actual != output)
			{
				Error("computed.output", $"{path}.source",
					$"'{DirectSources.NameOf(id, source)}' gives {Article(actual)}, and this needs {Article(output)}.");
			}

			static string Article(string output) => output == CustomOutputs.Axis ? "an axis" : $"a {output}";
		}
	}
}
