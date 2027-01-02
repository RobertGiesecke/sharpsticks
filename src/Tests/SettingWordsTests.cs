using System.Text.Json;
using System.Text.RegularExpressions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Every setting that a profile can have, in the comparison of versions.</summary>
public sealed class SettingWordsTests
{
	/// <summary>Those that a comparison leaves out, and why nobody misses them.</summary>
	private static readonly Dictionary<string, string> _NotShown = new()
	{
		["ProfileDocument.formatVersion"] = "How the file is written, which only the program needs to know.",
		["ProfileDocument.origin"] = Origin,
		["OriginDto.script"] = Origin,
		["OriginDto.exportedAt"] = Origin,
		["OriginDto.library"] = Origin,
		["OriginDto.os"] = Origin,
		["OriginDto.notes"] = Origin,
		["OriginNoteDto.code"] = Origin,
		["OriginNoteDto.text"] = Origin,
		["DeviceIdentityDto.lastSeen"] = "The program notes it by itself.",
		["CurveDto.autoName"] = MadeUp,
		["CurveReferenceDto.autoName"] = MadeUp,
		["BlendedCurveDto.autoName"] = MadeUp,
		["SmoothingDto.autoName"] = MadeUp,
		["WhenPressedDto.autoName"] = MadeUp,
		["AxisValueDto.autoName"] = MadeUp,
		["ModifierChainDto.autoName"] = MadeUp,
		["CustomModifierDto.autoName"] = MadeUp,
		["UnsupportedModifierDto.autoName"] = MadeUp,
		["PointCurveDto.autoName"] = MadeUp,
		["RoundDeadzoneDto.autoName"] = MadeUp,
		["TrimDto.autoName"] = MadeUp,
		["OriginDto.program"] = Origin,
		["OriginNoteDto.name"] = Origin,
		["OriginNoteDto.layer"] = Origin,
		["OriginDto.differences"] = Origin,
		["OriginDifferenceDto.text"] = Origin,
		["OriginDifferenceDto.route"] = Origin,
		["OriginDifferenceDto.layer"] = Origin,
		["OriginDifferenceDto.output"] = Origin,
		["OriginDifferenceDto.device"] = Origin,
	};

	private const string Origin = "What the import noted about the script. It changes nothing.";
	private const string MadeUp = "Says that the editor made the name up. The name itself is shown.";

	/// <summary>Those that have no words of their own yet, and why.</summary>
	private static readonly Dictionary<string, string> _WithoutWords = new()
	{
		["UnsupportedModifierDto.description"] = Imported,
		["UnsupportedModifierDto.reason"] = Imported,
		["UnsupportedRouteDto.description"] = Imported,
		["UnsupportedRouteDto.reason"] = Imported,
		["UnsupportedAxisSourceDto.reason"] = Imported,
		["UnsupportedButtonSourceDto.reason"] = Imported,
		["UnsupportedButtonTargetDto.reason"] = Imported,
		["UnsupportedActionDto.reason"] = Imported,
		["DeviceDto.ui"] = "The editor's own data. The pictures and the place of the tab in it have lines of their own.",
		["CustomActionDto.package"] = "The step is called by its type. Only its details say where that is from.",
		["PressCustomDto.package"] = OfOutput,
		["ReleaseCustomDto.package"] = OfOutput,
		["CustomButtonTargetDto.package"] = OfOutput,
	};

	private const string OfOutput = "The output is called by its type and its settings. Only its details say where that is from.";
	private const string Imported = "Only an import writes it, and nobody can change it in the editor.";

	/// <summary>Those that the page calls by the same word as the file, in a place of their own.</summary>
	private static readonly HashSet<string> _SameWord =
	[
		"ProfileDocument.name", "DeviceDto.axes", "DeviceDto.ignored", "DeviceGroupDto.showAs", "OutputDto.whilePaused", "MacroRouteDto.onPress", "MacroRouteDto.onRelease", "HatDto.directions", "BlockDto.output", "ValueOutputDto.rules", "OutputRuleDto.when", "OutputRuleDto.highEnd", "OutputRuleDto.zones",
	];

	/// <summary>Each value beside the first and beside the next one, both ways round.</summary>
	private static IEnumerable<(ProfileDocument Before, ProfileDocument After)> Pairs(ProfileSetting setting)
	{
		for (var index = 1; index < setting.States.Length; index++)
		{
			var (first, previous, state) = (setting.States[0], setting.States[index - 1], setting.States[index]);
			yield return (first, state);
			yield return (state, first);
			if (index > 1)
			{
				yield return (previous, state);
				yield return (state, previous);
			}
		}
	}

	/// <summary>What a comparison says about a setting in the words of the file, or nothing.</summary>
	private static IEnumerable<string> Faults(ProfileSetting setting)
	{
		var file = new Regex($"^(.*, )?{CustomText.Words(setting.Property)}( of the .*)?$", RegexOptions.IgnoreCase);
		var hasWords = _SameWord.Contains(setting.Name) || SettingFields.HasWords(setting.Type, setting.Property);
		var values = setting.Type.GetProperties().FirstOrDefault(property => property.Name.Equals(setting.Property, StringComparison.OrdinalIgnoreCase))?.PropertyType is { } type
			&& (Nullable.GetUnderlyingType(type) ?? type) is { IsEnum: true } choices
			? Enum.GetNames(choices).Select(JsonNamingPolicy.CamelCase.ConvertName).ToHashSet(StringComparer.Ordinal)
			: [];
		foreach (var (before, after) in Pairs(setting))
		{
			foreach (var line in VersionChanges.Compare(new("settings", 1, after), before, after).SelectMany(static item => item.Settings))
			{
				var text = $"{line.Name}: {line.Before} → {line.After}";
				if (line is { Before: null, IsAdded: null, After: "changed" }
				    || line.Before is "default" || line.After is "default"
				    || IsCount(line.Before) || IsCount(line.After)
				    || values.Contains(line.Before ?? string.Empty) || values.Contains(line.After)
				    || !hasWords && file.IsMatch(line.Name))
				{
					yield return text;
				}
			}
		}
	}

	/// <summary>How an axis of an expression is read is only set by a script, and neither the list nor the formula shows it.</summary>
	private static bool IsInComparison(ProfileSetting setting) => (setting.Where.Contains("/compare/", StringComparison.Ordinal) || setting.Where.Contains("/range/", StringComparison.Ordinal)) && setting.Type.IsAssignableTo(typeof(AxisSourceDto));

	private static bool IsCount(string? text) => Regex.IsMatch(text ?? string.Empty, @"^\d+ entr(y|ies)$");

	private static bool IsShown(ProfileSetting setting) =>
		setting.States.Length < 2 || Pairs(setting).Any(static pair => !VersionChanges.Compare(new("settings", 1, pair.After), pair.Before, pair.After).IsEmpty);

	[Fact]
	public void EverySetting_IsCalledLikeItsField()
	{
		var faults = ProfileSettings.All.Where(static setting => !IsInComparison(setting)).Select(static setting => (setting.Name, Text: Faults(setting).FirstOrDefault())).Where(static setting => setting.Text is not null)
			.DistinctBy(static setting => setting.Name).ToList();

		var unknown = string.Join("\n", faults.Where(static setting => !_WithoutWords.ContainsKey(setting.Name) && !NotBuiltKinds.WithoutWords.Contains(setting.Name)).Select(static setting => $"{setting.Name}: {setting.Text}"));
		Assert.True(unknown.Length == 0, unknown);
		// One that has words now doesn't belong on the list anymore.
		Assert.Equal([], _WithoutWords.Keys.Concat(NotBuiltKinds.WithoutWords).Except(faults.Select(static setting => setting.Name)));
	}

	[Fact]
	public void ASettingThatNobodySees_HasAReason()
	{
		var hidden = ProfileSettings.All.GroupBy(static setting => setting.Name).Where(static group => !group.Any(IsShown)).Select(static group => group.Key).ToList();

		var unknown = string.Join("\n", hidden.Except(_NotShown.Keys));
		Assert.True(unknown.Length == 0, unknown);
		Assert.Equal([], _NotShown.Keys.Except(hidden));
	}
}
