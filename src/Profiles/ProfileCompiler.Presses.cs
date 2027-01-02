using System.Text.Json;

namespace SharpSticks.Profiles;

// Ways to press a button, see PressSourceDto.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		/// <summary>In front of the names below. No id of a state can have it.</summary>
		private const string PressName = "press:";

		/// <summary>
		/// What stays switched on, by a name that another process finds too: what the profile says about it. So it is the same one there,
		/// wherever it is used, until the user changes it.
		/// </summary>
		private readonly Dictionary<string, IButtonSource> _Presses = new(StringComparer.Ordinal);

		private IButtonSource ToPress(PressSourceDto press)
		{
			var button = Source(press.Source);
			var times = Chosen<TapTimes>(press.Settings);
			IButtonSource source = press.How switch
			{
				PressHow.Tapped => button.Tapped(press.Ms, press.PulseMs, times),
				PressHow.HeldFor => button.HeldFor(press.Ms, times),
				PressHow.PressedTwice => button.PressedTwice(press.Ms, times),
				PressHow.PressedOnce => button.PressedOnce(press.Ms, press.PulseMs, times),
				PressHow.Toggled => button.Toggled(),
				PressHow.ToggledOrHeld => button.ToggledOrHeld(press.Ms, times),
				PressHow.PressedWhile => button.PressedWhile(Source(press.While!)),
				_ => throw Unknown(press.How),
			};
			if (press.How is PressHow.Toggled or PressHow.ToggledOrHeld)
			{
				_Presses[PressName + JsonSerializer.Serialize(press, ProfileJsonContext.Default.PressSourceDto)] = source;
			}

			return source;
		}

		private HandoverNames HandoverNames() => new()
		{
			Toggles = Named<ToggleState>(_Computed).AddRange(Named<ToggleState>(_Presses)),
			Presses = Named<PressState>(_Presses),
			MouseSticks = _MouseSticks.ToImmutableDictionary(StringComparer.Ordinal),
		};

		private static ImmutableDictionary<string, TState> Named<TState>(IEnumerable<KeyValuePair<string, object>> sources) where TState : class =>
			sources.Where(static source => source.Value is TState).ToImmutableDictionary(static source => source.Key, static source => (TState)source.Value, StringComparer.Ordinal);

		private static ImmutableDictionary<string, TState> Named<TState>(IEnumerable<KeyValuePair<string, IButtonSource>> sources) where TState : class =>
			Named<TState>(sources.Select(static source => KeyValuePair.Create(source.Key, (object)source.Value)));
	}
}
