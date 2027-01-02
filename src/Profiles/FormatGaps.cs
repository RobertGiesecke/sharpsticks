using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>
/// Says whether a profile has something that came with <see cref="ProfileDocument.GapsFormatVersion"/>, one group at a time. An app from
/// before can't read such a profile.
/// </summary>
internal static class FormatGaps
{
	public static bool IsIn(ProfileDocument document)
	{
		// One walk for all of them.
		var parts = DocumentParts.Of(document);
		return UsesModes(document, parts) || UsesMacros(parts) || UsesAxes(document, parts) || UsesHats(document, parts) || UsesPresses(parts)
			|| UsesSharedSettings(document, parts) || UsesNotImported(document, parts);
	}

	/// <summary>Ways to press a button, see <see cref="PressSourceDto"/>.</summary>
	public static bool UsesPresses(List<object> parts) => parts.Exists(static part => part is PressSourceDto || DocumentParts.KindOf(part) == PressSourceDto.Kind && ((JsonObject)part).ContainsKey("how"));

	/// <summary>Hats as outputs, see <see cref="OutputHatTargetDto"/>.</summary>
	public static bool UsesHats(ProfileDocument document, List<object> parts) =>
		document.Outputs?.Values.Any(static output => output.HatCount is not null || output.HatNames is not null) == true
		|| parts.Exists(static part => part is OutputHatTargetDto or PressHatDto or ReleaseHatDto or ReadBackOutputHatDto
			|| DocumentParts.KindOf(part) is OutputHatTargetDto.Kind or PressHatDto.Kind or ReleaseHatDto.Kind);

	/// <summary>What is in AxisMore.cs, and the settings that belong to it. The ends of an axis are for <see cref="HasEnds"/>.</summary>
	public static bool UsesAxes(ProfileDocument document, List<object> parts) =>
		document.Outputs?.Values.Any(static output => output.AtStart is not null) == true || HasEnds(document.Devices)
		|| parts.Exists(static part => part is PointCurveDto or RoundDeadzoneDto or TrimDto or StepsRouteDto or ZoneDto { From: not null }
			or MergedAxisRouteDto { Mode: > MergeMode.Multiply } or MergedAxisRouteDto { Modifier: not null } or ComputedSourceDto { Type: BuiltInSources.MovedAxis, Package: null }
				|| part is ComputedSourceDto { Type: BuiltInSources.AxisZone, Package: null } zone && zone.Settings.ContainsKey(BuiltInSources.Settings.From)
			|| DocumentParts.KindOf(part) is PointCurveDto.Kind or RoundDeadzoneDto.Kind or TrimDto.Kind);

	/// <summary>Whether the ends of an axis were measured. Also for the library of devices.</summary>
	public static bool HasEnds(ImmutableSortedDictionary<string, DeviceDto>? devices) =>
		devices?.Values.Any(static device => device.Axes?.Values.Any(static axis => axis.Ends is not null) == true || device.Removed?.Any(static piece => piece.EndsWith("." + DeviceThings.Ends, StringComparison.Ordinal)) == true) == true;

	/// <summary>What is in MacroMore.cs.</summary>
	public static bool UsesMacros(List<object> parts) => parts.Exists(static part =>
		part is MacroRouteDto { Repeat: not null } or MacroRouteDto { OthersWait: not null } or WaitForPressDto or WaitForReleaseDto or WaitHeldDto or MoveAxisDto or PlaySoundDto or SayDto or StartProgramDto or StartProfileDto or StopProfileDto or MouseMoveTargetDto
		|| DocumentParts.KindOf(part) is WaitForPressDto.Kind or WaitForReleaseDto.Kind or WaitHeldDto.Kind or MoveAxisDto.Kind or PlaySoundDto.Kind or SayDto.Kind or StartProgramDto.Kind or StartProfileDto.Kind or StopProfileDto.Kind or MouseMoveTargetDto.Kind);

	/// <summary>What is in ModesMore.cs, and a program with its folder.</summary>
	public static bool UsesModes(ProfileDocument document, List<object> parts) =>
		document.StartsIn is not null || document.PausedWhile is not null || !document.Companions.OrEmpty().IsEmpty
		|| document.Layers.OrEmpty().Any(static layer => layer.TakesOverNothing is not null)
		|| document.Activation?.Programs.OrEmpty().Any(ProgramNames.HasFolder) == true
		|| parts.Exists(static part => part is PreviousLayerActionDto or PreviousLayerDto || DocumentParts.KindOf(part) == PreviousLayerActionDto.Kind
			|| part is ProcessSourceDto { Program: { } program } && ProgramNames.HasFolder(program)
			|| DocumentParts.KindOf(part) == "process" && ((JsonObject)part)["program"] is JsonValue named && named.TryGetValue<string>(out var name) && ProgramNames.HasFolder(name));

	/// <summary>See <see cref="SharedSettingsDto"/>.</summary>
	public static bool UsesSharedSettings(ProfileDocument document, List<object> parts) =>
		!document.Defaults.OrEmpty().IsEmpty || document.NamedSettings is { IsEmpty: false } || document.Layers.OrEmpty().Any(static layer => !layer.Defaults.OrEmpty().IsEmpty)
		|| parts.Exists(static part => part is ZoneDto { Settings: not null });

	/// <summary>What an importer couldn't take over, see <see cref="IUnsupportedDto.Why"/>, and what works differently here.</summary>
	public static bool UsesNotImported(ProfileDocument document, List<object> parts) =>
		document.Origin is { Program: not null } or { Differences: not null } || document.Origin?.Notes.OrEmpty().Any(static note => note.Name is not null || note.Layer is not null) == true
		|| parts.Exists(static part => part is IUnsupportedDto { Why: not null } or UnsupportedRouteDto { Axis: not null } or UnsupportedRouteDto { Button: not null });
}
