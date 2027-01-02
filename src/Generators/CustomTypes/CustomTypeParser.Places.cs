using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace SharpSticks.Generators.CustomTypes;

// What isn't a part of a setup: importers and companions.
internal sealed partial class CustomTypeParser
{
	/// <summary>Nobody reads inputs for a companion, and nobody runs a modifier or a macro for it.</summary>
	private static readonly ImmutableHashSet<string> NotInCompanion = ImmutableHashSet.Create("layer", "modifier", "macroAction", "axisSource", "valueSource",
		"buttonSource", "buttonTarget", "connection");

	private bool _IsImporter;
	private bool _IsCompanion;

	/// <summary>Why an importer or a companion can't have this setting. Null if it can, and for everything else.</summary>
	private string? WhyNotInPlace(SettingModel described) =>
		_IsImporter ? "an importer has no settings, because nobody could set them"
		: _IsCompanion && NotInCompanion.Contains(described.Value) ? "a companion runs beside the profile, and nobody reads inputs or runs anything of the profile for it"
		: null;

	private ImmutableArray<FileKindModel> Files(string? category)
	{
		var attributes = _Type.GetAttributes().Where(static data => IsOfLibrary(data, "ImportsFilesAttribute")).ToList();
		if (category != "importer")
		{
			if (category is not null && attributes.Count > 0)
			{
				Add(CustomTypeDiagnostics.InvalidFiles, _Type, _Type.Name, "only an IProfileImporter reads files");
			}

			return ImmutableArray<FileKindModel>.Empty;
		}

		if (attributes.Count == 0)
		{
			Add(CustomTypeDiagnostics.InvalidFiles, _Type, _Type.Name, "it is missing. Add one for each kind of file, such as [ImportsFiles(\"Other program's profile\", \".xml\")].");
		}

		var files = new List<FileKindModel>();
		foreach (var attribute in attributes)
		{
			var name = attribute.ConstructorArguments.FirstOrDefault().Value as string ?? string.Empty;
			var extensions = attribute.ConstructorArguments.Length > 1 ? Texts(attribute.ConstructorArguments[1]) : ImmutableArray<string>.Empty;
			var folders = Texts(attribute.NamedArguments.FirstOrDefault(static argument => argument.Key == "Folders").Value);
			if (string.IsNullOrWhiteSpace(name))
			{
				Add(CustomTypeDiagnostics.InvalidFiles, _Type, _Type.Name, "a kind of file needs a name");
			}
			else if (extensions.IsEmpty || extensions.Any(static extension => extension.Length < 2 || extension[0] != '.' || extension.Any(static letter => letter is '*' or '?' or '/' or '\\' || char.IsWhiteSpace(letter))))
			{
				Add(CustomTypeDiagnostics.InvalidFiles, _Type, _Type.Name, "say how the names of the files end, each with its dot, such as \".xml\"");
			}

			files.Add(new(name, new(extensions), new(folders)));
		}

		return [..files];

		static ImmutableArray<string> Texts(TypedConstant list) => list is { Kind: TypedConstantKind.Array, Values: { IsDefaultOrEmpty: false } values }
			? [..values.Select(static value => value.Value as string ?? string.Empty)]
			: ImmutableArray<string>.Empty;
	}

	private string? Switch(string? category)
	{
		var attribute = _Type.GetAttributes().FirstOrDefault(static data => IsOfLibrary(data, "ProfileSwitchAttribute"));
		if (category != "companion")
		{
			if (category is not null && attribute is not null)
			{
				Add(CustomTypeDiagnostics.InvalidSwitch, _Type, _Type.Name, "only an IProfileCompanion has a switch in the profile");
			}

			return null;
		}

		var text = (attribute?.ConstructorArguments.FirstOrDefault().Value as string)?.Trim();
		if (string.IsNullOrEmpty(text))
		{
			Add(CustomTypeDiagnostics.InvalidSwitch, _Type, _Type.Name, "it is missing. Say what happens while the switch is on, such as [ProfileSwitch(\"Hide the real sticks while this profile runs\")].");
			return null;
		}

		return text;
	}

	private static bool IsOfLibrary(AttributeData attribute, string name) =>
		attribute.AttributeClass is { } type && type.Name == name && Text(type) == Library + name;
}
