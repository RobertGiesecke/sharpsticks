namespace SharpSticks.Profiles;

// Hats as outputs, see OutputHatTargetDto. How many an output has (OutputDto.HatCount) is read where the outputs are opened.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		private ButtonTarget ToOutputHat(OutputHatTargetDto hat) => Hat(hat.Output, hat.Hat, hat.Direction);
		private IMacroAction ToPressHat(PressHatDto press) => Hat(press.Output, press.Hat, press.Direction).Press();
		private IMacroAction ToReleaseHat(ReleaseHatDto release) => Hat(release.Output, release.Hat, release.Direction).Release();

		private OutputHatBinding Hat(string output, int hat, HatDirection direction) => new(OutputId(output), hat, direction);
	}
}
