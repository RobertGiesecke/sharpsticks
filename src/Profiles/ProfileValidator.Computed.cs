using System.Text.Json;

namespace SharpSticks.Profiles;

// Sources that are worked out from other inputs.
public static partial class ProfileValidator
{
	private sealed partial class Walker
	{
		private readonly ImmutableSortedDictionary<string, ComputedSourceDto> _Computed =
			profile.Document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty;

		/// <summary>The settings of a computed source are being checked, and it can only read real inputs.</summary>
		private bool _IsInComputed;

		private void CheckComputedSources()
		{
			_IsInComputed = true;
			foreach (var (id, source) in _Computed)
			{
				CheckCustom(source, CustomCategories.Source, $"computed.{id}");
			}

			_IsInComputed = false;
		}

		/// <param name="id">Which one is used.</param>
		/// <param name="output">What it has to give here, one of <see cref="CustomOutputs"/>.</param>
		/// <param name="path">Where it is used.</param>
		private void CheckComputed(string id, string output, string path)
		{
			if (_IsInComputed)
			{
				Error("computed.nested", path, "A computed source can't read another one yet.");
				return;
			}

			if (!_Computed.TryGetValue(id, out var source))
			{
				Error("computed.unknown", $"{path}.source", $"There is no computed source '{id}'.");
				return;
			}

			// An unknown type is reported at the source itself.
			if (customTypes.Find(source, CustomCategories.Source)?.Schema.Output is { } actual && actual != output)
			{
				Error("computed.output", $"{path}.source",
					$"'{source.Name ?? id}' gives {Article(actual)}, and this needs {Article(output)}.");
			}

			static string Article(string output) => output == CustomOutputs.Axis ? "an axis" : $"a {output}";
		}

		/// <summary>A shared curve is checked where it is defined, so only this finds what it leads to.</summary>
		private bool LeadsToComputed(string curveId, HashSet<string> visited)
		{
			return visited.Add(curveId) && _Curves.TryGetValue(curveId, out var curve)
				&& Contains(JsonSerializer.SerializeToElement(curve, ProfileJsonContext.Default.ModifierDto));

			// Looks at the JSON, because the settings of a custom type can have a source anywhere.
			bool Contains(JsonElement value) => value.ValueKind switch
			{
				JsonValueKind.Array => value.EnumerateArray().Any(Contains),
				JsonValueKind.Object => HasText(value, ProfileJson.Discriminator) == ComputedSourceDto.Kind
				                        || HasText(value, "curve") is { } reference && LeadsToComputed(reference, visited)
				                        || value.EnumerateObject().Any(property => Contains(property.Value)),
				_ => false,
			};

			static string? HasText(JsonElement value, string name) =>
				value.TryGetProperty(name, out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
		}
	}
}
