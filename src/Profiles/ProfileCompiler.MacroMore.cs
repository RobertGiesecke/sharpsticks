namespace SharpSticks.Profiles;

// What is in MacroMore.cs.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		/// <summary>Only called for a macro that repeats or lets others wait.</summary>
		private ButtonMacroRoute WithMore(ButtonMacroRoute route, MacroRouteDto macro) =>
			throw NotBuiltYet.Of(macro.Repeat is not null ? "A macro that repeats" : "A macro that lets others wait");

		/// <summary>The steps of <see cref="ToMacroStep"/>.</summary>
		private static bool IsMacroStep(MacroActionDto action) =>
			action is WaitForPressDto or MoveAxisDto or PlaySoundDto or SayDto or StartProgramDto or StartProfileDto or StopProfileDto;

		/// <param name="action">The step.</param>
		/// <param name="mode">The mode whose step it is, for a <see cref="SayDto"/> without a text. Null in a macro.</param>
		private IMacroAction ToMacroStep(MacroActionDto action, LayerDto? mode) => throw NotBuiltYet.Of(action switch
		{
			WaitForPressDto => "The step “Wait for the next press”",
			MoveAxisDto => "The step “Move an axis”",
			PlaySoundDto => "The step “Play a sound”",
			SayDto => "The step “Say”",
			StartProgramDto => "The step “Start a program”",
			StartProfileDto => "The step “Start another profile”",
			_ => "The step “Stop”",
		});

		private ButtonTarget ToMouseMove(MouseMoveTargetDto move) => throw NotBuiltYet.Of("A steady movement of the mouse");
	}
}
