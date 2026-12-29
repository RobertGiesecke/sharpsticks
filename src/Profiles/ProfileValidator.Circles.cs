using System.Text.Json;
using Collections.Pooled;

namespace SharpSticks.Profiles;

// Parts of a profile that lead back to themselves.
public static partial class ProfileValidator
{
	/// <inheritdoc cref="CircleWork.Steps"/>
	internal static long CircleSteps => CircleWork.Steps;

	private sealed partial class Walker
	{
		private void CheckCircles()
		{
			// Nearly all profiles end here.
			if (_Computed.IsEmpty)
			{
				return;
			}

			using var graph = new CircleGraph();
			// An entry and a curve can have the same id, which is an error of its own.
			using var nodes = new PooledDictionary<(bool IsCurve, string Id), int>(_Computed.Count + _Curves.Count);
			foreach (var (id, source) in _Computed)
			{
				nodes.Add((false, id), graph.Add(id, Name(source.Name, id)));
			}

			foreach (var (id, curve) in _Curves)
			{
				nodes.Add((true, id), graph.Add(id, Name(curve.Name, id)));
			}

			foreach (var (id, source) in _Computed)
			{
				AddReads(nodes[(false, id)], CustomValueJson.ToElement(source.Settings));
			}

			foreach (var (id, curve) in _Curves)
			{
				AddReads(nodes[(true, id)], JsonSerializer.SerializeToElement(curve, ProfileJsonContext.Default.ModifierDto));
			}

			// It is reported at a source. Curves that only refer to each other have a problem of their own.
			foreach (var circle in graph.Find(node => node < _Computed.Count))
			{
				_Problems.Add(new()
				{
					Severity = ProblemSeverity.Error, Code = "computed.cycle", Path = $"computed.{graph.IdOf(circle[0])}",
					Message = CircleText.Reads([..circle.Select(graph.NameOf)]), Ids = [..circle.Select(graph.IdOf)],
				});
			}

			static string Name(string? name, string id) => string.IsNullOrWhiteSpace(name) ? id : name;

			// Looks at the JSON, because the settings of a custom type can have a source or a curve anywhere.
			void AddReads(int from, JsonElement value)
			{
				CircleWork.Steps++;
				switch (value.ValueKind)
				{
					case JsonValueKind.Array:
						foreach (var item in value.EnumerateArray())
						{
							AddReads(from, item);
						}

						break;
					case JsonValueKind.Object:
						if (StringIn(value, ProfileJson.Discriminator) == ComputedSourceDto.Kind && StringIn(value, "source") is { } source
						    && nodes.TryGetValue((false, source), out var computed))
						{
							graph.Connect(from, computed);
						}

						if (StringIn(value, "curve") is { } reference && nodes.TryGetValue((true, reference), out var curve))
						{
							graph.Connect(from, curve);
						}

						foreach (var property in value.EnumerateObject())
						{
							AddReads(from, property.Value);
						}

						break;
				}
			}
		}
	}
}
