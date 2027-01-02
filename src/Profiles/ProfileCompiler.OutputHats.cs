namespace SharpSticks.Profiles;

// Hats as outputs, see OutputHatTargetDto. How many an output has (OutputDto.HatCount) is read where the outputs are opened.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		//TODO: stick.BindHat(…).
		private ButtonTarget ToOutputHat(OutputHatTargetDto hat) => throw NotBuiltYet.Of("A hat as an output");

		private IMacroAction ToPressHat(PressHatDto press) => throw NotBuiltYet.Of("A step that presses a hat");
		private IMacroAction ToReleaseHat(ReleaseHatDto release) => throw NotBuiltYet.Of("A step that releases a hat");
	}
}
