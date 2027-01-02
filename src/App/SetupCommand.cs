using SharpSticks.LinuxOutput;

namespace SharpSticks.App;

/// <summary><c>sharpsticks setup [uinput] [--check | --yes | --remove]</c>: what has to be done once on a PC, see <see cref="UinputSetup"/>.</summary>
internal static class SetupCommand
{
	public const string Verb = "setup";

	/// <param name="arguments">What follows after the verb.</param>
	/// <returns>The exit code, or null if the arguments make no sense.</returns>
	public static int? Run(ReadOnlySpan<string> arguments)
	{
		if (SetupOptions.Parse(arguments) is not { } options)
		{
			return null;
		}

		if (!OperatingSystem.IsLinux())
		{
			//TODO: look whether vJoy is there, and has what the profiles use.
			Console.WriteLine("There is nothing to set up on this system. On Windows, SharpSticks needs vJoy, which has its own setup.");
			return 0;
		}

		return new UinputSetup(new LinuxSetupSystem(), Environment.ProcessPath!).Run(options, Console.In, Console.Out);
	}
}
