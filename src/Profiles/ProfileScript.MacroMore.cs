namespace SharpSticks.Profiles;

// What is in MacroMore.cs.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		/// <summary>Settings of a ButtonMacroRoute.</summary>
		private static IEnumerable<string?> MacroMore(MacroRouteDto macro)
		{
			yield return macro.Repeat is null ? null : throw NotBuilt("a macro that repeats");
			yield return macro.OthersWait != true ? null : throw NotBuilt("a macro that lets others wait");
		}

		/// <summary>The steps of MacroMore.cs.</summary>
		private string MacroStep(MacroActionDto action) => action switch
		{
			WaitForPressDto => throw NotBuilt("the step “Wait for the next press”"),
			MoveAxisDto => throw NotBuilt("the step “Move an axis”"),
			PlaySoundDto => throw NotBuilt("the step “Play a sound”"),
			SayDto => throw NotBuilt("the step “Say”"),
			StartProgramDto => throw NotBuilt("the step “Start a program”"),
			StartProfileDto => throw new NotWrittenException("Only the app can start another profile."),
			StopProfileDto => throw NotBuilt("the step “Stop”"),
			_ => throw Unknown(action),
		};

		private string MouseMove(MouseMoveTargetDto move) => throw NotBuilt("a steady movement of the mouse");
	}
}
