namespace SharpSticks.Profiles;

// Ways to press a button, see PressSourceDto.
public static partial class ProfileValidator
{
	private sealed partial class Walker
	{
		private void CheckPress(PressSourceDto press, string path)
		{
			// Anything that can be on and off can be pressed in this way, also an expression.
			CheckCondition(press.Source, $"{path}.source");
			if (press.While is { } condition)
			{
				CheckCondition(condition, $"{path}.while");
				if (press.How != PressHow.PressedWhile)
				{
					Error("value.unexpected", $"{path}.while", "Only “pressed while” has a condition.");
				}
			}
			else if (press.How == PressHow.PressedWhile)
			{
				Error("press.while", $"{path}.while", "Say what has to be true when the button is pressed.");
			}

			if (press.Ms is not null && !PressSourceDto.HasTime(press.How))
			{
				Error("value.unexpected", $"{path}.ms", press.How == PressHow.PressedWhile ? "This counts at once, so it has no time." : "Each press switches this, however long it is. So it has no time.");
			}

			if (press.PulseMs is not null && !PressSourceDto.HasPulse(press.How))
			{
				Error("value.unexpected", $"{path}.pulseMs", "This is on for as long as the button is held, so it has no pulse.");
			}

			CheckDuration(press.Ms, $"{path}.ms", allowZero: false);
			CheckDuration(press.PulseMs, $"{path}.pulseMs", allowZero: false);
			CheckNamed(press.Settings, SharedSettingTypes.Taps, $"{path}.settings");
		}
	}
}
