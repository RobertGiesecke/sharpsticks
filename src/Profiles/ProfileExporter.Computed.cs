namespace SharpSticks.Profiles;

// Sources that are worked out from other inputs, also the states that the library has itself.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		private readonly ImmutableSortedDictionary<string, ComputedSourceDto>.Builder _Computed =
			ImmutableSortedDictionary.CreateBuilder<string, ComputedSourceDto>();

		/// <summary>By the source itself: equal ones are one source for the runtime too. An empty id is one that can't be stored.</summary>
		private readonly Dictionary<object, string> _ComputedIds = [];

		private AxisSourceDto ComputedAxis(INumberSource axis, bool invert = false, double deadzone = 0) =>
			ComputedId(axis) is { } id
				? new ComputedAxisSourceDto { Source = id, Invert = Unless(invert, false), Deadzone = Unless(deadzone, 0) }
				: new UnsupportedAxisSourceDto { Description = Describe(axis), Reason = ReasonFor(axis) };

		private ButtonSourceDto ComputedButton(IButtonSource button) =>
			ComputedId(button) is { } id
				? new ComputedButtonSourceDto { Source = id }
				: new UnsupportedButtonSourceDto { Description = Describe(button), Reason = ReasonFor(button) };

		/// <summary>For a mode or a rule, which can have an expression themselves. One with a name, or that something else uses too, is a state.</summary>
		private ButtonSourceDto Condition(IButtonSource button) =>
			BuiltInSources.IsExpression(button) && !_ComputedIds.ContainsKey(button) && DeclaredNames.Find(button) is null ? Tree(button) : Source(button);

		private ButtonSourceDto Tree(IButtonSource button)
		{
			switch (button)
			{
				case CombinedState combined:
					return new GroupSourceDto { Of = combined.Kind, Parts = [..combined.Parts.OrEmpty().Select(Part)] };
				case ComparedState compared:
					return new CompareSourceDto
					{
						Value = Source(compared.Value), Sign = compared.Sign, Number = compared.Other is null ? compared.Number : null, Other = compared.Other is { } other ? Source(other) : null,
					};
				case RangeState { IsZone: false } range:
					return new RangeSourceDto { Value = Source(range.Value), Lower = Limit(range.Lower), Upper = Limit(range.Upper) };
				case LayerState layer:
					return new LayerSourceDto { Layer = LayerId(layer.Layer) };
				case InvertedButton inverted:
					return Expressions.Not(Part(inverted.Button));
				default:
					return Source(button);
			}

			RangeLimitDto Limit(RangeLimit limit) => new() { Number = limit.Other is null ? limit.Number : null, Other = limit.Other is { } other ? Source(other) : null, IsIncluded = limit.IsIncluded };

			// What is turned around is usually a state that other places use as it is.
			ButtonSourceDto Part(IButtonSource part) => _ComputedIds.ContainsKey(part) || DeclaredNames.Find(part) is not null ? Source(part) : part switch
			{
				AxisZoneState { Inverted: true } zone => new NotSourceDto { Source = Source(zone with { Inverted = false }) },
				ToggleState { Inverted: true } toggle => new NotSourceDto { Source = Source(toggle with { Inverted = false }) },
				_ => Tree(part),
			};
		}

		/// <summary>What an extension offers stands in the conditions themselves, unless it has a name or something else uses it too.</summary>
		private ProfileDocument ReadDirectly(ProfileDocument document)
		{
			// Of each type only once: the list comes from the code of the extension.
			var schemas = new Dictionary<CustomKind, CustomSchema>();
			foreach (var (id, computed) in _Computed.ToArray())
			{
				if (computed is { Name: null, Inverted: not true } && BuiltInSources.Find(computed.Type, computed.Package) is null
				    && source.CustomTypes?.Find(computed.Type, computed.Package) is { } kind && DirectSources.EntryOf(SchemaOf(kind), computed.Settings) is not null)
				{
					document = DirectSources.Instead(document, id) ?? document;
				}
			}

			return document;

			CustomSchema SchemaOf(CustomKind kind) => schemas.TryGetValue(kind, out var known) ? known : schemas[kind] = CustomEntries.Describe(kind, kind.Schema, static _ => { });
		}

		private string ReasonFor(object computed) => KindOf(computed, CustomCategories.Source) is null ? Unsupported : NotWritten;

		private string? ComputedId(object computed)
		{
			if (KindOf(computed, CustomCategories.Source) is not { } kind)
			{
				return null;
			}

			if (_ComputedIds.TryGetValue(computed, out var known))
			{
				return known.Length == 0 ? null : known;
			}

			// What it reads is written on the way, so that comes first.
			if (Values(kind, computed) is not { } settings)
			{
				_ComputedIds.Add(computed, string.Empty);
				return null;
			}

			if (computed is AxisZoneState { Margin: null } zone && KeptMargin(zone.Axis, zone.Settings) is { } margin)
			{
				settings[BuiltInSources.Settings.Margin] = margin;
			}

			var id = UniqueId(Slug(kind.Schema.Type, "computed"), _Ids);
			_ComputedIds.Add(computed, id);
			_Computed.Add(id, new()
			{
				Name = DeclaredNames.Find(computed), Type = kind.Schema.Type, Package = kind.Schema.Package, Settings = settings,
				Inverted = BuiltInSources.IsInverted(computed) ? true : null,
				IsListed = BuiltInSources.IsZone(new() { Type = kind.Schema.Type, Package = kind.Schema.Package, Settings = settings }) && !DeclaredNames.IsListed(computed) ? false : null,
			});
			return id;
		}
	}
}
