using System.Linq;
using Microsoft.CodeAnalysis;

namespace SharpSticks.Generators.CustomTypes;

/// <summary>What the parser asks about records that derive from SharedSettings, and about [InPlaceOf].</summary>
internal static class SharedSettingsTypes
{
	/// <summary>One of <c>SharpSticks.Profiles.CustomCategories</c>, and the same word among <c>CustomValueKinds</c>.</summary>
	public const string Category = "sharedSettings";

	private const string Base = "global::SharpSticks.InputAbstractions.SharedSettings<T>";

	/// <summary>The <c>T</c> of SharedSettings&lt;T&gt;. Null if the type isn't derived from it.</summary>
	public static ITypeSymbol? SelfOf(ITypeSymbol type)
	{
		for (var part = type as INamedTypeSymbol; part is not null; part = part.BaseType)
		{
			if (part.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) == Base)
			{
				return part.TypeArguments[0];
			}
		}

		return null;
	}

	/// <summary>Why this can't be a value of shared settings. Null if it can.</summary>
	public static string? WhyNotIn(SettingModel setting) =>
		setting.List ? "a list has no single value that could be set"
		: setting.Nullable ? "it always needs a value, so write the usual one behind the property and remove the '?'"
		: setting.Required ? "it needs the usual value as its default, so remove 'required' and write one behind the property"
		: setting.Secret ? "a secret belongs into a connection"
		: setting.Value is "ratio" or "axisPosition" or "exponent" or "factor" or "mouseCounts" or "perSecond" or "duration" or "number" or "integer" or "bool" or "text" or "enum" or "process" ? null
		: "only numbers, times, texts, enums and bool can be";

	/// <summary>Why [InPlaceOf] doesn't work here. Null if it does, or if there is none.</summary>
	/// <param name="type">The type with the property.</param>
	/// <param name="property">The property with the attribute.</param>
	/// <param name="settings">The property that the attribute names first.</param>
	/// <param name="value">The value of the shared settings that it names.</param>
	public static string? WhyNot(INamedTypeSymbol type, IPropertySymbol property, AttributeData attribute, out IPropertySymbol? settings, out IPropertySymbol? value)
	{
		value = null;
		var (from, name) = (Argument(attribute, 0), Argument(attribute, 1));
		settings = Find(type, from);
		if (settings is null || SelfOf(settings.Type) is not { } shared)
		{
			return $"'{from}' is no property with shared settings";
		}

		value = Find(shared, name);
		if (value is null)
		{
			return $"'{shared.Name}' has no setting '{name}'";
		}

		var own = property.Type;
		if (own is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } wrapper)
		{
			own = wrapper.TypeArguments[0];
		}
		else if (own.IsValueType || own.NullableAnnotation != NullableAnnotation.Annotated)
		{
			return $"it has to be '{Short(value.Type)}?', because null means that the shared value counts";
		}

		return SymbolEqualityComparer.Default.Equals(own, value.Type) ? null : $"'{shared.Name}.{name}' is '{Short(value.Type)}', so this has to be '{Short(value.Type)}?'";
	}

	private static string Argument(AttributeData attribute, int index) => attribute.ConstructorArguments.ElementAtOrDefault(index).Value as string ?? string.Empty;

	private static string Short(ITypeSymbol type) => type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);

	private static IPropertySymbol? Find(ITypeSymbol type, string name)
	{
		for (var part = type as INamedTypeSymbol; part is not null; part = part.BaseType)
		{
			if (part.GetMembers(name).OfType<IPropertySymbol>().FirstOrDefault() is { } property)
			{
				return property;
			}
		}

		return null;
	}
}
