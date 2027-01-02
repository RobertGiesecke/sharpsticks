namespace SharpSticks.Tests;

/// <summary>
/// What the format of a profile has already, and the runtime or the editor not yet. Whoever builds one of them takes it from these lists.
/// </summary>
internal static class NotBuiltKinds
{
	/// <summary>Kinds and settings that no made up profile has that is built and run.</summary>
	public static readonly IReadOnlySet<string> NotRunning = new HashSet<string>
	{
		// Presses.
		"ButtonSourceDto.press",
		// Hats and the whole device.
		"ButtonTargetDto.outputHat", "MacroActionDto.pressHat", "MacroActionDto.releaseHat", "ReadBackDto.outputHat",
		// Axes.
		"ModifierDto.points", "ModifierDto.roundDeadzone", "ModifierDto.trim", "RouteDto.steps", "computed.movedAxis", "ZoneDto.from",
		// Macros.
		"MacroRouteDto.repeat", "MacroRouteDto.othersWait", "MacroActionDto.waitForPress", "MacroActionDto.moveAxis", "MacroActionDto.playSound", "MacroActionDto.say",
		"MacroActionDto.startProgram", "MacroActionDto.startProfile", "MacroActionDto.stopProfile", "ButtonTargetDto.mouseMove",
		// Modes and the start.
		"MacroActionDto.previousLayer", "LayerControlDto.previous", "LayerDto.takesOverNothing",
		// Settings that are set once.
		"LayerDto.defaults", "ZoneDto.settings",
	};

	/// <summary>Settings that the comparison of versions shows with the word of the file, until their fields have words.</summary>
	public static readonly IReadOnlySet<string> WithoutWords = new HashSet<string>
	{
	};

	/// <summary>Settings that the comparison of versions doesn't show yet.</summary>
	public static readonly IReadOnlySet<string> NotCompared = new HashSet<string>
	{
	};
}
