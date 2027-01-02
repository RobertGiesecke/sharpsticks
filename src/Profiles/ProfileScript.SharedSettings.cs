using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

// Settings that are set once, see SharedSettingsDto.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		private const string SettingsKind = "settings";

		/// <summary>The variable of named settings. All that have chosen them get the same one.</summary>
		private string? ChosenSettings(string? id) => id is null ? null : Definition("settings " + id.ToUpperInvariant(), $"the settings “{id}”", SettingsKind, () =>
			_Document.NamedSettings?.GetValueOrDefault(id) is { } named
				? (Create(SettingsType(named, out var schema), ValuesOf(SettingsType(named, out _), schema, named.Values, null).Prepend(Setting("Name", ScriptNames.Literal(named.Name ?? id)))), named.Name ?? id)
				: throw Unknown($"the settings “{id}”"));

		/// <summary>Also those that nobody has chosen, or they would be lost.</summary>
		private void AddNamedSettings()
		{
			foreach (var (id, named) in _Document.NamedSettings ?? ImmutableSortedDictionary<string, NamedSettingsDto>.Empty)
			{
				Try(() => [ChosenSettings(id)], $"the settings “{named.Name ?? id}”");
			}
		}

		/// <summary>An entry of the defaults of the script.</summary>
		private string Default(DefaultSettingsDto defaults)
		{
			var type = SettingsType(defaults, out var schema);
			return ChosenSettings(defaults.Named) is not { } named ? Create(type, ValuesOf(type, schema, defaults.Values, null))
				: defaults.Values is { Count: > 0 } ? $"{named} with{Braces(ValuesOf(type, schema, defaults.Values, defaults.Named))}" : named;
		}

		/// <summary>What comes behind a mode.</summary>
		private string DefaultsOf(LayerDto layer)
		{
			var all = new System.Text.StringBuilder();
			foreach (var defaults in layer.Defaults.OrEmpty())
			{
				Try(() =>
				{
					var type = SettingsType(defaults, out var schema);
					// With the function, a value that is the usual one counts as well, without saying so.
					all.Append(defaults.Named is null
						? $".Defaults<{type}>(settings => settings with{Braces((defaults.Values ?? []).Select(value => ValueOf(schema, value)))})"
						: $".Defaults({Default(defaults)})");
					return [];
				}, $"what the mode “{layer.Name ?? layer.Id}” sets once for “{defaults.Type}”");
			}

			return all.ToString();
		}

		private string SettingsType(SharedSettingsDto shared, out CustomSchema schema)
		{
			schema = customTypes.Find(shared)?.Schema ?? throw new NotWrittenException($"The code of “{shared.Type}” is not known here.");
			return BuiltInSharedSettings.Find(shared.Type, shared.Package) is not null ? schema.Code![(schema.Code!.LastIndexOf('.') + 1)..] : TypeOf(schema, shared.Type, shared.Package);
		}

		private string? ValueOf(CustomSchema schema, KeyValuePair<string, JsonNode?> value)
		{
			var setting = schema.Find(value.Key) ?? throw new NotWrittenException($"“{schema.Type}” has no setting “{value.Key}”.");
			try
			{
				return Setting(setting.PropertyCode ?? ScriptNames.Pascal(setting.Name, "Setting"), Value(setting, value.Value is { } json ? CustomValueJson.ToElement(json) : default));
			}
			catch (Exception exception) when (IsWrongValue(exception))
			{
				throw new NotWrittenException($"“{value.Key}” of “{schema.Type}” has a value that doesn’t fit.");
			}
		}

		/// <param name="type">The class.</param>
		/// <param name="schema">What they are.</param>
		/// <param name="values">Only what is set.</param>
		/// <param name="over">The named settings that these are written over, or null.</param>
		private IEnumerable<string?> ValuesOf(string type, CustomSchema schema, JsonObject? values, string? over)
		{
			foreach (var value in values ?? [])
			{
				yield return ValueOf(schema, value);
			}

			// C# can't tell a value that was set from one that is there anyway, so those that are the usual ones are named.
			if (schema.Properties.OrEmpty().Any(setting => IsUsual(setting, values)))
			{
				var below = over is null ? null : _Document.NamedSettings?.GetValueOrDefault(over)?.Values;
				var usual = schema.Properties.Where(setting => IsUsual(setting, values?.ContainsKey(setting.Name) == true ? values : below));
				yield return Setting("EvenIfUsual", $"[{string.Join(", ", usual.Select(setting => $"nameof({type}.{setting.PropertyCode ?? ScriptNames.Pascal(setting.Name, "Setting")})"))}]");
			}

			bool IsUsual(CustomSettingSchema setting, JsonObject? values) => setting.DefaultJson is { } usual && BuiltInSharedSettings.IsUsualInCode(schema, setting) && values?[setting.Name] is { } value
				&& JsonNode.DeepEquals(JsonNode.Parse(usual), value);
		}
	}
}