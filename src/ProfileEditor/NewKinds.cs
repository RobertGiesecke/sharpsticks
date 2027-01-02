using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Short names for what a profile can have and the editor has no place for yet.</summary>
//TODO: whoever builds the place for one of them moves its name there.
internal static class NewKinds
{

	/// <summary>A step as two words and a name. Null for every other step.</summary>
	public static (string Action, string What)? Step(MacroActionDto action, RouteText text) => action switch
	{
		PressHatDto hat => ("Press", text.Target(new OutputHatTargetDto { Output = hat.Output, Hat = hat.Hat, Direction = hat.Direction }).Name),
		ReleaseHatDto hat => ("Release", text.Target(new OutputHatTargetDto { Output = hat.Output, Hat = hat.Hat, Direction = hat.Direction }).Name),
		_ => null,
	};
}
