using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>An entry of <see cref="ProfileDocument.Computed"/> and the object that was made from it. For live values.</summary>
public sealed record ComputedOrigin
{
	public required string Id { get; init; }

	/// <summary>
	/// An <see cref="IAxisSource"/> or <see cref="IButtonSource"/>. For a state that is just a button or a
	/// program, it is that one, which other parts of the profile can use too.
	/// </summary>
	public required object Source { get; init; }
}

// Sources that are worked out from other inputs.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		/// <summary>Only those that something uses. The others don't run, and don't need their devices.</summary>
		private readonly Dictionary<string, object> _Computed = [];

		/// <summary>Those that are being made, each because the one before reads it.</summary>
		private readonly List<string> _ComputedPath = [];

		private object Computed(string id)
		{
			if (_Computed.TryGetValue(id, out var source))
			{
				return source;
			}

			var start = _ComputedPath.IndexOf(id);
			if (start >= 0)
			{
				// The validator finds this first. Here it only keeps the program from running out of stack.
				string[] circle = [.._ComputedPath[start..]];
				throw new ProfileException(new ProfileProblem
				{
					Severity = ProblemSeverity.Error, Code = "computed.cycle", Path = $"computed.{id}", Ids = [..circle],
					Message = CircleText.Reads([..circle.Select(entry => DirectSources.NameOf(entry, _Document.Computed![entry]))]),
				});
			}

			var dto = _Document.Computed![id];
			_ComputedPath.Add(id);
			source = ToCustom(dto);
			_ComputedPath.RemoveAt(_ComputedPath.Count - 1);
			if (dto.Inverted == true)
			{
				source = ((IButtonSource)source).Inverted();
			}

			if (IsTunable && source is ValueAxisSource { Smoothing: { } smoothing } axis)
			{
				source = axis with { Smoothing = smoothing with { Id = CurveTunes.OfAxis(id) } };
			}

			if (source is MovedAxis moved)
			{
				// Its name lets the next process of the profile go on from where it is.
				source = moved with { Id = CurveTunes.OfAxis(id) };
			}

			_Computed.Add(id, source);
			return source;
		}

		/// <summary>After everything else, so that what is still missing is unused.</summary>
		private ImmutableArray<IButtonSource> UnusedStates()
		{
			var states = ImmutableArray.CreateBuilder<IButtonSource>();
			string[] unused = [..(_Document.Computed?.Keys ?? []).Where(id => !_Computed.ContainsKey(id))];
			foreach (var id in unused.Where(id => NeedsNoOtherClass(id) || IsWatch && !HasNoClass(id)))
			{
				try
				{
					// The runtime only takes states, and a comparison is one that reads the number, or the axis made from it. Nobody sees the comparison itself.
					states.Add(Computed(id) is var source && source is INumberSource number ? new ComparedState { Value = number, Sign = CompareSign.Greater } : (IButtonSource)source);
				}
				catch (Exception exception) when (exception is ProfileException or CustomTypeException)
				{
					// One of its devices isn't assigned, or its class can't be made. It has no value then, and nothing else misses it.
					_ComputedPath.Clear();
				}
			}

			return states.ToImmutable();
		}

		private bool HasNoClass(string id) =>
			_Document.Computed?.TryGetValue(id, out var source) == true && customTypes.Find(source.Type, source.Package)?.Create is null;

		/// <summary>See <see cref="ProfileCompiler.Compile(LoadedProfile,IReadOnlyDictionary{string,int},CustomKinds,bool,bool,bool)"/>.</summary>
		public bool IsWatch { get; init; }

		private bool NeedsNoOtherClass(string id)
		{
			return _Computed.ContainsKey(id)
			       || _Document.Computed!.TryGetValue(id, out var source) && BuiltInSources.Find(source.Type, source.Package) is not null && Check(source.Settings);

			bool Check(JsonNode? value) => value switch
			{
				JsonObject settings =>
					(settings[ProfileJson.Discriminator] is not JsonValue kind || !kind.TryGetValue(out string? name) || name != ComputedSourceDto.Kind
					 || settings["source"] is JsonValue text && text.TryGetValue(out string? source) && NeedsNoOtherClass(source))
					&& settings.All(property => Check(property.Value)),
				JsonArray items => items.All(Check),
				_ => true,
			};
		}

		/// <summary>An axis as elsewhere, or a value, which only comparisons, zones and rules of outputs can read.</summary>
		private INumberSource Compared(AxisSourceDto dto) =>
			dto is ComputedAxisSourceDto { Source: var id } && _Document.Computed!.TryGetValue(id, out var source)
			&& customTypes.Find(source, CustomCategories.Source)?.Schema.Output == CustomOutputs.Value && !(IsLenient && HasNoClass(id))
				? (IComputedValueSource)Computed(id)
				: ModifierAxis(dto);

		private IAxisSource ComputedAxis(ComputedAxisSourceDto dto)
		{
			if (IsLenient && (HasNoClass(dto.Source) || BuiltInSources.IsAxis(_Document.Computed?.GetValueOrDefault(dto.Source)) && !NeedsNoOtherClass(dto.Source)))
			{
				return new SimulatedAxis(dto);
			}

			var source = (IComputedAxisSource)Computed(dto.Source);
			var binding = new ComputedAxisBinding { Source = source, Invert = dto.Invert ?? false, Deadzone = dto.Deadzone ?? 0 };
			return binding is { Invert: false, Deadzone: 0 } ? source : binding;
		}
	}
}
