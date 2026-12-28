using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace SharpSticks.Generators.CustomTypes;

/// <summary>A type that profiles can use, from wherever it comes.</summary>
internal sealed record ExportedType(string Key, string TypeName, string AssemblyName);

/// <summary>What the referenced assemblies have for profiles. For [assembly: GenerateExtensionExport].</summary>
internal sealed record ReferencedTypes
{
	private const string Library = "SharpSticks.InputAbstractions";

	/// <summary>Where the attribute is.</summary>
	public SourceLocation? Location { get; init; }

	/// <summary>The generated classes of other assemblies, with <c>global::</c>.</summary>
	public EquatableArray<string> Exports { get; init; }

	/// <summary>All that can be reached through <see cref="Exports"/>.</summary>
	public EquatableArray<ExportedType> Exported { get; init; }

	/// <summary>The types that no other assembly has a generated class for.</summary>
	public EquatableArray<CustomTypeModel> Types { get; init; }

	/// <summary>Null without the attribute.</summary>
	public static ReferencedTypes? Of(Compilation compilation, CancellationToken cancellation)
	{
		if (compilation.Assembly.GetAttributes().FirstOrDefault(static data => Is(data, "GenerateExtensionExportAttribute")) is not { } attribute)
		{
			return null;
		}

		var location = attribute.ApplicationSyntaxReference is { } syntax
			? new SourceLocation(syntax.SyntaxTree.FilePath, syntax.Span, syntax.SyntaxTree.GetLineSpan(syntax.Span, cancellation).Span)
			: null;
		var exports = new SortedSet<string>(StringComparer.Ordinal);
		var exported = new List<ExportedType>();
		var others = new List<IAssemblySymbol>();
		foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
		{
			cancellation.ThrowIfCancellationRequested();

			// Leaves out all of .NET without looking at its types.
			if (!assembly.Modules.Any(static module => module.ReferencedAssemblies.Any(static reference => reference.Name == Library)))
			{
				continue;
			}

			var attributes = assembly.GetAttributes();
			if (attributes.FirstOrDefault(static data => Is(data, "ExtensionExportAttribute"))
				    ?.ConstructorArguments.FirstOrDefault().Value is not INamedTypeSymbol export
			    || !compilation.IsSymbolAccessibleWithin(export, compilation.Assembly))
			{
				others.Add(assembly);
				continue;
			}

			exports.Add(export.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
			exported.AddRange(attributes.Where(static data => Is(data, "ExportedExtensionAttribute"))
				.Select(static data => data.ConstructorArguments)
				.Where(static arguments => arguments.Length == 3)
				.Select(static arguments => new ExportedType(Text(arguments[0]), Text(arguments[1]), Text(arguments[2]))));
		}

		// Another assembly may have written the code for some of them already.
		var known = new HashSet<(string, string)>(exported.Select(static type => (type.TypeName, type.AssemblyName)));
		var types = ImmutableArray.CreateBuilder<CustomTypeModel>();
		var marked = new HashSet<AssemblyIdentity>(others
			.Where(assembly => TypesIn(assembly.GlobalNamespace).Any(type => !cancellation.IsCancellationRequested && Marked(type) is not null))
			.Select(static assembly => assembly.Identity));
		cancellation.ThrowIfCancellationRequested();
		if (marked.Count > 0)
		{
			// Internal members of other assemblies are left out by default. Then a setting with an internal
			// setter would look like one without any, and be missing without a word.
			var complete = compilation.WithOptions(compilation.Options.WithMetadataImportOptions(MetadataImportOptions.All));
			foreach (var type in complete.SourceModule.ReferencedAssemblySymbols.Where(assembly => marked.Contains(assembly.Identity))
				         .SelectMany(static assembly => TypesIn(assembly.GlobalNamespace)))
			{
				cancellation.ThrowIfCancellationRequested();
				if (Marked(type) is { } derive
				    && !known.Contains((type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), type.ContainingAssembly.Name)))
				{
					types.Add(CustomTypeParser.Parse(type, derive, complete, location, cancellation));
				}
			}
		}

		return new()
		{
			Location = location,
			Exports = new([..exports]),
			Exported = new([..exported.Distinct()]),
			Types = new(types.ToImmutable()),
		};
	}

	private static AttributeData? Marked(INamedTypeSymbol type) =>
		type.GetAttributes().FirstOrDefault(static data => Is(data, "DeriveConfigAttribute"));

	private static string Text(TypedConstant constant) => constant.Value as string ?? string.Empty;

	private static bool Is(AttributeData attribute, string name) =>
		attribute.AttributeClass is { } type && type.Name == name && type.ContainingNamespace.ToDisplayString() == Library;

	private static IEnumerable<INamedTypeSymbol> TypesIn(INamespaceOrTypeSymbol container)
	{
		foreach (var member in container.GetMembers())
		{
			if (member is INamedTypeSymbol type)
			{
				yield return type;
			}

			if (member is INamespaceOrTypeSymbol inner)
			{
				foreach (var nested in TypesIn(inner))
				{
					yield return nested;
				}
			}
		}
	}
}
