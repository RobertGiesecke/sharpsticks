using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Short names for what a profile can have and the editor has no place for yet.</summary>
//TODO: whoever builds the place for one of them moves its name there.
internal static class NewKinds
{
	/// <summary>Behind the name of a button: "Trigger, pressed twice".</summary>
	public static string Name(PressHow how) => how switch
	{
		PressHow.Tapped => "tapped",
		PressHow.HeldFor => "held for a while",
		PressHow.PressedTwice => "pressed twice",
		PressHow.PressedOnce => "pressed once",
		PressHow.Toggled => "switched on and off",
		_ => "switched or held",
	};

	/// <summary>Null for every other modifier.</summary>
	public static string? Name(ModifierDto modifier) => modifier switch
	{
		PointCurveDto => modifier.Name ?? "Curve with points",
		RoundDeadzoneDto => modifier.Name ?? "Round deadzone",
		TrimDto => modifier.Name ?? "Trim",
		_ => null,
	};

	/// <summary>A step as two words and a name. Null for every other step.</summary>
	public static (string Action, string What)? Step(MacroActionDto action, RouteText text) => action switch
	{
		PressHatDto hat => ("Press", text.Target(new OutputHatTargetDto { Output = hat.Output, Hat = hat.Hat, Direction = hat.Direction }).Name),
		ReleaseHatDto hat => ("Release", text.Target(new OutputHatTargetDto { Output = hat.Output, Hat = hat.Hat, Direction = hat.Direction }).Name),
		MoveAxisDto move => ("Move", string.Create(CultureInfo.InvariantCulture, $"{text.Target(new AxisTargetDto { Output = move.Output, Axis = move.Axis }).Name} to {move.To:0.###}")),
		WaitForPressDto => ("Wait for the next press", string.Empty),
		PlaySoundDto sound => ("Play", sound.File),
		SayDto { Text: { } said } => ("Say", said),
		SayDto => ("Say the name of the mode", string.Empty),
		StartProgramDto start => ("Start", start.Program),
		StartProfileDto start => ("Start the profile", start.Profile),
		StopProfileDto => ("Stop the profile", string.Empty),
		PreviousLayerActionDto => ("Back to the mode before", string.Empty),
		_ => null,
	};
}
