using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace SharpSticks.Generators.CustomTypes;

/// <summary>
/// Writes the code that stores types with [DeriveConfig] in profiles, as one list named <c>CustomTypes.All</c>.
/// Knows the library only by name and never looks for devices. That is why this folder also builds alone,
/// see <c>Generators.CustomTypes.csproj</c>.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class CustomTypesGenerator : IIncrementalGenerator
{
	private const string Profiles = "global::SharpSticks.Profiles.";

	/// <summary>What the list depends on beside the types.</summary>
	private sealed record Surroundings
	{
		public required string? Namespace { get; init; }
		public required bool HasProfiles { get; init; }

		/// <summary>Only if it is too old for the generated code.</summary>
		public required string? OldLanguageVersion { get; init; }
	}

	private sealed record Package(string? Id, string? Version);

	public void Initialize(IncrementalGeneratorInitializationContext context)
	{
		var types = context.SyntaxProvider.ForAttributeWithMetadataName(
			"SharpSticks.InputAbstractions.DeriveConfigAttribute",
			static (node, _) => node is TypeDeclarationSyntax,
			CustomTypeParser.Parse);

		var surroundings = context.CompilationProvider.Select(static (compilation, _) => new Surroundings
		{
			// Only a library is used from elsewhere, and there may be several of them.
			Namespace = compilation.Options.OutputKind == OutputKind.DynamicallyLinkedLibrary
				? NamespaceOf(compilation.AssemblyName ?? "Custom")
				: null,
			HasProfiles = compilation.GetTypeByMetadataName("SharpSticks.Profiles.CustomKinds") is not null,
			// The generated code has collection expressions.
			OldLanguageVersion = compilation is CSharpCompilation { LanguageVersion: < LanguageVersion.CSharp12 } old
				? old.LanguageVersion.ToDisplayString()
				: null,
		});

		// Set by the Extensions project of a solution for custom code while it is packed, see CustomCodeTemplate in the app.
		var package = context.AnalyzerConfigOptionsProvider.Select(static (options, _) => new Package(
			Property(options.GlobalOptions, "SharpSticksExtensionPackageId"),
			Property(options.GlobalOptions, "SharpSticksExtensionPackageVersion")));

		var referenced = context.CompilationProvider.Select(ReferencedTypes.Of);

		context.RegisterSourceOutput(types.Collect().Combine(surroundings).Combine(package).Combine(referenced),
			static (output, input) => Execute(output, input.Left.Left.Left, input.Left.Left.Right, input.Left.Right, input.Right));
	}

	private static string? Property(Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions options, string name) =>
		options.TryGetValue($"build_property.{name}", out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

	/// <param name="referenced">Null unless the assembly has [GenerateExtensionExport]. Without it, its own types still get a list.</param>
	private static void Execute(SourceProductionContext output, ImmutableArray<CustomTypeModel> types, Surroundings surroundings, Package package,
		ReferencedTypes? referenced)
	{
		if (types.IsEmpty && referenced is null)
		{
			return;
		}

		if (!surroundings.HasProfiles)
		{
			output.ReportDiagnostic(Diagnostic.Create(CustomTypeDiagnostics.NoProfiles,
				(types.IsEmpty ? referenced?.Location : types[0].Location)?.ToLocation()));
			return;
		}

		if (surroundings.OldLanguageVersion is { } version)
		{
			output.ReportDiagnostic(Diagnostic.Create(CustomTypeDiagnostics.OldLanguageVersion,
				(types.IsEmpty ? referenced?.Location : types[0].Location)?.ToLocation(), version));
			return;
		}

		var usable = new List<CustomTypeModel>();
		var names = new Dictionary<string, ExportedType>(StringComparer.Ordinal);
		foreach (var type in referenced?.Exported ?? default)
		{
			AddName(type, referenced!.Location);
		}

		foreach (var type in types.Concat(referenced?.Types ?? default))
		{
			foreach (var problem in type.Problems)
			{
				output.ReportDiagnostic(CustomTypeDiagnostics.Create(problem));
			}

			if (!type.IsUsable)
			{
				continue;
			}

			if (AddName(new(type.Name, type.TypeName, type.AssemblyName), type.Location))
			{
				usable.Add(type);
			}
		}

		// Also without any: code that uses the list should only show the real errors.
		output.AddSource("CustomTypes.g.cs",
			SourceText.From(Write(usable, surroundings.Namespace, package, referenced?.Exports ?? default, names.Values), Encoding.UTF8));
		return;

		bool AddName(ExportedType type, SourceLocation? location)
		{
			if (!names.TryGetValue(type.Key, out var other))
			{
				names.Add(type.Key, type);
				return true;
			}

			if (other != type)
			{
				output.ReportDiagnostic(Diagnostic.Create(CustomTypeDiagnostics.DuplicateName, location?.ToLocation(),
					type.Key, Display(other), Display(type)));
			}

			return false;
		}

		static string Display(ExportedType type) => $"{type.TypeName.Replace("global::", "")} ({type.AssemblyName})";
	}

	private static string NamespaceOf(string assemblyName)
	{
		var parts = assemblyName.Split(['.'], StringSplitOptions.RemoveEmptyEntries).Select(static part =>
		{
			var name = new string([..part.Select(static c => char.IsLetterOrDigit(c) || c == '_' ? c : '_')]);
			return char.IsDigit(name[0]) ? "_" + name : name;
		});
		return string.Join(".", parts.Select(static part => "@" + part));
	}

	// ---- Code -------------------------------------------------------------------------------------

	private static string Write(List<CustomTypeModel> types, string? inNamespace, Package package, EquatableArray<string> exports,
		IEnumerable<ExportedType> reachable)
	{
		const string library = "global::SharpSticks.InputAbstractions.";
		var code = new StringBuilder();
		code.AppendLine("// <auto-generated/>");
		code.AppendLine("#nullable enable");
		code.AppendLine("#pragma warning disable");
		if (inNamespace is not null)
		{
			// A program keeps its list to itself, so nobody has to know of it.
			code.AppendLine($"[assembly: {library}ExtensionExport(typeof(global::{inNamespace}.CustomTypes))]");
			foreach (var type in reachable)
			{
				code.AppendLine($"[assembly: {library}ExportedExtension({Literal(type.Key)}, {Literal(type.TypeName)}, {Literal(type.AssemblyName)})]");
			}

			foreach (var type in types)
			{
				code.AppendLine($"[assembly: global::System.Reflection.AssemblyMetadata({Literal(TypeDescription.MetadataKey)}, {Literal(TypeDescription.Of(type))})]");
			}

			code.AppendLine($"namespace {inNamespace};");
		}

		code.AppendLine();
		code.AppendLine("/// <summary>The types with [DeriveConfig] that this assembly offers to profiles.</summary>");
		code.AppendLine($"{(inNamespace is null ? "internal" : "public")} static class CustomTypes");
		code.AppendLine("{");
		code.AppendLine("\t/// <summary>The lists of other assemblies that this one passes on.</summary>");
		code.AppendLine($"\tpublic static global::System.Collections.Immutable.ImmutableArray<{Profiles}CustomKinds> Exports => All.Exports;");
		code.AppendLine();
		// The generator refuses two types with one name, so the package doesn't matter here.
		code.AppendLine("\t/// <summary>Finds a type by the name from [DeriveConfig], whatever package it is from.</summary>");
		code.AppendLine($"\tpublic static bool TryGet(string key, [global::System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out {Profiles}CustomKind? kind)");
		code.AppendLine("\t{");
		code.AppendLine("\t\tforeach (var candidate in All)");
		code.AppendLine("\t\t{");
		code.AppendLine("\t\t\tif (candidate.Schema.Type == key)");
		code.AppendLine("\t\t\t{");
		code.AppendLine("\t\t\t\tkind = candidate;");
		code.AppendLine("\t\t\t\treturn true;");
		code.AppendLine("\t\t\t}");
		code.AppendLine("\t\t}");
		code.AppendLine();
		code.AppendLine("\t\tkind = null;");
		code.AppendLine("\t\treturn false;");
		code.AppendLine("\t}");
		code.AppendLine();
		code.AppendLine("\t/// <summary>All of them, with those of <see cref=\"Exports\"/>.</summary>");
		var hasExports = !exports.Items.IsEmpty;
		code.AppendLine($"\tpublic static {Profiles}CustomKinds All {{ get; }} ={(hasExports ? $" {Profiles}CustomKinds.Create(" : types.Count == 0 ? " [];" : "")}");
		if (types.Count > 0)
		{
			code.AppendLine("\t[");
			for (var index = 0; index < types.Count; index++)
			{
				WriteKind(code, types[index], index, package);
			}

			code.AppendLine(hasExports ? "\t]," : "\t];");
		}
		else if (hasExports)
		{
			code.AppendLine("\t[],");
		}

		if (hasExports)
		{
			code.AppendLine("\t[");
			foreach (var export in exports)
			{
				code.AppendLine($"\t\t{export}.All,");
			}

			code.AppendLine("\t]);");
		}

		for (var index = 0; index < types.Count; index++)
		{
			WriteCreate(code, types[index], index);
			WriteWrite(code, types[index], index);
		}

		code.AppendLine("}");
		return code.ToString();
	}

	private static void WriteKind(StringBuilder code, CustomTypeModel type, int number, Package package)
	{
		code.AppendLine($"\t\tnew {Profiles}CustomKind<{type.TypeName}>()");
		code.AppendLine("\t\t{");
		code.AppendLine($"\t\t\tCreate = Create{number},");
		code.AppendLine($"\t\t\tWrite = Write{number},");
		if (package.Id is not null)
		{
			Optional(code, "\t\t\t", "PackageVersion", package.Version);
		}

		code.AppendLine("\t\t\tSchema = new()");
		code.AppendLine("\t\t\t{");
		code.AppendLine($"\t\t\t\tType = {Literal(type.Name)},");
		code.AppendLine($"\t\t\t\tCategory = {Literal(type.Category)},");
		Optional(code, "\t\t\t\t", "Package", package.Id);
		Optional(code, "\t\t\t\t", "Label", type.Label);
		Optional(code, "\t\t\t\t", "Description", type.Description);
		Optional(code, "\t\t\t\t", "Output", type.Output);
		if (type.IsCentered)
		{
			code.AppendLine("\t\t\t\tCentered = true,");
		}

		if (type.Settings.Items.IsEmpty)
		{
			code.AppendLine("\t\t\t\tProperties = [],");
		}
		else
		{
			code.AppendLine("\t\t\t\tProperties =");
			code.AppendLine("\t\t\t\t[");
			foreach (var setting in type.Settings)
			{
				code.AppendLine($"\t\t\t\t\t{Schema(setting)},");
			}

			code.AppendLine("\t\t\t\t],");
		}

		code.AppendLine("\t\t\t},");
		code.AppendLine("\t\t},");
	}

	private static string Schema(SettingModel setting)
	{
		var parts = new List<string> { $"Name = {Literal(setting.Name)}", $"Value = {Literal(setting.Value)}" };
		Flag("Required", setting.Required);
		Flag("Nullable", setting.Nullable);
		Flag("List", setting.List);
		Flag("Integer", setting.Integer);
		Text("DefaultJson", setting.DefaultJson);
		Number("Min", setting.Min);
		Number("MinExclusive", setting.MinExclusive);
		Number("Max", setting.Max);
		Number("Step", setting.Step);
		Texts("Options", setting.Options);
		Texts("Accepts", setting.Accepts);
		if (setting.MouseMode is { } mode)
		{
			parts.Add($"MouseMode = (global::SharpSticks.InputAbstractions.MouseAxisMode){mode.ToString(CultureInfo.InvariantCulture)}");
		}

		Text("Device", setting.Device);
		Text("Label", setting.Label);
		Text("Description", setting.Description);
		return $"new() {{ {string.Join(", ", parts)} }}";

		void Flag(string name, bool value)
		{
			if (value)
			{
				parts.Add($"{name} = true");
			}
		}

		void Number(string name, double? value)
		{
			if (value is { } number)
			{
				parts.Add($"{name} = {number.ToString("R", CultureInfo.InvariantCulture)}D");
			}
		}

		void Text(string name, string? value)
		{
			if (value is not null)
			{
				parts.Add($"{name} = {Literal(value)}");
			}
		}

		void Texts(string name, EquatableArray<string> values)
		{
			if (!values.Items.IsEmpty)
			{
				parts.Add($"{name} = [{string.Join(", ", values.Select(Literal))}]");
			}
		}
	}

	private static void WriteCreate(StringBuilder code, CustomTypeModel type, int number)
	{
		code.AppendLine();
		code.AppendLine($"\tprivate static {type.TypeName} Create{number}({Profiles}CustomReader values)");
		code.AppendLine("\t{");
		code.AppendLine($"\t\tvar result = new {type.TypeName}()");
		code.AppendLine("\t\t{");
		var index = 0;
		foreach (var setting in type.Settings)
		{
			if (setting.Required)
			{
				code.AppendLine($"\t\t\t@{setting.PropertyName} = Read{number}_{index}(values.Get({Literal(setting.Name)})),");
			}

			index++;
		}

		code.AppendLine("\t\t};");
		index = 0;
		foreach (var setting in type.Settings)
		{
			// Only what is there, so that the type keeps its own defaults.
			if (!setting.Required)
			{
				code.AppendLine($"\t\tif (values.TryGet({Literal(setting.Name)}, out var value{index}))");
				code.AppendLine("\t\t{");
				code.AppendLine($"\t\t\tresult = result with {{ @{setting.PropertyName} = Read{number}_{index}(value{index}) }};");
				code.AppendLine("\t\t}");
			}

			index++;
		}

		code.AppendLine("\t\treturn result;");
		code.AppendLine("\t}");

		index = 0;
		foreach (var setting in type.Settings)
		{
			var read = setting.List
				? $"value.List<{setting.ValueTypeName}>(static item => {string.Format(CultureInfo.InvariantCulture, setting.Read, "item")})"
				: string.Format(CultureInfo.InvariantCulture, setting.Read, "value");
			code.AppendLine();
			code.AppendLine($"\tprivate static {setting.TypeName} Read{number}_{index}({Profiles}CustomValue value) =>");
			// Not just null: a union such as LayerReference would take that for one of its own cases.
			code.AppendLine(setting.Nullable ? $"\t\tvalue.IsNull ? default({setting.TypeName}) : {read};" : $"\t\t{read};");
			index++;
		}
	}

	private static void WriteWrite(StringBuilder code, CustomTypeModel type, int number)
	{
		code.AppendLine();
		code.AppendLine($"\tprivate static void Write{number}({type.TypeName} typed, {Profiles}CustomWriter writer)");
		code.AppendLine("\t{");
		var index = 0;
		foreach (var setting in type.Settings)
		{
			// A pattern would look inside a union, so a nullable value is asked in the old way.
			var value = !setting.Nullable ? $"typed.@{setting.PropertyName}"
				: setting.HasValue ? $"value{index}.Value"
				: $"value{index}";
			var isSet = setting.HasValue ? $"value{index}.HasValue" : $"value{index} is not null";
			var write = setting.List
				? $"writer.List<{setting.ValueTypeName}>({value}, item => {string.Format(CultureInfo.InvariantCulture, setting.Write, "item")})"
				: string.Format(CultureInfo.InvariantCulture, setting.Write, value);
			if (setting.Nullable)
			{
				code.AppendLine($"\t\tvar value{index} = typed.@{setting.PropertyName};");
				write = $"{isSet} ? {write} : null";
			}

			code.AppendLine($"\t\twriter.Set({Literal(setting.Name)}, {write});");
			index++;
		}

		code.AppendLine("\t}");
	}

	private static void Optional(StringBuilder code, string indent, string name, string? value)
	{
		if (value is not null)
		{
			code.AppendLine($"{indent}{name} = {Literal(value)},");
		}
	}

	private static string Literal(string text) => CustomTypeParser.Literal(text);
}
