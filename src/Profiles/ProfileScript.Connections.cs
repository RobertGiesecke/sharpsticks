namespace SharpSticks.Profiles;

// The connections of this PC in a script, which finds none by itself.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		private StoredConnections? _Connections;

		/// <summary>The settings of a type that are connections, also those that the profile names none for.</summary>
		private IEnumerable<string?> ConnectionsOf(CustomSchema schema, ICustomDto custom)
		{
			foreach (var setting in schema.Properties.OrEmpty().Where(static setting => setting.Value == CustomValueKinds.Connection))
			{
				var name = custom.Values[setting.Name] is { } stored ? Text(CustomValueJson.ToElement(stored)) : null;
				if (ConnectionOf(schema, setting, name) is { } variable)
				{
					yield return Setting(setting.PropertyCode ?? ScriptNames.Pascal(setting.Name, "Setting"), variable);
				}
			}
		}

		/// <summary>The variable of a connection. All that use it get the same one.</summary>
		/// <returns>Null if nothing is set for it here, so that the type's own defaults say it all.</returns>
		private string? ConnectionOf(CustomSchema owner, CustomSettingSchema setting, string? name)
		{
			if (customTypes.FindConnection(owner, setting)?.Schema is not { } schema)
			{
				throw new NotWrittenException($"The connection of “{owner.Type}” is not known here.");
			}

			var stored = (_Connections ??= profile.Connections ?? ConnectionFile.Read()).Find(schema.Type, schema.Package, name, _Document.Id);
			var what = schema.Label ?? schema.Type;
			if (stored is null && name is not null)
			{
				throw new NotWrittenException($"There is no connection “{name}” on this PC.");
			}

			if (stored?.Settings is not { Count: > 0 } && stored?.Secrets is not { Count: > 0 } && !setting.Required)
			{
				return null;
			}

			var key = $"connection {stored?.Id ?? schema.Type}";
			var isNew = !_SharedNames.ContainsKey(key);
			var variable = Definition(key, $"the connection “{stored?.Name ?? what}”", "connection", () =>
				(Create(schema.Code ?? ScriptNames.Pascal(schema.Type[(schema.Type.LastIndexOf('.') + 1)..], "Connection"), (stored?.Settings ?? []).Select(value =>
					// One of another version of the extension does nothing here either.
					schema.Find(value.Key) is { } known && value.Value is { } json ? Setting(CodeOf(known), Value(known, CustomValueJson.ToElement(json))) : null)),
					stored?.Name ?? what));
			if (isNew)
			{
				foreach (var secret in (stored?.Secrets ?? ImmutableSortedDictionary<string, string>.Empty).Keys)
				{
					// Whoever gets the script would get it too.
					_Notes.Add($"“{variable}” has no {(schema.Find(secret) is { } known ? CodeOf(known) : secret)} here, because it is secret. Let the script read it from a place that only you can read.");
				}
			}

			return variable;

			static string CodeOf(CustomSettingSchema known) => known.PropertyCode ?? ScriptNames.Pascal(known.Name, "Setting");
		}
	}
}
