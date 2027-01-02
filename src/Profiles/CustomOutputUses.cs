using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>Finds the outputs in a profile that were written in C# outside the library.</summary>
internal static class CustomOutputUses
{
	public static bool IsIn(ProfileDocument document) => Of(document, null).Any();

	/// <summary>Says which output it is, the same for the same settings in any order.</summary>
	/// <param name="schema">With it, what the output shows without a rule makes no other output of it.</param>
	public static string KeyOf(ICustomDto target, CustomSchema? schema = null)
	{
		var sorted = new JsonObject(target.Values.Where(entry => schema?.Find(entry.Key)?.ShownWithoutRule != true).OrderBy(static entry => entry.Key, StringComparer.Ordinal).Select(static entry => KeyValuePair.Create(entry.Key, entry.Value?.DeepClone())));
		return $"{target.Type} {target.Package?.ToLowerInvariant()} {sorted.ToJsonString()}";
	}

	/// <param name="document">The profile.</param>
	/// <param name="customTypes">
	/// Says which settings of custom steps are outputs. Without it, everything that is written like one is taken for one.
	/// </param>
	/// <returns>Each use, so the same output can be there several times.</returns>
	public static IEnumerable<CustomButtonTargetDto> Of(ProfileDocument document, CustomKinds? customTypes)
	{
		foreach (var target in Steps(document).SelectMany(action => Of(action, customTypes)))
		{
			yield return target;
		}

		foreach (var route in document.Routes.OrEmpty())
		{
			switch (route)
			{
				case ButtonRouteDto { Target: CustomButtonTargetDto target }:
					yield return target;
					break;
				case StepsRouteDto steps:
					foreach (var target in ((ButtonTargetDto?[])[steps.More, steps.Less]).OfType<CustomButtonTargetDto>())
					{
						yield return target;
					}

					break;
				case ZonesRouteDto zones:
					foreach (var target in zones.Zones.OrEmpty().Select(static zone => zone.Target).OfType<CustomButtonTargetDto>())
					{
						yield return target;
					}

					break;
			}
		}
	}

	/// <summary>All steps of the profile, of its macros and of what its modes do. Without those that are a setting of another one.</summary>
	public static IEnumerable<MacroActionDto> Steps(ProfileDocument document) =>
	[
		..document.Layers.OrEmpty().SelectMany(static layer => layer.OnActivated.OrEmpty().Concat(layer.OnDeactivated.OrEmpty())),
		..document.Routes.OrEmpty().OfType<MacroRouteDto>().SelectMany(static macro => macro.OnPress.OrEmpty().Concat(macro.OnRelease.OrEmpty())),
	];

	private static IEnumerable<CustomButtonTargetDto> Of(MacroActionDto action, CustomKinds? customTypes) => action switch
	{
		PressCustomDto press => [press.Target],
		ReleaseCustomDto release => [release.Target],
		CustomActionDto custom => InSettings(custom, customTypes?.Find(custom, CustomCategories.MacroAction)?.Schema, customTypes),
		_ => [],
	};

	private static IEnumerable<CustomButtonTargetDto> InSettings(CustomActionDto custom, CustomSchema? schema, CustomKinds? customTypes)
	{
		foreach (var (name, value) in custom.Values)
		{
			var kind = schema?.Find(name)?.Value;
			if (schema is not null && kind is not (CustomValueKinds.ButtonTarget or CustomValueKinds.MacroAction))
			{
				continue;
			}

			foreach (var item in value is JsonArray list ? list.ToArray() : [value])
			{
				// Without a description, an own modifier or step looks the same. Only its settings can say more.
				if (kind is null or CustomValueKinds.MacroAction && Read(item, ProfileJsonContext.Default.MacroActionDto) is { } inner)
				{
					foreach (var target in Of(inner, customTypes))
					{
						yield return target;
					}
				}
				else if (kind == CustomValueKinds.ButtonTarget && Read(item, ProfileJsonContext.Default.ButtonTargetDto) is CustomButtonTargetDto own)
				{
					yield return own;
				}
			}
		}
	}

	private static T? Read<T>(JsonNode? value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) where T : class
	{
		try
		{
			return value is JsonObject ? CustomValueJson.Read(CustomValueJson.ToElement(value), type) : null;
		}
		catch (Exception exception) when (exception is JsonException or ProfileException)
		{
			// It is reported where the profile is checked.
			return null;
		}
	}
}
