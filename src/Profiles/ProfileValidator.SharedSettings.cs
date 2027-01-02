namespace SharpSticks.Profiles;

// Settings that are set once, see SharedSettingsDto.
public static partial class ProfileValidator
{
	private sealed partial class Walker
	{
		private void CheckSharedSettings()
		{
			foreach (var (id, named) in _Document.NamedSettings ?? ImmutableSortedDictionary<string, NamedSettingsDto>.Empty)
			{
				CheckShared(named, "namedSettings." + id);
			}

			CheckCase(_Document.NamedSettings?.Keys ?? [], "namedSettings", "entry");
			CheckDefaults(_Document.Defaults.OrEmpty(), "defaults");
			for (var index = 0; index < _Layers.Length; index++)
			{
				var defaults = _Layers[index].Defaults.OrEmpty();
				if (ProfileIds.IsMain(_Layers[index].Id) && !defaults.IsEmpty)
				{
					Error("defaults.main", $"layers[{index}].defaults", "The main mode uses the defaults of the profile. Set them there.");
				}

				CheckDefaults(defaults, $"layers[{index}].defaults");
			}
		}

		private void CheckDefaults(ImmutableArray<DefaultSettingsDto> defaults, string path)
		{
			for (var index = 0; index < defaults.Length; index++)
			{
				var (entry, entryPath) = (defaults[index], $"{path}[{index}]");
				CheckShared(entry, entryPath);
				if (defaults.Take(index).Any(other => other.IsFor(entry.Type, entry.Package)))
				{
					Error("defaults.duplicate", entryPath, $"The defaults for '{entry.Type}' are listed twice.");
				}

				CheckNamed(entry.Named, entry.Type, $"{entryPath}.named", entry.Package);
			}
		}

		private void CheckShared(SharedSettingsDto shared, string path)
		{
			if (string.IsNullOrWhiteSpace(shared.Type))
			{
				Error("defaults.type", $"{path}.type", "Nothing says what these settings are for.");
			}
			else if (customTypes.Find(shared) is { } kind)
			{
				CheckValues(kind.Schema, shared.Values ?? [], $"{path}.values");
			}
			else
			{
				// Then nothing that follows them is there either, so the profile does the same without them.
				Warning("defaults.unknown", path, $"These defaults are for '{shared.Type}'{(shared.Package is { } package ? FromPackage(package) : ".")} Nothing here uses them, so they don't count.");
			}

			if (shared.Package is { } id && !_Document.Packages.OrEmpty().Any(package => package.Is(id)))
			{
				Error(UnknownPackage, $"{path}.package", $"The package '{id}'{IsMissing} These settings need it.");
			}
		}

		/// <param name="id">What a use names. Null for none.</param>
		/// <param name="type">What it has to be for.</param>
		/// <param name="path">Of the use.</param>
		/// <param name="package">The one of the type. Null: it is one of <see cref="SharedSettingTypes"/>.</param>
		private void CheckNamed(string? id, string type, string path, string? package = null)
		{
			if (id is null)
			{
				return;
			}

			if (_Document.NamedSettings?.GetValueOrDefault(id) is not { } named)
			{
				Error("settings.unknown", path, $"There are no settings '{id}' in this profile.");
			}
			else if (!named.IsFor(type, package))
			{
				Error("settings.type", path, $"The settings '{named.Name ?? id}' are for something else.");
			}
		}
	}
}
