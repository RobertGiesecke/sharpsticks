using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The words for the steps that do more than press something, as their lines have them.</summary>
internal static class MacroStepNames
{
	/// <summary>Null for every other step.</summary>
	public static (string Action, string What)? Of(MacroActionDto action, RouteText text) => action switch
	{
		WaitHeldDto => ("Wait", "as long as a key is held"),
		WaitForPressDto => ("Wait", "for the next press"),
		WaitForReleaseDto => ("Wait", "until it is let go"),
		MoveAxisDto move => ("Move", string.Create(CultureInfo.InvariantCulture, $"{text.Target(new AxisTargetDto { Output = move.Output, Axis = move.Axis }).Name} to {move.To:0.###}")),
		PlaySoundDto sound => ("Play", sound.File),
		SayDto { Text: { } said } => ("Say", $"“{said}”"),
		SayDto => ("Say", "the name of the mode"),
		StartProgramDto start => ("Start", FileOf(start.Program)),
		StartProfileDto start => ("Start profile", ProfileNames.Current.Of(start.Profile)),
		StopProfileDto => ("Stop", "this profile"),
		_ => null,
	};

	/// <summary>The name of a program without its folder. The page runs in a browser, where a path of Windows is only a text.</summary>
	public static string FileOf(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..] is { Length: > 0 } file ? file : path;

	/// <summary>
	/// The program and its arguments in what somebody has typed or pasted. Without quotes, a path with spaces ends where the name of a program of
	/// Windows does, and if there is none, all of it is the path.
	/// </summary>
	/// <returns>Null for no text.</returns>
	public static (string Program, string? Arguments)? ReadCommand(string typed)
	{
		var text = typed.Trim();
		if (text.Length == 0)
		{
			return null;
		}

		if (text[0] == '"')
		{
			var end = text.IndexOf('"', 1);
			return end < 0 ? (text[1..], null) : (text[1..end], Given(text[(end + 1)..]));
		}

		return text.IndexOf(".exe ", StringComparison.OrdinalIgnoreCase) is >= 0 and var at ? (text[..(at + 4)], Given(text[(at + 5)..])) : (text, null);

		static string? Given(string rest) => rest.Trim() is { Length: > 0 } arguments ? arguments : null;
	}

	/// <summary>A command as the user types it, with quotes around a program with spaces.</summary>
	public static string Command(StartProgramDto start) =>
		(start.Program.Contains(' ') ? $"\"{start.Program}\"" : start.Program) + (start.Arguments is { Length: > 0 } arguments ? $" {arguments}" : null);
}
