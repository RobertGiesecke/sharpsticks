using System.Globalization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The steps that have fields of their own below their line, and what those say.</summary>
public static class MacroStepFields
{
	public static bool Has(MacroActionDto action) => action is WaitForPressDto or MoveAxisDto or PlaySoundDto or SayDto or StartProgramDto or StartProfileDto;

	/// <summary>What the line of a step leaves out, such as ", waits for the end".</summary>
	public static string? More(MacroActionDto action) => action switch
	{
		WaitForPressDto { StartOverAfterMs: { } after } => Number($", starts over after {after:0.##} ms"),
		MoveAxisDto { OverMs: > 0.0 and var over } => Number($" over {over:0.##} ms"),
		PlaySoundDto sound => (sound.Volume is { } volume ? Number($" at {volume * 100.0:0.##} %") : null) + End(sound.WaitForEnd),
		SayDto say => (say.Voice is { } voice ? $" with {voice}" : null) + (say.Speed is { } speed ? Number($" at speed {speed:0.##}") : null) + End(say.WaitForEnd),
		StartProgramDto start => (start.Arguments is { Length: > 0 } arguments ? $" {arguments}" : null) + (start.WorkingFolder is { Length: > 0 } folder ? $" in {folder}" : null),
		UnsupportedActionDto { Why: { } why } => $": {why}",
		_ => null,
	};

	private static string? End(bool? waits) => waits switch { true => ", waits for the end", false => ", doesn’t wait for the end", null => null };
	private static string Number(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
