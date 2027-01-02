using System.Globalization;
using SharpSticks.InputSynthesis;

namespace SharpSticks.LinuxNative;

/// <summary>Whether this user may make virtual devices, and what to say if not.</summary>
public static class UinputAccess
{
	/// <summary>Whoever may write to it can make virtual devices.</summary>
	public const string DevicePath = "/dev/uinput";

	private const string Sentence = "SharpSticks can't make virtual sticks yet.";
	private const string Explanation = "Your profiles can't run until that is allowed.";

	public const string Missing = $"{Sentence} {Explanation}";

	/// <summary>The same in the app and in a script.</summary>
	public const string Arguments = "setup uinput";

	public const int NoPermission = 13;
	private const int NoFile = 2;
	private const int NoDevice = 19;

	/// <summary>Opens it and closes it again. That makes no device.</summary>
	public static bool CanWrite(string path)
	{
		var file = LinuxLibc.Open(path, OpenFlags.WriteOnly | OpenFlags.NonBlock | OpenFlags.CloseOnExec);
		if (file < 0)
		{
			return false;
		}

		LinuxLibc.Close(file);
		return true;
	}

	/// <summary>
	/// With the whole path, because hardly anybody has the folder of the program in their PATH. Whoever copies it has decided, so it only
	/// asks for the password.
	/// </summary>
	public static string CommandOf(string program) => $"\"{program}\" {Arguments} --yes";

	/// <summary>Why a virtual device could not be made, for the user.</summary>
	/// <param name="error">What the system said when <see cref="DevicePath"/> was opened.</param>
	/// <param name="program">The program that runs.</param>
	public static RunObstacle Explain(int error, string? program)
	{
		if (error is not (NoPermission or NoFile or NoDevice))
		{
			return new()
			{
				Sentence = "SharpSticks can't make virtual sticks.", Explanation = string.Create(CultureInfo.InvariantCulture, $"{DevicePath} can't be opened (errno {error})."),
			};
		}

		// A script, and a program that the app has built for a profile, have names of their own.
		var isApp = program is not null && Path.GetFileName(program) == "sharpsticks";
		return new()
		{
			Sentence = Sentence,
			Explanation = isApp ? Explanation : $"{Explanation} Start SharpSticks or your script once with \"{Arguments}\".",
			Command = isApp ? CommandOf(program!) : null,
			NeedsSetup = true,
		};
	}
}
