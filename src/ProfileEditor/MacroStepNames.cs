using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The words for the steps that do more than press something, as their lines have them.</summary>
internal static partial class MacroStepNames
{
	/// <summary>Null for every other step.</summary>
	public static (string Action, string What)? Of(MacroActionDto action, RouteText text) => action switch
	{
		WaitHeldDto { Settings: { } settings } => ("Wait", $"the time of “{text.Settings(settings)}”"),
		WaitHeldDto => ("Wait", "the usual time"),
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

	/// <summary>How long the usual time of a wait is in a mode, such as "50 ms".</summary>
	/// <param name="document">The profile, or a version of it.</param>
	/// <param name="ofThisPc">What is set for all profiles.</param>
	/// <param name="mode">Null for the main mode.</param>
	/// <param name="named">The id of the named settings that the wait has.</param>
	public static string UsualTime(ProfileDocument document, StoredDefaults? ofThisPc, string? mode, string? named = null)
	{
		var counting = SharedSettingLevels.Of(document, ofThisPc, SharedValue.Of(SharedSettingTypes.Macros, "heldMs") with { Mode = mode, Named = named })[0];
		return string.Create(CultureInfo.InvariantCulture, $"{SharedSettingLevels.Number(counting.Value) ?? 0.0:0.##} ms");
	}

	/// <summary>A sentence of <see cref="ModeSteps.Say"/> in pieces, with the times of <see cref="ModeStep.Time"/> by themselves.</summary>
	public static IEnumerable<(string Text, bool IsTime)> Pieces(string said)
	{
		var at = 0;
		foreach (Match time in UsualTimes().Matches(said))
		{
			yield return (said[at..time.Index], false);
			yield return (said.Substring(time.Index, time.Length), true);
			at = time.Index + time.Length;
		}

		yield return (said[at..], false);
	}

	[GeneratedRegex(@"(?<=\bwait the (?:usual time|time of “[^”]*”)) \([\d.]+ ms\)")]
	private static partial Regex UsualTimes();

	/// <summary>The steps of a mode, or of a macro in it, with <see cref="ModeStep.Time"/>.</summary>
	/// <inheritdoc cref="UsualTime"/>
	public static ImmutableArray<ModeStep> WithTimes(ImmutableArray<ModeStep> steps, ProfileDocument document, StoredDefaults? ofThisPc, string? mode)
	{
		return [..steps.Select(step => step.Actions[0] is WaitHeldDto wait ? step with { Time = UsualTime(document, ofThisPc, mode, wait.Settings) } : step)];
	}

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
