using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SharpSticks.Generators.CustomTypes;

/// <summary>Reads a type with [DeriveConfig] and its settings.</summary>
internal sealed class CustomTypeParser
{
	private const string Library = "global::SharpSticks.InputAbstractions.";
	private const string AxisModifier = Library + "IAxisModifier";
	private const string MacroAction = Library + "IMacroAction";
	private const string ButtonTarget = Library + "ButtonTarget";

	/// <summary>These also say what they are, and there is at most one on a property.</summary>
	private static readonly ImmutableHashSet<string> NumberAttributes =
		ImmutableHashSet.Create("Ratio", "AxisPosition", "Exponent", "Factor", "MouseCounts", "PerSecond", "Duration");

	private static readonly ImmutableHashSet<string> OtherAttributes =
		ImmutableHashSet.Create("InputDevice", "OutputDevice", "ButtonNumber", "LayerName", "ProcessName", "AxisInput");

	private const string ConfigLibrary = "global::SharpSticks.Config.";

	/// <summary>
	/// The library's types that a profile has a form for, and the kinds that this form can have. By their
	/// name in <see cref="Library"/>, or by the full one.
	/// </summary>
	private static readonly Dictionary<string, (string Value, string[] Accepts)> LibraryTypes = new()
	{
		["IAxisModifier"] = ("modifier", []),
		["AxisCurve"] = ("modifier", ["curve"]),
		[ConfigLibrary + "BlendedAxisCurve"] = ("modifier", ["blended"]),
		[ConfigLibrary + "WhenButtonPressedAxisModifier"] = ("modifier", ["whenPressed"]),
		["AxisBindingWithModifier"] = ("modifier", ["axisValue"]),
		["ModifierChain"] = ("modifier", ["chain"]),
		["IMacroAction"] = ("macroAction", []),
		["IAxisSource"] = ("axisSource", []),
		["AxisBinding"] = ("axisSource", ["axis"]),
		["MouseAxisBinding"] = ("axisSource", ["mouseAxis"]),
		["IButtonSource"] = ("buttonSource", []),
		["ButtonBinding"] = ("buttonSource", ["button"]),
		["KeyBinding"] = ("buttonSource", ["key"]),
		["MouseButtonBinding"] = ("buttonSource", ["mouseButton"]),
		["ProcessCondition"] = ("buttonSource", ["process"]),
		["ButtonTarget"] = ("buttonTarget", []),
		["OutputButtonBinding"] = ("buttonTarget", ["outputButton"]),
		["KeyTarget"] = ("buttonTarget", ["key"]),
		["MouseButtonTarget"] = ("buttonTarget", ["mouseButton"]),
		["ScrollTarget"] = ("buttonTarget", ["scroll"]),
	};

	private readonly INamedTypeSymbol _Type;
	private readonly Compilation _Compilation;
	private readonly CancellationToken _Cancellation;
	private readonly List<Problem> _Problems = [];

	/// <summary>A constructor with a body can change every default.</summary>
	private readonly bool _HasConstructorCode;

	private bool _IsMacroAction;
	private bool _IsOutput;
	private bool _IsAxisSource;
	private bool _IsButtonSource;

	/// <summary>Where problems of a type from another assembly are shown. Null if it is from this one.</summary>
	private readonly SourceLocation? _Elsewhere;

	private bool IsFromElsewhere => !SymbolEqualityComparer.Default.Equals(_Type.ContainingAssembly, _Compilation.Assembly);

	private CustomTypeParser(INamedTypeSymbol type, Compilation compilation, SourceLocation? elsewhere, CancellationToken cancellation)
	{
		_Elsewhere = elsewhere;
		_Type = type;
		_Compilation = compilation;
		_Cancellation = cancellation;
		_HasConstructorCode = BaseTypes(type).SelectMany(static part => part.InstanceConstructors)
			.Any(constructor => constructor.Parameters.IsEmpty && constructor.DeclaringSyntaxReferences
				.Any(reference => reference.GetSyntax(cancellation) is ConstructorDeclarationSyntax));
	}

	public static CustomTypeModel Parse(GeneratorAttributeSyntaxContext context, CancellationToken cancellation) =>
		new CustomTypeParser((INamedTypeSymbol)context.TargetSymbol, context.SemanticModel.Compilation, null, cancellation).Parse(context.Attributes[0]);

	/// <summary>Reads a type of a referenced assembly.</summary>
	/// <param name="attribute">The [DeriveConfig] on it.</param>
	/// <param name="location">Where to show what is wrong with it.</param>
	public static CustomTypeModel Parse(INamedTypeSymbol type, AttributeData attribute, Compilation compilation, SourceLocation? location,
		CancellationToken cancellation) => new CustomTypeParser(type, compilation, location, cancellation).Parse(attribute);

	private CustomTypeModel Parse(AttributeData attribute)
	{
		var name = attribute.ConstructorArguments.FirstOrDefault().Value as string ?? string.Empty;
		var category = CheckType(name);
		var settings = category is null ? [] : Settings();
		return new()
		{
			TypeName = Text(_Type),
			AssemblyName = _Type.ContainingAssembly.Name,
			Name = name,
			Category = category ?? string.Empty,
			Output = category != "source" ? null : _IsAxisSource ? "axis" : "button",
			IsCentered = _IsAxisSource && !Implements(_Type, Library + "IUncenteredComputedAxisSource"),
			ChoosesOnly = category == "source" && HasAttribute(_Type, "ChoosesOnlyAttribute"),
			Label = TextOf(_Type, "DisplayNameAttribute"),
			Description = DescriptionOf(_Type),
			Location = LocationOf(_Type),
			Settings = new(settings),
			Problems = new([.._Problems]),
			IsUsable = category is not null && _Problems.All(static problem => problem.Id == CustomTypeDiagnostics.LooksLikeDevice.Id || problem.Id == CustomTypeDiagnostics.AdvancedRequired.Id),
		};
	}

	// ---- The type ---------------------------------------------------------------------------------

	private string? CheckType(string name)
	{
		var before = _Problems.Count;
		if (!_Type.IsRecord || _Type.IsAbstract || BaseOrContainingIsGeneric()
		    || !_Type.InstanceConstructors.Any(static constructor => constructor.Parameters.IsEmpty && IsAccessible(constructor))
		    || (IsFromElsewhere && !_Type.InstanceConstructors.Any(static constructor =>
			    constructor.Parameters.IsEmpty && constructor.DeclaredAccessibility == Accessibility.Public)))
		{
			Add(CustomTypeDiagnostics.NotARecord, _Type, _Type.Name);
		}

		for (var type = _Type; type is not null; type = type.ContainingType)
		{
			if (IsVisible(type) && !type.IsFileLocal)
			{
				continue;
			}

			if (IsFromElsewhere)
			{
				Add(CustomTypeDiagnostics.NotPublic, _Type, _Type.Name, _Type.ContainingAssembly.Name);
			}
			else
			{
				Add(CustomTypeDiagnostics.NotAccessible, _Type, _Type.Name);
			}

			break;
		}

		if (name.Length == 0 || !char.IsLetter(name[0]) || !name.All(static c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_'))
		{
			Add(CustomTypeDiagnostics.InvalidName, _Type, name);
		}

		// Those of BuiltInSources in SharpSticks.Profiles, which are found first.
		if (name is "axisZone" or "program" or "buttonState")
		{
			Add(CustomTypeDiagnostics.ReservedName, _Type, name);
		}

		var isModifier = Implements(_Type, AxisModifier);
		_IsMacroAction = Implements(_Type, MacroAction);
		_IsOutput = BaseTypes(_Type).Any(static part => Text(part) == ButtonTarget);

		_IsAxisSource = Implements(_Type, Library + "IComputedAxisSource");
		_IsButtonSource = Implements(_Type, Library + "IComputedButtonSource");

		//TODO: button modifiers. The runtime never calls one.
		// Of all sources outside the library, the runtime only takes computed ones, also for data from outside.
		if (Implements(_Type, Library + "IButtonModifier"))
		{
			Add(CustomTypeDiagnostics.NotSupportedYet, _Type, _Type.Name, "IButtonModifier", "remove [DeriveConfig]");
		}
		else if (!_IsAxisSource && Implements(_Type, Library + "IAxisSource"))
		{
			Add(CustomTypeDiagnostics.NotSupportedYet, _Type, _Type.Name, "IAxisSource",
				"implement IComputedAxisSource, which is also for data from outside, or remove [DeriveConfig]");
		}
		else if (!_IsButtonSource && Implements(_Type, Library + "IButtonSource"))
		{
			Add(CustomTypeDiagnostics.NotSupportedYet, _Type, _Type.Name, "IButtonSource",
				"implement IComputedButtonSource, which is also for data from outside, or remove [DeriveConfig]");
		}
		else if (new[] { isModifier, _IsMacroAction, _IsOutput, _IsAxisSource, _IsButtonSource }.Count(static implements => implements) != 1)
		{
			Add(CustomTypeDiagnostics.NotSupported, _Type, _Type.Name);
		}

		return _Problems.Count > before ? null : isModifier ? "modifier" : _IsMacroAction ? "macroAction" : _IsOutput ? "output" : "source";
	}

	private bool BaseOrContainingIsGeneric()
	{
		for (var type = _Type; type is not null; type = type.ContainingType)
		{
			if (type.IsGenericType)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>The type and what it inherits from, the most basic one first.</summary>
	private static IEnumerable<INamedTypeSymbol> BaseTypes(INamedTypeSymbol type)
	{
		var types = new Stack<INamedTypeSymbol>();
		for (var part = type; part is { SpecialType: not SpecialType.System_Object }; part = part.BaseType)
		{
			types.Push(part);
		}

		return types;
	}

	// ---- Settings ---------------------------------------------------------------------------------

	private ImmutableArray<SettingModel> Settings()
	{
		// An override replaces the property it overrides and keeps its place.
		var properties = new List<IPropertySymbol>();
		foreach (var part in BaseTypes(_Type))
		{
			foreach (var member in part.GetMembers())
			{
				if (member is IFieldSymbol { IsRequired: true })
				{
					Add(CustomTypeDiagnostics.UnsupportedSetting, member, member.Name, "it is a required field. Only properties are settings");
				}

				if (member is not IPropertySymbol { IsStatic: false, IsIndexer: false } property)
				{
					continue;
				}

				var index = properties.FindIndex(other => other.Name == property.Name);
				if (index < 0)
				{
					properties.Add(property);
				}
				else
				{
					properties[index] = property;
				}
			}
		}

		var settings = new List<(SettingModel Setting, IPropertySymbol Property, string? DeviceProperty)>();
		foreach (var property in properties)
		{
			_Cancellation.ThrowIfCancellationRequested();
			if (HasAttribute(property, "ConfigIgnoreAttribute"))
			{
				if (property.IsRequired)
				{
					Add(CustomTypeDiagnostics.IgnoredRequired, property, property.Name);
				}

				continue;
			}

			if (IsSetting(property) && !(IsVisible(property.GetMethod!) && IsVisible(property.SetMethod!)))
			{
				Add(CustomTypeDiagnostics.NotPublic, property, $"{_Type.Name}.{property.Name}", _Type.ContainingAssembly.Name);
			}
			else if (IsSetting(property))
			{
				if (Setting(property) is var (setting, deviceProperty))
				{
					settings.Add((setting, property, deviceProperty));
				}
			}
			else if (Meaning(property) is { } attribute)
			{
				Add(CustomTypeDiagnostics.WrongAttribute, property, property.Name, ShortName(attribute),
					"only a public property that can be set with 'init' or 'set' is a setting");
			}
		}

		var names = new HashSet<string>(StringComparer.Ordinal);
		var result = ImmutableArray.CreateBuilder<SettingModel>(settings.Count);
		foreach (var (setting, property, deviceProperty) in settings)
		{
			if (!names.Add(setting.Name))
			{
				Add(CustomTypeDiagnostics.DuplicateSetting, property, property.Name, setting.Name);
			}

			if (deviceProperty is null)
			{
				result.Add(setting);
				continue;
			}

			var device = settings.FirstOrDefault(other => other.Property.Name == deviceProperty).Setting;
			if (device is not { Value: "inputDevice" or "outputDevice", List: false })
			{
				Add(CustomTypeDiagnostics.UnknownDevice, property, property.Name, deviceProperty);
				continue;
			}

			result.Add(setting with { Device = device.Name });
		}

		return result.ToImmutable();
	}

	private static bool IsSetting(IPropertySymbol property) =>
		property is { DeclaredAccessibility: Accessibility.Public, GetMethod: { } get, SetMethod: { } set }
		&& IsAccessible(get) && IsAccessible(set);

	private (SettingModel Setting, string? DeviceProperty)? Setting(IPropertySymbol property)
	{
		var type = property.Type;
		var nullable = type.NullableAnnotation == NullableAnnotation.Annotated && type.IsReferenceType;
		if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } wrapper)
		{
			type = wrapper.TypeArguments[0];
			nullable = true;
		}

		var list = false;
		if (type is INamedTypeSymbol { Name: "ImmutableArray", TypeArguments.Length: 1 } array
		    && Text(array.OriginalDefinition).StartsWith("global::System.Collections.Immutable.ImmutableArray<", StringComparison.Ordinal))
		{
			list = true;
			type = array.TypeArguments[0];
			if (type.NullableAnnotation == NullableAnnotation.Annotated || type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
			{
				Add(CustomTypeDiagnostics.UnsupportedSetting, property, property.Name, "the entries of a list can't be null");
				return null;
			}
		}

		var attributes = property.GetAttributes().Where(IsMeaning).ToArray();
		if (attributes.Length > 1)
		{
			Add(CustomTypeDiagnostics.WrongAttribute, property, property.Name, ShortName(attributes[1]),
				$"it already has [{ShortName(attributes[0])}]");
			return null;
		}

		var attribute = attributes.FirstOrDefault();
		var problems = _Problems.Count;
		if (Describe(property, type, attribute) is not { } described)
		{
			if (_Problems.Count == problems)
			{
				Add(CustomTypeDiagnostics.UnsupportedSetting, property, property.Name,
					$"'{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' is not a type that settings can have");
			}

			return null;
		}

		if (_IsMacroAction && described.Value == "modifier")
		{
			Add(CustomTypeDiagnostics.UnsupportedSetting, property, property.Name, "a macro step can't run a modifier");
			return null;
		}

		if ((_IsAxisSource || _IsButtonSource) && described.Value == "macroAction")
		{
			Add(CustomTypeDiagnostics.UnsupportedSetting, property, property.Name, "a source can't run a macro step");
			return null;
		}

		if (attribute is null && LooksLikeDevice(property.Name, type))
		{
			Add(CustomTypeDiagnostics.LooksLikeDevice, property, property.Name);
		}

		var customName = property.GetAttributes().FirstOrDefault(static data => data.AttributeClass?.Name == "ConfigNameAttribute")
			?.ConstructorArguments.FirstOrDefault().Value as string;
		if (customName is not null && string.IsNullOrWhiteSpace(customName))
		{
			Add(CustomTypeDiagnostics.InvalidName, property, customName);
			return null;
		}

		var setting = described with
		{
			PropertyName = property.Name,
			Name = customName ?? CamelCase(property.Name) + (described.Value == "duration" ? "Ms" : ""),
			TypeName = Text(property.Type),
			ValueTypeName = Text(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated)),
			Required = property.IsRequired,
			Nullable = nullable,
			HasValue = nullable && property.Type.IsValueType,
			List = list,
			Advanced = HasAttribute(property, "AdvancedSettingAttribute"),
			DefaultJson = property.IsRequired ? null : DefaultOf(property, type, described, nullable, list),
			Label = TextOf(property, "DisplayNameAttribute"),
			Description = DescriptionOf(property),
		};
		CheckDefault(property, setting);
		if (setting is { Advanced: true, Required: true })
		{
			Add(CustomTypeDiagnostics.AdvancedRequired, property, property.Name);
		}

		return (setting, attribute?.AttributeClass?.Name == "ButtonNumberAttribute"
			? attribute.ConstructorArguments.FirstOrDefault().Value as string ?? string.Empty
			: null);
	}

	private static bool LooksLikeDevice(string name, ITypeSymbol type) => type.SpecialType switch
	{
		SpecialType.System_Int32 or SpecialType.System_UInt32 => name.EndsWith("DeviceId", StringComparison.Ordinal),
		SpecialType.System_String => name.EndsWith("DeviceName", StringComparison.Ordinal),
		_ => false,
	};

	/// <summary>What the value is and how it is read and written. The names are filled in by the caller.</summary>
	private SettingModel? Describe(IPropertySymbol property, ITypeSymbol type, AttributeData? attribute)
	{
		var meaning = attribute is null ? null : ShortName(attribute);
		var typeName = Text(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated));
		switch (type.SpecialType)
		{
			case SpecialType.System_Double:
				return meaning is null || (NumberAttributes.Contains(meaning) && meaning != "Duration")
					? Range(property, attribute, Create(meaning is null ? "number" : CamelCase(meaning), "{0}.Number()", "writer.Number({0})"))
					: Wrong();
			case SpecialType.System_Int32:
				return meaning switch
				{
					null => Create("integer", "{0}.Integer()", "writer.Integer({0})") with { Integer = true },
					"MouseCounts" => Range(property, attribute,
						Create("mouseCounts", "{0}.Integer()", "writer.Integer({0})") with { Integer = true }),
					"ButtonNumber" => Create("buttonNumber", "{0}.Integer()", "writer.Integer({0})") with { Integer = true, Min = 1 },
					"InputDevice" => Create("inputDevice", "{0}.InputDevice().DeviceId", "writer.InputDevice({0})") with { Holds = "number" },
					_ => Wrong(),
				};
			case SpecialType.System_UInt32:
				return meaning switch
				{
					null => Create("integer", "{0}.UnsignedInteger()", "writer.UnsignedInteger({0})") with
					{
						Integer = true, Min = 0, Max = uint.MaxValue,
					},
					"OutputDevice" => Create("outputDevice", "{0}.OutputDevice().DeviceId", "writer.OutputDevice({0})") with { Holds = "number" },
					_ => Wrong(),
				};
			case SpecialType.System_Boolean:
				return meaning is null ? Create("bool", "{0}.Boolean()", "writer.Boolean({0})") : Wrong();
			case SpecialType.System_String:
				return meaning switch
				{
					null => Create("text", "{0}.Text()", "writer.Text({0})"),
					"LayerName" => Create("layer", "{0}.Text()", "writer.Layer({0})"),
					"ProcessName" => Create("process", "{0}.Text()", "writer.Text({0})"),
					"InputDevice" => Create("inputDevice", "{0}.InputDeviceName()", "writer.InputDeviceName({0})") with { Holds = "text" },
					"OutputDevice" => Create("outputDevice", "{0}.Text()", "writer.OutputDeviceId({0})") with { Holds = "text" },
					_ => Wrong(),
				};
		}

		if (type.TypeKind == TypeKind.Enum)
		{
			return meaning is null ? EnumSetting((INamedTypeSymbol)type, typeName) : Wrong();
		}

		switch (typeName)
		{
			case "global::System.TimeSpan":
				return meaning is null or "Duration"
					? Range(property, attribute, Create("duration", "{0}.Duration()", "writer.Duration({0})"))
					: Wrong();
			case "global::SharpSticks.InputSynthesis.Keyboard.Key":
				return meaning is null ? Create("key", "{0}.Key()", "writer.Key({0})") : Wrong();
			case "global::SharpSticks.InputSynthesis.Mouse.MouseButton":
				return meaning is null ? Create("mouseButton", "{0}.MouseButton()", "writer.MouseButton({0})") : Wrong();
			case Library + "InputDeviceRef":
				return meaning is null or "InputDevice" ? Create("inputDevice", "{0}.InputDevice()", "writer.InputDevice({0})") : Wrong();
			case Library + "OutputDeviceRef":
				return meaning is null or "OutputDevice" ? Create("outputDevice", "{0}.OutputDevice()", "writer.OutputDevice({0})") : Wrong();
			case Library + "LayerReference":
				return meaning is null or "LayerName"
					? Create("layer", $"new {Library}LayerReference({{0}}.Text())", "writer.Layer({0}.LayerName)")
					: Wrong();
		}

		var libraryName = typeName.StartsWith(Library, StringComparison.Ordinal) ? typeName.Substring(Library.Length) : typeName;
		if (!LibraryTypes.TryGetValue(libraryName, out var known))
		{
			return meaning is null ? null : Wrong();
		}

		if (meaning is not null && !(meaning == "AxisInput" && known.Value == "axisSource"))
		{
			return Wrong();
		}

		var method = char.ToUpperInvariant(known.Value[0]) + known.Value.Substring(1);
		return Create(known.Value, known.Value == "macroAction" ? "{0}.MacroAction()" : $"{{0}}.{method}<{typeName}>()", $"writer.{method}({{0}})") with
		{
			Accepts = new([..known.Accepts]),
			MouseMode = attribute?.NamedArguments.FirstOrDefault(static argument => argument.Key == "MouseMode").Value.Value as int?,
		};

		SettingModel? Wrong()
		{
			Add(CustomTypeDiagnostics.WrongAttribute, property, property.Name, meaning!,
				$"it is not meant for the type '{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'");
			return null;
		}
	}

	private static SettingModel Create(string value, string read, string write) => new()
	{
		PropertyName = string.Empty, Name = string.Empty, TypeName = string.Empty, ValueTypeName = string.Empty,
		Value = value, Read = read, Write = write,
	};

	private static SettingModel EnumSetting(INamedTypeSymbol type, string typeName)
	{
		var options = Options(type);
		var read = new StringBuilder("{0}.Text() switch {{ ");
		var write = new StringBuilder("writer.Option({0} switch {{ ");
		foreach (var (field, name) in options)
		{
			read.Append($"{Literal(name)} => {typeName}.@{field.Name}, ");
			write.Append($"{typeName}.@{field.Name} => {Literal(name)}, ");
		}

		return Create("enum", $"({read}_ => throw {{0}}.UnknownOption() }}}})", $"{write}_ => null }}}})") with
		{
			Options = new([..options.Select(static option => option.Name)]),
			OptionCodes = new(options.All(static option => CodeNames.IsUsual(option.Name, option.Field.Name)) ? [] : [..options.Select(static option => option.Field.Name)]),
		};
	}

	/// <summary>Two names for the same value would be two equal cases, so only the first one counts.</summary>
	private static (IFieldSymbol Field, string Name)[] Options(INamedTypeSymbol type)
	{
		var fields = type.GetMembers().OfType<IFieldSymbol>().Where(static field => field.HasConstantValue)
			.GroupBy(static field => field.ConstantValue).Select(static group => group.First()).ToArray();
		var names = fields.Select(static field => CamelCase(field.Name)).ToArray();

		// Names that only differ in their first letter stay as they are.
		return names.Distinct().Count() == names.Length
			? [..fields.Zip(names, static (field, name) => (field, name))]
			: [..fields.Select(static field => (field, field.Name))];
	}

	// ---- Ranges and defaults ----------------------------------------------------------------------

	private SettingModel Range(IPropertySymbol property, AttributeData? attribute, SettingModel setting)
	{
		setting = setting.Value switch
		{
			"ratio" => setting with { Min = 0, Max = 1 },
			"axisPosition" => setting with { Min = Argument("Unsigned") is true ? 0 : -1, Max = 1 },
			"exponent" or "mouseCounts" => setting with { MinExclusive = 0 },
			"perSecond" or "duration" => setting with { Min = 0 },
			_ => setting,
		};

		var min = Number("Min");
		var max = Number("Max");
		var step = Number("Step");
		if (min > max)
		{
			Add(CustomTypeDiagnostics.InvalidRange, property, property.Name, "has a Min above its Max");
		}
		else if (setting.Value != "duration" && (min < setting.Min || min > setting.Max || min <= setting.MinExclusive)
		         || max > setting.Max || max < (min ?? setting.Min) || max <= setting.MinExclusive)
		{
			Add(CustomTypeDiagnostics.InvalidRange, property, property.Name,
				$"goes beyond what [{ShortName(attribute!)}] allows. It can only be narrower.");
		}

		if (step <= 0)
		{
			Add(CustomTypeDiagnostics.InvalidRange, property, property.Name, "has a Step that is not above 0");
		}

		return setting with
		{
			Min = min ?? setting.Min,
			MinExclusive = min is null ? setting.MinExclusive : null,
			Max = max ?? setting.Max,
			Step = step,
		};

		object? Argument(string name) => attribute?.NamedArguments.FirstOrDefault(argument => argument.Key == name).Value.Value;
		double? Number(string name) => Argument(name) is double value && !double.IsNaN(value) ? value : null;
	}

	private void CheckDefault(IPropertySymbol property, SettingModel setting)
	{
		// 0 as the number of a button means "none". A range that contains nothing is reported already.
		if (setting.List || setting.Value == "buttonNumber" || setting.Min > setting.Max
		    || !double.TryParse(setting.DefaultJson, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
		{
			return;
		}

		if (value < setting.Min || value > setting.Max || value <= setting.MinExclusive)
		{
			Add(CustomTypeDiagnostics.DefaultOutOfRange, property, property.Name, setting.DefaultJson!);
		}
	}

	/// <summary>Null if only the running program can tell.</summary>
	private string? DefaultOf(IPropertySymbol property, ITypeSymbol type, SettingModel setting, bool nullable, bool list)
	{
		if (_HasConstructorCode
		    || property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_Cancellation) is not PropertyDeclarationSyntax syntax
		    // The code of a referenced project can be there, but this compilation can't look into it.
		    || !_Compilation.ContainsSyntaxTree(syntax.SyntaxTree)
		    || syntax.ExpressionBody is not null
		    || syntax.AccessorList?.Accessors.Any(static accessor =>
			    accessor.IsKind(SyntaxKind.GetAccessorDeclaration) && (accessor.Body is not null || accessor.ExpressionBody is not null)) != false)
		{
			return null;
		}

		// 0 is a device or a key like any other, and layers have other names in a profile.
		var isOpaque = setting.Value is "inputDevice" or "outputDevice" or "layer" or "key" or "mouseButton";
		if (syntax.Initializer?.Value is not { } initializer)
		{
			return nullable ? "null"
				: list ? "[]"
				: isOpaque || !type.IsValueType ? null
				: setting.Value switch
				{
					"bool" => "false",
					"enum" => OptionJson(type, 0),
					_ => "0",
				};
		}

		if (list && initializer is CollectionExpressionSyntax { Elements.Count: 0 })
		{
			return "[]";
		}

		var model = _Compilation.GetSemanticModel(initializer.SyntaxTree);
		var constant = model.GetConstantValue(initializer, _Cancellation);
		if (constant is { HasValue: true, Value: null })
		{
			return nullable ? "null" : null;
		}

		if (list || isOpaque)
		{
			return null;
		}

		if (setting.Value == "duration")
		{
			return Milliseconds(initializer, model) is { } milliseconds ? Json(milliseconds) : null;
		}

		return constant is not { HasValue: true, Value: { } value } ? null
			: setting.Value == "enum" ? OptionJson(type, Convert.ToInt64(value, CultureInfo.InvariantCulture))
			: value switch
			{
				bool flag => flag ? "true" : "false",
				string text => JsonText(text),
				char => null,
				_ => Json(Convert.ToDouble(value, CultureInfo.InvariantCulture)),
			};
	}

	private double? Milliseconds(ExpressionSyntax expression, SemanticModel model)
	{
		if (model.GetSymbolInfo(expression, _Cancellation).Symbol is not { ContainingType: { } owner } symbol
		    || Text(owner) != "global::System.TimeSpan")
		{
			return null;
		}

		if (symbol is IFieldSymbol { Name: "Zero" })
		{
			return 0;
		}

		double? factor = symbol.Name switch
		{
			"FromMilliseconds" => 1,
			"FromSeconds" => 1000,
			"FromMinutes" => 60 * 1000,
			"FromHours" => 60 * 60 * 1000,
			"FromDays" => 24 * 60 * 60 * 1000,
			_ => null,
		};
		if (factor is null || expression is not InvocationExpressionSyntax { ArgumentList.Arguments: { Count: 1 } arguments }
		    || model.GetConstantValue(arguments[0].Expression, _Cancellation) is not { HasValue: true, Value: { } value })
		{
			return null;
		}

		// To whole ticks, as TimeSpan does it.
		const double ticksPerMillisecond = 10_000;
		return Math.Round(Convert.ToDouble(value, CultureInfo.InvariantCulture) * factor.Value * ticksPerMillisecond) / ticksPerMillisecond;
	}

	private static string? OptionJson(ITypeSymbol type, long value)
	{
		var name = Options((INamedTypeSymbol)type)
			.FirstOrDefault(option => Convert.ToInt64(option.Field.ConstantValue, CultureInfo.InvariantCulture) == value).Name;
		return name is null ? null : JsonText(name);
	}

	private static string? Json(double value) =>
		double.IsNaN(value) || double.IsInfinity(value) ? null : value.ToString("R", CultureInfo.InvariantCulture);

	private static string JsonText(string text)
	{
		var json = new StringBuilder("\"");
		foreach (var c in text)
		{
			if (c is '"' or '\\')
			{
				json.Append('\\').Append(c);
			}
			else if (c < ' ')
			{
				json.Append($"\\u{(int)c:x4}");
			}
			else
			{
				json.Append(c);
			}
		}

		return json.Append('"').ToString();
	}

	// ---- Symbols and names ------------------------------------------------------------------------

	private void Add(DiagnosticDescriptor descriptor, ISymbol symbol, params string[] arguments) =>
		_Problems.Add(new(descriptor.Id, LocationOf(symbol), new([..arguments])));

	private SourceLocation? LocationOf(ISymbol symbol) =>
		IsFromElsewhere ? _Elsewhere : SourceLocation.Of(symbol) ?? SourceLocation.Of(_Type);

	private static AttributeData? Meaning(ISymbol symbol) => symbol.GetAttributes().FirstOrDefault(IsMeaning);

	// By the simple name: scripts have an OutputDeviceAttribute of their own, which hides the library's.
	private static bool IsMeaning(AttributeData attribute) =>
		attribute.AttributeClass is { Name: var name } type
		&& name.EndsWith("Attribute", StringComparison.Ordinal)
		&& (NumberAttributes.Contains(ShortName(attribute)) || OtherAttributes.Contains(ShortName(attribute)))
		&& (type.ContainingNamespace.IsGlobalNamespace || Text(type).StartsWith(Library, StringComparison.Ordinal));

	private static string ShortName(AttributeData attribute)
	{
		var name = attribute.AttributeClass!.Name;
		const string suffix = "Attribute";
		return name.EndsWith(suffix, StringComparison.Ordinal) ? name.Substring(0, name.Length - suffix.Length) : name;
	}

	internal static bool HasAttribute(ISymbol symbol, string name) =>
		symbol.GetAttributes().Any(attribute => attribute.AttributeClass?.Name == name);

	/// <summary>
	/// Another assembly only has the attribute. Its comments are in its own list, if it has one.
	/// </summary>
	private string? DescriptionOf(ISymbol symbol) =>
		TextOf(symbol, "DescriptionAttribute") ?? DocComment.Of(symbol, _Compilation, _Cancellation);

	internal static string? TextOf(ISymbol symbol, string attributeName) =>
		symbol.GetAttributes().FirstOrDefault(attribute => attribute.AttributeClass?.Name == attributeName)
			?.ConstructorArguments.FirstOrDefault().Value as string;

	private static bool Implements(INamedTypeSymbol type, string interfaceName) =>
		type.AllInterfaces.Any(candidate => Text(candidate) == interfaceName);

	/// <summary>Whether the generated code can use it.</summary>
	private bool IsVisible(ISymbol symbol) => _Compilation.IsSymbolAccessibleWithin(symbol, _Compilation.Assembly);

	/// <summary>Whether its own assembly can use it.</summary>
	private static bool IsAccessible(ISymbol symbol) =>
		symbol.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal;

	private static readonly SymbolDisplayFormat FullName =
		SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

	private static string Text(ITypeSymbol type) => type.ToDisplayString(FullName);

	internal static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);

	/// <summary>As the profile format does it: <c>MouseDelta</c> to <c>mouseDelta</c> and <c>FOVScale</c> to <c>fovScale</c>.</summary>
	internal static string CamelCase(string name)
	{
		var letters = name.ToCharArray();
		for (var index = 0; index < letters.Length && char.IsUpper(letters[index]); index++)
		{
			if (index > 0 && index + 1 < letters.Length && !char.IsUpper(letters[index + 1]))
			{
				break;
			}

			letters[index] = char.ToLowerInvariant(letters[index]);
		}

		return new(letters);
	}
}
