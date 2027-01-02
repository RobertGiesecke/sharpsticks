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

	/// <summary>Settings that the comparison of versions shows with the word of the file, until their fields have words in SettingFields.</summary>
	public static readonly IReadOnlySet<string> WithoutWords = new HashSet<string>
	{
		// Presses.
		"PressSourceDto.ms", "PressSourceDto.pulseMs", "PressSourceDto.settings",
		// Hats and the whole device.
		"OutputDto.hatCount", "OutputDto.hatNames", "HatDto.directions", "PressHatDto.output", "ReleaseHatDto.output",
		// Axes.
		"PointCurveDto.rounded", "PointCurveDto.sameOnBothSides", "CurvePointDto.in", "CurvePointDto.out", "RoundDeadzoneDto.inner", "RoundDeadzoneDto.outer",
		"TrimDto.perPress", "TrimDto.perSecond", "TrimDto.changeMs", "StepsRouteDto.every", "StepsRouteDto.margin", "StepsRouteDto.pulseMs", "StepsRouteDto.settings",
		"ZoneDto.from", "ZoneDto.settings", "OutputDto.atStart", "DeviceAxisDto.ends", "AxisEndsDto.min", "AxisEndsDto.max", "AxisEndsDto.rest",
		// Macros.
		"MacroRouteDto.repeat", "MacroRouteDto.othersWait", "MacroRepeatDto.how", "MacroRepeatDto.times", "MacroRepeatDto.pauseMs", "MacroRepeatDto.settings",
		"MoveAxisDto.output", "MoveAxisDto.overMs", "WaitForPressDto.startOverAfterMs", "PlaySoundDto.volume", "PlaySoundDto.waitForEnd", "SayDto.voice", "SayDto.speed", "SayDto.waitForEnd",
		"StartProgramDto.arguments", "StartProgramDto.workingFolder", "MouseMoveTargetDto.speed",
		// Modes and the start, and what was not imported.
		"LayerDto.takesOverNothing", "ProfileDocument.companions", "CompanionDto.type", "CompanionDto.package", "CompanionDto.settings", "UnsupportedRouteDto.why", "UnsupportedActionDto.why",
		// Settings that are set once.
		"ProfileDocument.defaults", "LayerDto.defaults", "DefaultSettingsDto.type", "DefaultSettingsDto.package", "DefaultSettingsDto.values", "DefaultSettingsDto.named",
		"NamedSettingsDto.name", "NamedSettingsDto.type", "NamedSettingsDto.package", "NamedSettingsDto.values",
	};
}
