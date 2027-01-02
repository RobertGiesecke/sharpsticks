using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A setting of a custom type in one state of a profile. States are such types too, which the page has fields of its own for.</summary>
/// <param name="Label">What its field is called.</param>
/// <param name="Schema">What its code says about it.</param>
/// <param name="Field">For a setting of a state.</param>
/// <param name="Stored">Null if the profile says nothing.</param>
/// <param name="IsNull">The profile says that there is nothing.</param>
internal sealed record CustomSetting(string Label, CustomSettingSchema Schema, SettingField? Field, JsonNode? Stored, bool IsNull)
{
	/// <param name="path">As in <see cref="ProfileChange.Path"/>. It can lead into the value.</param>
	/// <returns>Null if the path is about something else, or if the type isn't known.</returns>
	public static CustomSetting? Of(ProfileDocument document, ImmutableArray<string> path, CustomKinds? kinds)
	{
		var values = path is ["computed", _, "settings", _, ..] ? 2 : path[0] is "routes" or "curves" or ValueOutputEdits.Part ? path.IndexOf("values") : -1;
		if (values < 2 || values + 1 >= path.Length || SettingFields.At(document, path[..values]) is not ICustomDto custom)
		{
			return null;
		}

		return Of(custom, path[values + 1], kinds, isState: path[0] == "computed");
	}

	/// <returns>Null if the type isn't known, or if it has no such setting.</returns>
	public static CustomSetting? Of(ICustomDto custom, string name, CustomKinds? kinds, bool isState = false)
	{
		if ((BuiltInSources.Find(custom.Type, custom.Package) ?? kinds?.Find(custom.Type, custom.Package))?.Schema.Find(name) is not { } schema)
		{
			return null;
		}

		var field = isState && custom.Package is null ? SettingFields.OfState(custom.Type, name) : null;
		var isThere = custom.Values.TryGetPropertyValue(name, out var stored);
		return new(field?.Label ?? CustomText.Label(schema), schema, field, stored, isThere && stored is null);
	}

	/// <summary>The value in the words of the field, by the user's names.</summary>
	public string Say(ProfileDocument document)
	{
		if (!IsNull && Field?.Say(Stored) is { } words)
		{
			return words;
		}

		return (Stored?.ToJsonString() ?? (IsNull ? "null" : Schema.DefaultJson)) switch
		{
			null => Schema.Required ? "not set" : "usual",
			"null" => "none",
			var json => Text(json),
		};

		string Text(string json)
		{
			using var parsed = JsonDocument.Parse(json);
			// As the input of a route, with everything that the button has to do.
			return Schema is { Value: CustomValueKinds.ButtonSource, List: false } && parsed.RootElement.Deserialize(ProfileJsonContext.Default.ButtonSourceDto) is { } button ? SettingFields.NameOrNone(document, button)
				: CustomText.Text(document, Schema, parsed.RootElement);
		}
	}
}
