namespace SharpSticks.Profiles;

// Sources that are worked out from other inputs.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		private readonly ImmutableSortedDictionary<string, ComputedSourceDto>.Builder _Computed =
			ImmutableSortedDictionary.CreateBuilder<string, ComputedSourceDto>();

		/// <summary>By the source itself: equal ones are one source for the runtime too. An empty id is one that can't be stored.</summary>
		private readonly Dictionary<object, string> _ComputedIds = [];

		/// <summary>The settings of a computed source are being written, and those can't use another one.</summary>
		private bool _IsInComputed;

		private AxisSourceDto ComputedAxis(IComputedAxisSource axis, bool invert = false, double deadzone = 0) =>
			ComputedId(axis) is { } id
				? new ComputedAxisSourceDto { Source = id, Invert = Unless(invert, false), Deadzone = Unless(deadzone, 0) }
				: new UnsupportedAxisSourceDto { Description = Describe(axis), Reason = ReasonFor(axis) };

		private ButtonSourceDto ComputedButton(IComputedButtonSource button) =>
			ComputedId(button) is { } id
				? new ComputedButtonSourceDto { Source = id }
				: new UnsupportedButtonSourceDto { Description = Describe(button), Reason = ReasonFor(button) };

		private string ReasonFor(object computed) =>
			_IsInComputed || KindOf(computed, CustomCategories.Source) is null ? Unsupported : NotWritten;

		private string? ComputedId(object computed)
		{
			if (_IsInComputed || KindOf(computed, CustomCategories.Source) is not { } kind)
			{
				return null;
			}

			if (_ComputedIds.TryGetValue(computed, out var known))
			{
				return known.Length == 0 ? null : known;
			}

			_IsInComputed = true;
			var settings = Values(kind, computed);
			_IsInComputed = false;
			if (settings is null)
			{
				_ComputedIds.Add(computed, string.Empty);
				return null;
			}

			var id = UniqueId(Slug(kind.Schema.Type, "computed"), _Ids);
			_ComputedIds.Add(computed, id);
			_Computed.Add(id, new() { Type = kind.Schema.Type, Package = kind.Schema.Package, Settings = settings });
			return id;
		}
	}
}
