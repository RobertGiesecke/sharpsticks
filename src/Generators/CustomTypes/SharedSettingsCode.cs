using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace SharpSticks.Generators.CustomTypes;

/// <summary>
/// Writes how the values of shared settings are taken one by one, for the running program. As with what follows an axis, it needs no
/// SharpSticks.Profiles, and it is there as soon as somebody uses a type of the assembly.
/// </summary>
internal static class SharedSettingsCode
{
	private const string Library = "global::SharpSticks.InputAbstractions.";

	public static void Write(StringBuilder code, IEnumerable<CustomTypeModel> types, string? package)
	{
		CustomTypeModel[] shared = [..types.Where(static type => type.Category == SharedSettingsTypes.Category)];
		if (shared.Length == 0)
		{
			return;
		}

		code.AppendLine();
		code.AppendLine("internal static class CustomSharedSettings");
		code.AppendLine("{");
		code.AppendLine("\t[global::System.Runtime.CompilerServices.ModuleInitializer]");
		code.AppendLine("\tinternal static void Add()");
		code.AppendLine("\t{");
		foreach (var type in shared)
		{
			code.AppendLine($"\t\t{Library}SharedSettingForms.Add<{type.TypeName}>({CustomTypeParser.Literal(type.Name)}, {(package is null ? "null" : CustomTypeParser.Literal(package))},");
			code.AppendLine("\t\t\tstatic (over, below, usual) => over with");
			code.AppendLine("\t\t\t{");
			foreach (var setting in type.Settings)
			{
				var name = setting.PropertyName;
				code.AppendLine($"\t\t\t\t@{name} = {Library}SharedSettingForms.Pick(over, {CustomTypeParser.Literal(name)}, over.@{name}, below.@{name}, usual.@{name}),");
			}

			code.AppendLine("\t\t\t},");
			code.AppendLine("\t\t\tstatic (values, usual) => usual with");
			code.AppendLine("\t\t\t{");
			var index = 0;
			foreach (var setting in type.Settings)
			{
				code.AppendLine($"\t\t\t\t@{setting.PropertyName} = {Read(setting, $"value{index++}")},");
			}

			code.AppendLine("\t\t\t});");
		}

		code.AppendLine("\t}");
		code.AppendLine("}");
	}

	private static string Read(SettingModel setting, string variable)
	{
		var names = $"{CustomTypeParser.Literal(setting.Name)}, {CustomTypeParser.Literal(setting.PropertyName)}";
		return setting.Value switch
		{
			"bool" => $"values.Flag({names}) ?? usual.@{setting.PropertyName}",
			"text" or "process" => $"values.Text({names}) ?? usual.@{setting.PropertyName}",
			"enum" => $"values.Choice({names}, [{string.Join(", ", setting.Options.Select(CustomTypeParser.Literal))}]) is {{ }} {variable} ? {From(setting, variable)} : usual.@{setting.PropertyName}",
			_ => $"values.Number({names}) is {{ }} {variable} ? {From(setting, variable)} : usual.@{setting.PropertyName}",
		};
	}

	private static string From(SettingModel setting, string variable) =>
		$"({string.Format(CultureInfo.InvariantCulture, setting.FromNumber ?? "(int){0}", variable)})";
}
