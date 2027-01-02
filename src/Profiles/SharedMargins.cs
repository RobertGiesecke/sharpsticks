using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>
/// The margin of zones and steps is the one value whose usual one isn't the same in a profile and in a script: 1 % of the travel here, 0.02 there. Only an
/// axis that is read from 0 to 1 tells them apart.
/// </summary>
internal static class SharedMargins
{
	/// <summary>Whether a zone or steps of the profile have another margin than they would have in a script that says nothing about it.</summary>
	public static bool DifferInCode(ProfileDocument document, ImmutableSortedDictionary<string, DeviceDto>? devices, CustomKinds customTypes)
	{
		if (document.Defaults.OrEmpty().FirstOrDefault(static one => one.IsFor(SharedSettingTypes.Zones, null)) is { } ofProfile && (ofProfile.Values?[BuiltInSharedSettings.Margin] is not null || HasOne(ofProfile.Named)))
		{
			return false;
		}

		foreach (var route in document.Routes.OrEmpty())
		{
			if (route is StepsRouteDto { Margin: null } steps && !HasOne(steps.Settings) && IsFromZero(document, devices, customTypes, steps.Source))
			{
				return true;
			}
		}

		foreach (var state in document.Computed?.Values ?? [])
		{
			if (state is { Type: BuiltInSources.AxisZone, Package: null } && state.Settings[BuiltInSources.Settings.Margin] is null && !HasOne(BuiltInSources.TextIn(state, BuiltInSources.Settings.Shared))
			    && BuiltInSources.AxisIn(state) is { } axis && IsFromZero(document, devices, customTypes, axis))
			{
				return true;
			}
		}

		return false;

		bool HasOne(string? named) => named is not null && document.NamedSettings?.GetValueOrDefault(named)?.Values?[BuiltInSharedSettings.Margin] is not null;
	}

	/// <summary>Whether an axis is read from 0 to 1 in a modifier, a state or steps.</summary>
	private static bool IsFromZero(ProfileDocument document, ImmutableSortedDictionary<string, DeviceDto>? devices, CustomKinds customTypes, AxisSourceDto source) => source switch
	{
		DeviceAxisSourceDto axis => AxisReading.InModifier(devices, axis).Mode == AxisMode.Unsigned,
		ComputedAxisSourceDto computed => document.Computed?.GetValueOrDefault(computed.Source) is { } entry && customTypes.Find(entry, CustomCategories.Source)?.Schema is { Output: CustomOutputs.Axis, Centered: false },
		_ => false,
	};
}
