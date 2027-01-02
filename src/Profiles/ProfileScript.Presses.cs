namespace SharpSticks.Profiles;

// Ways to press a button, see PressSourceDto.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		private string Press(PressSourceDto press)
		{
			var button = Source(press.Source);
			var ms = press.Ms is { } time ? ScriptNames.Number(time) : null;
			var times = press.Settings is { } chosen ? $"times: {ChosenSettings(chosen)}" : null;
			string?[] arguments = press.How switch
			{
				PressHow.Tapped or PressHow.PressedOnce => [ms, Argument("pulseMs", press.PulseMs), times],
				PressHow.HeldFor or PressHow.PressedTwice or PressHow.ToggledOrHeld => [ms, times],
				PressHow.Toggled => [],
				PressHow.PressedWhile => [Source(press.While!)],
				_ => throw Unknown(press.How),
			};
			return Call($"{(IsJoined(button) ? $"({button})" : button)}.{press.How}", arguments);
		}

		/// <summary>For what a script can say as soon as the library has it.</summary>
		private static NotWrittenException NotBuilt(string what) => new($"SharpSticks can't write {what} yet.");
	}
}
