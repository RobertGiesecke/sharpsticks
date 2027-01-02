namespace SharpSticks.Profiles;

// Hats as outputs, see OutputHatTargetDto.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		//TODO: output.BindHat(1, HatDirection.Up), with its name from OutputDto.HatNames, as OutputButton does it.
		private string OutputHat(string output, int hat, HatDirection direction) => throw NotBuilt("a hat as an output");

		//TODO: an argument of DeclaredOutputDevices.Register.
		private static string HatCount(OutputDto output) => output.HatCount is > 0 ? throw NotBuilt("how many hats an output has") : string.Empty;
	}
}
