namespace SharpSticks.Profiles;

// Ways to press a button, see PressSourceDto.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		/// <summary>
		/// It is a state only with a name, or if it is one already because something else uses it. A toggle that is turned around is one
		/// too: only a state has that.
		/// </summary>
		/// <returns>Null for everything else.</returns>
		private ButtonSourceDto? ToPress(IButtonSource source)
		{
			if (source is not (PressState or ToggleState { Inverted: false }))
			{
				return null;
			}

			if (DeclaredNames.Find(source) is not null || _ComputedIds.ContainsKey(source))
			{
				return ComputedButton(source);
			}

			if (source is ToggleState toggle)
			{
				return new PressSourceDto { How = PressHow.Toggled, Source = Condition(toggle.Button) };
			}

			var press = (PressState)source;
			return new PressSourceDto
			{
				How = press.Kind switch
				{
					PressKind.Tapped => PressHow.Tapped,
					PressKind.HeldFor => PressHow.HeldFor,
					PressKind.PressedTwice => PressHow.PressedTwice,
					PressKind.PressedOnce => PressHow.PressedOnce,
					PressKind.PressedWhile => PressHow.PressedWhile,
					_ => PressHow.ToggledOrHeld,
				},
				Source = Condition(press.Button),
				While = press.While is { } condition ? Condition(condition) : null,
				Ms = press.Kind == PressKind.PressedWhile ? null : press.Ms,
				PulseMs = PressState.IsPulse(press.Kind) ? press.PulseMs : null,
				Settings = press.Kind == PressKind.PressedWhile ? null : ChosenSettings(press.Times),
			};
		}
	}
}
