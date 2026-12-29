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

		private AxisSourceDto ComputedAxis(IComputedAxisSource axis, bool invert = false, double deadzone = 0) =>
			ComputedId(axis) is { } id
				? new ComputedAxisSourceDto { Source = id, Invert = Unless(invert, false), Deadzone = Unless(deadzone, 0) }
				: new UnsupportedAxisSourceDto { Description = Describe(axis), Reason = ReasonFor(axis) };

		private ButtonSourceDto ComputedButton(IButtonSource button) =>
			ComputedId(button) is { } id
				? new ComputedButtonSourceDto { Source = id }
				: new UnsupportedButtonSourceDto { Description = Describe(button), Reason = ReasonFor(button) };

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

			var id = UniqueId(Slug(kind.Schema.Type, "computed"), _Ids);
			_ComputedIds.Add(computed, id);
			_Computed.Add(id, new()
			{
				Type = kind.Schema.Type, Package = kind.Schema.Package, Settings = settings,
				Inverted = BuiltInSources.IsInverted(computed) ? true : null,
			});
			return id;
		}
	}
}
