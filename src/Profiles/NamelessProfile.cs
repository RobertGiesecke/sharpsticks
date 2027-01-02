using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>A profile without the names in it, and without what else only the editor shows: what is left is what runs.</summary>
internal static class NamelessProfile
{
	/// <returns>Equal for two states of a profile that do the same. If in doubt, it isn't.</returns>
	public static string Of(LoadedProfile profile)
	{
		// A step can say the name of its mode, and then that is no mere name.
		var root = ProfileJson.ToNode(MacroStepEdits.WithTexts(profile.Document) with
		{
			Name = null,
			Origin = null,
			Ui = null,
			DeviceFile = null,
			Followed = null,
			Devices = profile.Devices.ToImmutableSortedDictionary(static device => device.Key, static device => OfDevice(device.Value), profile.Devices.KeyComparer),
			Outputs = profile.Document.Outputs?.ToImmutableSortedDictionary(static output => output.Key, static output => output.Value with { AxisNames = null, ButtonNames = null, HatNames = null }, profile.Document.Outputs.KeyComparer),
		}, null);
		RemoveNames(root);
		return root.ToJsonString() + (profile.DefaultsOfThisPc is { } defaults ? DefaultsFile.ToJson(defaults) : string.Empty);
	}

	private static DeviceDto OfDevice(DeviceDto device) => new()
	{
		Identities = device.Identities?.ToImmutableSortedDictionary(static identity => identity.Key, static identity => identity.Value with { EventPath = null, LastSeen = null }, device.Identities.KeyComparer),
		// One that only has a name is like one that isn't there.
		Axes = device.Axes?.Where(static axis => axis.Value is not { Neutral: null, Ends: null }).ToImmutableSortedDictionary(static axis => axis.Key, static axis => axis.Value, device.Axes.KeyComparer) is { IsEmpty: false } axes ? axes : null,
	};

	private static void RemoveNames(JsonNode? node)
	{
		switch (node)
		{
			case JsonObject map:
				foreach (var (key, value) in map.ToArray())
				{
					switch (key)
					{
						// Something can have the id "name", but that is no text.
						case "name" when value is JsonValue:
						case "autoName":
							map.Remove(key);
							break;
						// The settings of a custom type: a name in them can be anything.
						case "values" or "settings":
							break;
						default:
							RemoveNames(value);
							break;
					}
				}

				break;
			case JsonArray list:
				foreach (var item in list)
				{
					RemoveNames(item);
				}

				break;
		}
	}
}
