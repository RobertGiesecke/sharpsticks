using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace SharpSticks.Generators.CustomTypes;

// Everything here is compared by value and holds no symbols, so that the generator only runs again when
// a custom type has changed.

/// <summary>An array that is equal to another one with the same content.</summary>
internal readonly struct EquatableArray<T>(ImmutableArray<T> items) : IEquatable<EquatableArray<T>>, IEnumerable<T>
	where T : IEquatable<T>
{
	private readonly ImmutableArray<T> _Items = items;

	public ImmutableArray<T> Items => _Items.IsDefault ? ImmutableArray<T>.Empty : _Items;
	public bool Equals(EquatableArray<T> other) => Items.SequenceEqual(other.Items);
	public override bool Equals(object? obj) => obj is EquatableArray<T> other && Equals(other);
	public override int GetHashCode() => Items.Aggregate(17, static (hash, item) => unchecked(hash * 31 + (item?.GetHashCode() ?? 0)));
	public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)Items).GetEnumerator();
	IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed record SourceLocation(string Path, TextSpan Span, LinePositionSpan Lines)
{
	public static SourceLocation? Of(ISymbol symbol) =>
		symbol.Locations.FirstOrDefault(static location => location.IsInSource) is { } location
			? new(location.SourceTree!.FilePath, location.SourceSpan, location.GetLineSpan().Span)
			: null;

	public Location ToLocation() => Location.Create(Path, Span, Lines);
}

/// <param name="Id">The id of one of <see cref="CustomTypeDiagnostics"/>.</param>
/// <param name="Arguments">What goes into its message.</param>
internal sealed record Problem(string Id, SourceLocation? Location, EquatableArray<string> Arguments);

/// <summary>What the export to C# has to know about the names in the code.</summary>
internal static class CodeNames
{
	private const string Global = "global::";

	/// <summary>What a script calls the type.</summary>
	public static string Of(string typeName) => (typeName.StartsWith(Global, StringComparison.Ordinal) ? typeName.Substring(Global.Length) : typeName).TrimEnd('?');

	/// <summary>Begins the names of the generated methods for a value that is made of parts.</summary>
	public static string PartsMethod(string typeName)
	{
		var name = new System.Text.StringBuilder("Parts_");
		foreach (var letter in Of(typeName))
		{
			// Two different types never get one name.
			name.Append(letter == '_' ? "__" : char.IsLetterOrDigit(letter) ? letter.ToString() : "_" + (int)letter + "_");
		}

		return name.ToString();
	}

	/// <summary>The name in the code is that in the profile with a capital letter, so the description needs no word about it.</summary>
	public static bool IsUsual(string name, string code) => name.Length > 0 && char.ToUpperInvariant(name[0]) + name.Substring(1) == code;
}

/// <summary>A property with [Preview].</summary>
/// <param name="IsDrawing">It is a <c>System.Drawing.Color</c> and not a text.</param>
internal sealed record PreviewModel(string PropertyName, bool IsColor, bool IsDrawing);

/// <summary>What [ChoiceGrid] says, with the names of the settings in profiles.</summary>
internal sealed record GridModel(EquatableArray<string> Across, EquatableArray<string> Down, bool Shows);

/// <summary>What [ImportsFiles] says.</summary>
internal sealed record FileKindModel(string Name, EquatableArray<string> Extensions, EquatableArray<string> Folders);

/// <summary>A type with [DeriveConfig].</summary>
internal sealed record CustomTypeModel
{
	/// <summary>With <c>global::</c>.</summary>
	public required string TypeName { get; init; }

	public string Code => CodeNames.Of(TypeName);
	public required string AssemblyName { get; init; }

	/// <summary>What profiles call it.</summary>
	public required string Name { get; init; }

	/// <summary>One of <c>SharpSticks.Profiles.CustomCategories</c>.</summary>
	public required string Category { get; init; }

	/// <summary>One of <c>SharpSticks.Profiles.CustomOutputs</c>, only for a source.</summary>
	public string? Output { get; init; }

	public bool IsCentered { get; init; }

	/// <summary>It has [ChoosesOnly].</summary>
	public bool ChoosesOnly { get; init; }

	/// <summary>The sentence in [ChoosesOnly].</summary>
	public string? ChoosesOnlyReason { get; init; }

	public string? Label { get; init; }
	public string? Description { get; init; }
	public SourceLocation? Location { get; init; }
	public EquatableArray<SettingModel> Settings { get; init; }

	/// <summary>What an output shows, only for one with values of its own.</summary>
	public SettingModel? Shown { get; init; }

	public PreviewModel? Preview { get; init; }
	public GridModel? Grid { get; init; }

	/// <summary>The static property with [OfferedEntries].</summary>
	public string? EntriesProperty { get; init; }

	/// <summary>The static method with [OfferedFor].</summary>
	public string? EntriesMethod { get; init; }

	/// <summary>The static property with [TestValue], as an expression.</summary>
	public string? TestValue { get; init; }

	/// <summary>The text in [ProfileSwitch], only for a companion.</summary>
	public string? Switch { get; init; }

	/// <summary>Only for an importer.</summary>
	public EquatableArray<FileKindModel> Files { get; init; }

	public EquatableArray<Problem> Problems { get; init; }

	/// <summary>Whether code can be written for it.</summary>
	public bool IsUsable { get; init; }
}

internal sealed record SettingModel
{
	public required string PropertyName { get; init; }

	/// <summary>The name in the profile.</summary>
	public required string Name { get; init; }

	/// <summary>The type of the property, with <c>global::</c> and <c>?</c>.</summary>
	public required string TypeName { get; init; }

	/// <summary>The type of the value, or of an entry of the list.</summary>
	public required string ValueTypeName { get; init; }

	/// <summary>What the code calls an enum, or a value that is made of parts.</summary>
	public string? Code => Value is "enum" or "parts" ? CodeNames.Of(ValueTypeName) : null;

	/// <summary>What the code calls the property, if that isn't the usual.</summary>
	public string? PropertyCode => CodeNames.IsUsual(Name, PropertyName) ? null : PropertyName;

	/// <summary>One of <c>SharpSticks.Profiles.CustomValueKinds</c>.</summary>
	public required string Value { get; init; }

	/// <summary>The expression that reads it, with <c>{0}</c> for the stored value.</summary>
	public required string Read { get; init; }

	/// <summary>The expression that writes it, with <c>{0}</c> for the value.</summary>
	public required string Write { get; init; }

	public bool Required { get; init; }
	public bool Nullable { get; init; }

	/// <summary>The property is a <see cref="System.Nullable{T}"/>.</summary>
	public bool HasValue { get; init; }

	public bool List { get; init; }
	public bool Integer { get; init; }
	public bool Advanced { get; init; }

	/// <summary>It has [OfferEachValue].</summary>
	public bool OffersEach { get; init; }

	/// <summary>Of [InputDevice].</summary>
	public int? Vendor { get; init; }

	/// <summary>Of [InputDevice]: "1028, 1029", as both C# and JSON have them between the brackets of a list.</summary>
	public string? Products { get; init; }

	/// <summary>It has [ShownWithoutRule].</summary>
	public bool ShownWithoutRule { get; init; }

	/// <summary>It has [FollowsAxis].</summary>
	public bool FollowsAxis { get; init; }

	/// <summary>It has [Secret].</summary>
	public bool Secret { get; init; }

	/// <summary>What profiles call the type of the connection.</summary>
	public string? Connection { get; init; }

	/// <summary>What profiles call the shared settings that the property has.</summary>
	public string? SharedSettings { get; init; }

	/// <summary>Of [InPlaceOf]: the setting with the shared settings.</summary>
	public string? SettingsFrom { get; init; }

	/// <summary>Of [InPlaceOf]: the value of those.</summary>
	public string? InPlaceOf { get; init; }

	public string? DefaultJson { get; init; }
	public double? Min { get; init; }
	public double? MinExclusive { get; init; }
	public double? Max { get; init; }
	public double? Step { get; init; }

	/// <summary>It has [InRange].</summary>
	public bool Ranged { get; init; }

	/// <summary>The expression with the numbers from [ChooseFrom].</summary>
	public string? Choices { get; init; }

	/// <summary>The same as one array of <c>double</c>, without SharpSticks.Profiles.</summary>
	public string? ChoiceNumbers { get; init; }

	/// <summary>The expression that makes a <c>double</c> of the value, with <c>{0}</c> for it: the other way round than <see cref="FromNumber"/>.</summary>
	public string ToNumber => Value switch
	{
		"enum" => $"({{0}} switch {{{{ {string.Concat(Options.Select((_, index) => $"{ValueTypeName}.@{OptionNames.Items[index]} => {index}.0, "))}_ => 0.0 }}}})",
		"duration" when ValueTypeName != "double" => "{0}.TotalMilliseconds",
		_ => "(double){0}",
	};

	/// <summary>The members of the enum, in the order of <see cref="Options"/>.</summary>
	public EquatableArray<string> OptionNames { get; init; }

	/// <summary>The expression that makes the value of a number, with <c>{0}</c> for it. For an enum, that is the place of the option. Null if there is none.</summary>
	public string? FromNumber { get; init; }

	public EquatableArray<string> Options { get; init; }

	/// <summary>What the code calls them. Empty if that is only their name with a capital letter.</summary>
	public EquatableArray<string> OptionCodes { get; init; }

	public EquatableArray<string> Accepts { get; init; }

	/// <summary>What the value is made of.</summary>
	public EquatableArray<SettingModel> Parts { get; init; }

	/// <summary>For a value that is made of parts.</summary>
	public PreviewModel? Preview { get; init; }

	/// <inheritdoc cref="Preview"/>
	public GridModel? Grid { get; init; }

	/// <summary>The number of a <c>MouseAxisMode</c>.</summary>
	public int? MouseMode { get; init; }

	/// <summary>The setting with the device of a button.</summary>
	public string? Device { get; init; }

	/// <summary>What the property of a device has, if not a reference to it.</summary>
	public string? Holds { get; init; }

	public string? Label { get; init; }
	public string? Description { get; init; }
}
