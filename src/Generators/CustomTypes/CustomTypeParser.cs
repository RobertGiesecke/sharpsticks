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
internal sealed partial class CustomTypeParser
{
	private const string Library = "global::SharpSticks.InputAbstractions.";
	private const string AxisModifier = Library + "IAxisModifier";
	private const string MacroAction = Library + "IMacroAction";
	private const string ButtonTarget = Library + "ButtonTarget";
	private const string ValueTarget = Library + "OutputTarget<T>";
	private const string ConnectionBase = Library + "Connection<TClient>";

	/// <summary>These also say what they are, and there is at most one on a property.</summary>
	private static readonly ImmutableHashSet<string> NumberAttributes =
		ImmutableHashSet.Create("Ratio", "AxisPosition", "Exponent", "Factor", "MouseCounts", "PerSecond", "Duration");

	private static readonly ImmutableHashSet<string> OtherAttributes =
		ImmutableHashSet.Create("InputDevice", "OutputDevice", "ButtonNumber", "LayerName", "ProcessName", "AxisInput", "Secret", "InRange", "ChooseFrom");

	/// <summary>What only means something inside a profile. A connection belongs to the PC.</summary>
	private static readonly ImmutableHashSet<string> OfProfiles = ImmutableHashSet.Create("inputDevice", "outputDevice", "buttonNumber", "layer",
		"modifier", "macroAction", "axisSource", "buttonSource", "buttonTarget", "connection", SharedSettingsTypes.Category);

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
		["OutputHatBinding"] = ("buttonTarget", ["outputHat"]),
		["KeyTarget"] = ("buttonTarget", ["key"]),
		["MouseButtonTarget"] = ("buttonTarget", ["mouseButton"]),
		["ScrollTarget"] = ("buttonTarget", ["scroll"]),
	};

	private readonly INamedTypeSymbol _Type;
	private readonly Compilation _Compilation;
	private readonly CancellationToken _Cancellation;
	private readonly List<Problem> _Problems = [];

	/// <summary>A constructor with code can change every default.</summary>
	private readonly bool _HasConstructorCode;

	/// <summary>The constructor of a struct that <c>new()</c> calls. Null if it has none of its own, and then a new one is all zeros.</summary>
	private readonly IMethodSymbol? _StructConstructor;

	private bool _IsMacroAction;
	private bool _IsOutput;
	private bool _IsAxisSource;
	private bool _IsValueSource;
	private bool _IsButtonSource;
	private bool _IsConnection;
	private bool _IsShared;

	/// <summary>The type of the values of an output, if it isn't just on or off.</summary>
	private ITypeSymbol? _ShownType;

	private PreviewModel? _Preview;

	/// <summary>It is about the parts of a value, and none of them has parts again.</summary>
	private bool _IsParts;

	/// <summary>Where problems of a type from another assembly are shown. Null if it is from this one.</summary>
	private readonly SourceLocation? _Elsewhere;

	private bool IsFromElsewhere => !SymbolEqualityComparer.Default.Equals(_Type.ContainingAssembly, _Compilation.Assembly);

	private CustomTypeParser(INamedTypeSymbol type, Compilation compilation, SourceLocation? elsewhere, CancellationToken cancellation)
	{
		_Elsewhere = elsewhere;
		_Type = type;
		_Compilation = compilation;
		_Cancellation = cancellation;
		_StructConstructor = type.IsValueType ? type.InstanceConstructors.FirstOrDefault(static constructor => constructor is { Parameters.IsEmpty: true, IsImplicitlyDeclared: false }) : null;
		_HasConstructorCode = _StructConstructor is { DeclaringSyntaxReferences.IsEmpty: true }
			|| BaseTypes(type).SelectMany(static part => part.InstanceConstructors).Where(static constructor => constructor.Parameters.IsEmpty)
				.SelectMany(static constructor => constructor.DeclaringSyntaxReferences)
				.Any(reference => reference.GetSyntax(cancellation) is ConstructorDeclarationSyntax constructor && HasCode(constructor));

		bool HasCode(ConstructorDeclarationSyntax constructor) =>
			constructor.ExpressionBody is not null || constructor.Body is { Statements.Count: > 0 }
			// The one that a positional struct has takes what is given to it. Any other one can do everything.
			|| constructor.Initializer is { ArgumentList.Arguments.Count: > 0 } or { RawKind: (int)SyntaxKind.ThisConstructorInitializer } && PrimaryOf(constructor) is null;
	}

	/// <summary>The constructor in the first line of a struct, if this one only calls that.</summary>
	private IMethodSymbol? PrimaryOf(ConstructorDeclarationSyntax constructor) =>
		_Type.IsValueType && constructor.Initializer is { } initializer && _Compilation.ContainsSyntaxTree(initializer.SyntaxTree)
		&& _Compilation.GetSemanticModel(initializer.SyntaxTree).GetSymbolInfo(initializer, _Cancellation).Symbol is IMethodSymbol target
		&& target.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax(_Cancellation) is TypeDeclarationSyntax) ? target : null;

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
		var shown = category == "valueOutput" ? Shown(_ShownType!) : null;
		if (category is not (null or "valueOutput") && HasAttribute(_Type, "FollowsAxisAttribute"))
		{
			Add(CustomTypeDiagnostics.InvalidFollowing, _Type, _Type.Name, "only an output with values can have it");
		}

		CheckPreview(settings);
		var grid = category is null ? null : Grid(settings);
		var entries = category is null ? null : Entries(settings);
		var testValue = category is null ? null : TestValue();
		var files = Files(category);
		var profileSwitch = Switch(category);
		return new()
		{
			TypeName = Text(_Type),
			AssemblyName = _Type.ContainingAssembly.Name,
			Name = name,
			Category = category ?? string.Empty,
			Output = category != "source" ? null : _IsAxisSource ? "axis" : _IsValueSource ? "value" : "button",
			IsCentered = _IsAxisSource && !Implements(_Type, Library + "IUncenteredComputedAxisSource"),
			ChoosesOnly = category == "source" && HasAttribute(_Type, "ChoosesOnlyAttribute"),
			ChoosesOnlyReason = category == "source" && TextOf(_Type, "ChoosesOnlyAttribute")?.Trim() is { Length: > 0 } reason ? reason : null,
			Label = TextOf(_Type, "DisplayNameAttribute"),
			Description = DescriptionOf(_Type),
			Location = LocationOf(_Type),
			Settings = new(settings),
			Shown = shown,
			Preview = _Preview,
			Grid = grid,
			EntriesProperty = entries,
			EntriesMethod = category is null ? null : EntriesFor(settings),
			TestValue = testValue,
			Switch = profileSwitch,
			Files = new(files),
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
		_IsConnection = IsConnection(_Type);
		_IsImporter = Implements(_Type, Library + "IProfileImporter");
		_IsCompanion = Implements(_Type, Library + "IProfileCompanion");
		_IsShared = SharedSettingsTypes.SelfOf(_Type) is { } self && SymbolEqualityComparer.Default.Equals(self, _Type);
		_ShownType = BaseTypes(_Type).FirstOrDefault(static part => Text(part.OriginalDefinition) == ValueTarget)?.TypeArguments[0];

		_IsAxisSource = Implements(_Type, Library + "IComputedAxisSource");
		_IsValueSource = Implements(_Type, Library + "IComputedValueSource");
		_IsButtonSource = Implements(_Type, Library + "IComputedButtonSource");

		// Of all sources outside the library, the runtime only takes computed ones, also for data from outside.
		if (!_IsAxisSource && Implements(_Type, Library + "IAxisSource"))
		{
			Add(CustomTypeDiagnostics.NotSupportedYet, _Type, _Type.Name, "IAxisSource",
				"implement IComputedAxisSource, which is also for data from outside, or remove [DeriveConfig]");
		}
		else if (!_IsButtonSource && Implements(_Type, Library + "IButtonSource"))
		{
			Add(CustomTypeDiagnostics.NotSupportedYet, _Type, _Type.Name, "IButtonSource",
				"implement IComputedButtonSource, which is also for data from outside, or remove [DeriveConfig]");
		}
		else if (new[] { isModifier, _IsMacroAction, _IsOutput, _ShownType is not null, _IsAxisSource, _IsValueSource, _IsButtonSource, _IsConnection, _IsImporter, _IsCompanion, _IsShared }.Count(static implements => implements) != 1)
		{
			Add(CustomTypeDiagnostics.NotSupported, _Type, _Type.Name);
		}

		return _Problems.Count > before ? null : isModifier ? "modifier" : _IsMacroAction ? "macroAction" : _IsOutput ? "output" : _ShownType is not null ? "valueOutput" : _IsConnection ? "connection" : _IsImporter ? "importer" : _IsCompanion ? "companion" : _IsShared ? SharedSettingsTypes.Category : "source";
	}

	private static bool IsConnection(INamedTypeSymbol type) => BaseTypes(type).Any(static part => Text(part.OriginalDefinition) == ConnectionBase);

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
			if (property.GetAttributes().FirstOrDefault(static data => data.AttributeClass?.Name == "PreviewAttribute") is { } preview)
			{
				TakePreview(property, preview);
				continue;
			}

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
			if (setting.OffersEach && WhyNotEach(setting, result) is { } problem)
			{
				Add(CustomTypeDiagnostics.InvalidEntries, property, "OfferEachValue", property.Name, problem);
			}

			if (setting.ShownWithoutRule && WhyNotRest(setting, property, result) is { } reason)
			{
				Add(CustomTypeDiagnostics.InvalidRest, property, property.Name, reason);
			}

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

	/// <summary>Why this value can't go from one end of an axis to the other. Null if it can.</summary>
	private static string? WhyNotAlong(SettingModel value) =>
		value.List || value.Nullable ? "a list, or a value that can be null, has nothing between two of them"
		: value.Value == "bool" ? "there is nothing between on and off"
		: (value.FromNumber is null && value.Value != "integer") || value.Value == "parts" ? "only numbers and enums can go from one value to another"
		: null;

	/// <summary>Why the value of this setting can't be what the output shows without a rule. Null if it can.</summary>
	private string? WhyNotRest(SettingModel setting, IPropertySymbol property, IEnumerable<SettingModel> others) =>
		_ShownType is null ? "only an output with values has rules"
		: !SymbolEqualityComparer.Default.Equals(property.Type, _ShownType) ? $"it has to be a '{_ShownType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}', like what the rules show"
		: others.FirstOrDefault(static other => other.ShownWithoutRule) is { } other ? $"'{other.PropertyName}' has it already"
		: setting is { Required: false, DefaultJson: null } ? "the editor can't read its default. Write it out, such as '= new() { … };' with fixed values, or make it required"
		: null;

	/// <summary>The value that a setting made of parts has in the code.</summary>
	/// <param name="written">What is behind the property. Null for nothing.</param>
	/// <returns>Null if it isn't made of fixed values.</returns>
	private string? WrittenParts(ExpressionSyntax? written, INamedTypeSymbol type, SettingModel described, int depth = 0)
	{
		if (written is not null && !_Compilation.ContainsSyntaxTree(written.SyntaxTree))
		{
			return null;
		}

		var types = described.Parts.ToDictionary(static part => part.PropertyName, part => type.GetMembers(part.PropertyName).OfType<IPropertySymbol>().First().Type);
		var values = new Dictionary<string, string?>();
		switch (written)
		{
			case null or DefaultExpressionSyntax or LiteralExpressionSyntax { RawKind: (int)SyntaxKind.DefaultLiteralExpression }:
				Start(isConstructed: false);
				break;
			case BaseObjectCreationExpressionSyntax creation when Model(creation).GetSymbolInfo(creation, _Cancellation).Symbol is IMethodSymbol constructor:
				Start(type.InstanceConstructors.Any(static one => one is { Parameters.IsEmpty: true, IsImplicitlyDeclared: false }));
				if (!constructor.Parameters.IsEmpty)
				{
					// Only the one in the first line of a record is known to set what its parameters are called.
					if (!constructor.DeclaringSyntaxReferences.Any(reference => reference.GetSyntax(_Cancellation) is TypeDeclarationSyntax))
					{
						return null;
					}

					foreach (var parameter in constructor.Parameters)
					{
						Take(parameter.Name, ArgumentFor(parameter, creation.ArgumentList?.Arguments ?? default) is { } argument ? Constant(argument) : parameter.HasExplicitDefaultValue ? new(parameter.ExplicitDefaultValue) : default);
					}
				}

				foreach (var expression in creation.Initializer?.Expressions ?? default)
				{
					if (expression is not AssignmentExpressionSyntax { Left: IdentifierNameSyntax name, Right: var right })
					{
						return null;
					}

					Take(name.Identifier.ValueText, Constant(right));
				}

				break;
			// Such as Color.Off, which is written somewhere else.
			case var _ when depth < 3 && Model(written).GetSymbolInfo(written, _Cancellation).Symbol is { IsStatic: true } named:
				return named.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_Cancellation) switch
				{
					PropertyDeclarationSyntax { Initializer.Value: { } value } => WrittenParts(value, type, described, depth + 1),
					PropertyDeclarationSyntax { ExpressionBody.Expression: { } value } => WrittenParts(value, type, described, depth + 1),
					VariableDeclaratorSyntax { Initializer.Value: { } value } => WrittenParts(value, type, described, depth + 1),
					_ => null,
				};
			default:
				return null;
		}

		return values.Values.Contains(null) ? null : $"{{{string.Join(",", described.Parts.Select(part => $"{JsonText(part.Name)}:{values[part.PropertyName]}"))}}}";

		SemanticModel Model(SyntaxNode node) => _Compilation.GetSemanticModel(node.SyntaxTree);
		Optional<object?> Constant(ExpressionSyntax expression) => Model(expression).GetConstantValue(expression, _Cancellation);

		void Start(bool isConstructed)
		{
			foreach (var part in described.Parts)
			{
				values[part.PropertyName] = isConstructed ? part.DefaultJson : ZeroJson(part, types[part.PropertyName]);
			}
		}

		void Take(string name, Optional<object?> constant)
		{
			if (described.Parts.FirstOrDefault(part => part.PropertyName == name) is { } part)
			{
				values[name] = constant is { HasValue: true, Value: { } value } ? ConstantJson(value, types[name], part) : null;
			}
		}
	}

	private static ExpressionSyntax? ArgumentFor(IParameterSymbol parameter, SeparatedSyntaxList<ArgumentSyntax> arguments) =>
		(arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == parameter.Name)
		 ?? (parameter.Ordinal < arguments.Count && arguments[parameter.Ordinal].NameColon is null ? arguments[parameter.Ordinal] : null))?.Expression;

	private static string? ZeroJson(SettingModel setting, ITypeSymbol type) => setting.Value switch
	{
		"bool" => "false",
		"enum" => OptionJson(type, 0),
		_ => "0",
	};

	private void TakePreview(IPropertySymbol property, AttributeData attribute)
	{
		var isColor = attribute.ConstructorArguments.FirstOrDefault().Value is 1;
		var isDrawing = Text(property.Type) == "global::System.Drawing.Color";
		var problem = property.Type.SpecialType != SpecialType.System_String && !(isColor && isDrawing) ? isColor ? "it has to be a string or a System.Drawing.Color" : "it has to be a string"
			: property.SetMethod is not null ? "it says how the settings look, so it can't have a setter"
			: property.GetMethod is null || !IsAccessible(property) || !IsVisible(property) ? "the generated code can't read it"
			: _Preview is not null ? $"'{_Preview.PropertyName}' is the preview already"
			: null;
		if (problem is not null)
		{
			Add(CustomTypeDiagnostics.InvalidPreview, property, property.Name, problem);
			return;
		}

		_Preview = new(property.Name, isColor, isDrawing);
	}

	private void CheckPreview(ImmutableArray<SettingModel> settings)
	{
		if (_Preview is null || !settings.IsEmpty)
		{
			return;
		}

		var property = BaseTypes(_Type).SelectMany(part => part.GetMembers(_Preview.PropertyName)).First();
		Add(CustomTypeDiagnostics.InvalidPreview, property, property.Name, "there are no settings to show");
		_Preview = null;
	}

	/// <summary>What [ChoiceGrid] on the type says. Null without it, and if it is wrong.</summary>
	private GridModel? Grid(ImmutableArray<SettingModel> settings)
	{
		if (_Type.GetAttributes().FirstOrDefault(static data => data.AttributeClass is { Name: "ChoiceGridAttribute" } type && Text(type).StartsWith(Library, StringComparison.Ordinal)) is not { } attribute)
		{
			return null;
		}

		var (across, down) = (Names("Across"), Names("Down"));
		var show = attribute.NamedArguments.FirstOrDefault(static argument => argument.Key == "Show").Value.Value as string;
		if (Problem() is { } problem)
		{
			var place = attribute.ApplicationSyntaxReference is { } reference && !IsFromElsewhere
				? new SourceLocation(reference.SyntaxTree.FilePath, reference.Span, reference.SyntaxTree.GetLineSpan(reference.Span).Span)
				: LocationOf(_Type);
			_Problems.Add(new(CustomTypeDiagnostics.InvalidGrid.Id, place, new([_Type.Name, problem])));
			return null;
		}

		return new(new([..across.Select(name => Find(name)!.Name)]), new([..down.Select(name => Find(name)!.Name)]), show is not null);

		ImmutableArray<string> Names(string name) => attribute.NamedArguments.FirstOrDefault(argument => argument.Key == name).Value is { Kind: TypedConstantKind.Array, IsNull: false } list
			? [..list.Values.Select(static value => value.Value as string ?? string.Empty)]
			: [];

		SettingModel? Find(string name) => settings.FirstOrDefault(setting => setting.PropertyName == name);

		string? Problem()
		{
			var used = new HashSet<string>(StringComparer.Ordinal);
			foreach (var name in across.Concat(down))
			{
				if (Find(name) is not { } setting)
				{
					return $"it has no setting '{name}'";
				}

				if (!used.Add(name))
				{
					return $"'{name}' is in it twice";
				}

				if (setting.List || setting.Nullable || setting.FromNumber is null)
				{
					return $"'{name}' has to be an enum, a bool or a number, and can't be null or a list";
				}

				if (CountOf(setting) is null)
				{
					return $"'{name}' needs a range or a set, so add [InRange] or [ChooseFrom]";
				}
			}

			if (used.Count == 0)
			{
				return "it needs a property in Across or Down";
			}

			if (show is not null && _Preview?.PropertyName != show)
			{
				return $"'{show}' has no [Preview]";
			}

			// A text has to fit into its tile. How many a set has is only known when the program runs.
			const int mostAcross = 8;
			const int mostDown = 11;
			return show is not null && _Preview!.IsColor ? null
				: Count(across) > mostAcross ? $"it has text on its tiles, so there can be at most {mostAcross} from left to right, and not {Count(across)}"
				: Count(down) > mostDown ? $"it has text on its tiles, so there can be at most {mostDown} from top to bottom, and not {Count(down)}"
				: null;
		}

		double Count(ImmutableArray<string> names) => names.Aggregate(1.0, (count, name) => count * Math.Max(1.0, CountOf(Find(name)!) ?? 1.0));
	}

	/// <summary>How many values can be chosen. 0 if only the running program knows, and null if there is neither a range nor a set.</summary>
	private static double? CountOf(SettingModel setting) => setting switch
	{
		{ Value: "enum" } => setting.Options.Items.Length,
		{ Value: "bool" } => 2,
		{ Choices: not null } => 0,
		{ Ranged: false, Value: "number" or "integer" } => null,
		{ Min: { } min, Max: { } max } => setting.Step is { } step ? Math.Floor((max - min) / step) + 1 : setting.Integer ? max - min + 1 : 1001,
		_ => null,
	};

	/// <summary>The property with [OfferedEntries]. Also checks that only one thing says what is offered.</summary>
	private string? Entries(ImmutableArray<SettingModel> settings)
	{
		const string list = "OfferedEntries";
		string? found = null;
		foreach (var property in BaseTypes(_Type).SelectMany(static part => part.GetMembers()).OfType<IPropertySymbol>().Where(static property => HasAttribute(property, list + "Attribute")))
		{
			var problem = !property.IsStatic ? "it has to be static, because there are no settings yet when it is read"
				: property.GetMethod is null || !IsAccessible(property) || !IsVisible(property) ? "the generated code can't read it"
				: !IsListOfEntries(property.Type) ? $"it has to be a list of OfferedEntry<{_Type.Name}>"
				: found is not null ? $"'{found}' has the entries already"
				: settings.FirstOrDefault(static setting => setting.OffersEach) is { } each ? $"[OfferEachValue] on '{each.PropertyName}' already says what is offered"
				: null;
			if (problem is not null)
			{
				Add(CustomTypeDiagnostics.InvalidEntries, property, list, property.Name, problem);
				continue;
			}

			found = property.Name;
		}

		return found;
	}

	/// <summary>The method with [OfferedFor].</summary>
	private string? EntriesFor(ImmutableArray<SettingModel> settings)
	{
		const string name = "OfferedFor";
		string? found = null;
		foreach (var method in BaseTypes(_Type).SelectMany(static part => part.GetMembers()).OfType<IMethodSymbol>().Where(static method => HasAttribute(method, name + "Attribute")))
		{
			var problem = !method.IsStatic ? "it has to be static, because there are no settings yet when it is asked"
				: method.IsGenericMethod || !IsAccessible(method) || !IsVisible(method) ? "the generated code can't call it"
				: method.Parameters is not [{ RefKind: RefKind.None, Type: { Name: "DeviceDescription" } }] ? "it has to take one DeviceDescription"
				: !IsListOfEntries(method.ReturnType) ? $"it has to return a list of OfferedEntry<{_Type.Name}>"
				: found is not null ? $"'{found}' has the entries already"
				: settings.Count(static setting => setting is { Value: "inputDevice", Required: true, List: false }) != 1 ? "the type needs exactly one required setting with [InputDevice]"
				: null;
			if (problem is not null)
			{
				Add(CustomTypeDiagnostics.InvalidEntries, method, name, method.Name, problem);
				continue;
			}

			found = method.Name;
		}

		return found;
	}

	/// <summary>The property with [TestValue], of the output or of the value it shows.</summary>
	private string? TestValue()
	{
		IPropertySymbol? found = null;
		var ofValue = _ShownType is INamedTypeSymbol { TypeKind: TypeKind.Struct } value ? value.GetMembers() : [];
		foreach (var property in BaseTypes(_Type).SelectMany(static part => part.GetMembers()).Concat(ofValue).OfType<IPropertySymbol>().Where(static property => HasAttribute(property, "TestValueAttribute")))
		{
			var problem = _ShownType is null ? "only an output with values, so one that derives from OutputTarget<T>, has something to show"
				: !property.IsStatic ? "it has to be static, because there is no value yet when it is read"
				: property.GetMethod is null || !IsAccessible(property) || !IsVisible(property) ? "the generated code can't read it"
				: !SymbolEqualityComparer.Default.Equals(property.Type, _ShownType) ? $"'{_Type.Name}' shows a '{_ShownType.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}', so it has to be one too"
				: found is not null ? $"'{found.Name}' is the test value already"
				: null;
			if (problem is not null)
			{
				Add(CustomTypeDiagnostics.InvalidTestValue, property, property.Name, problem);
				continue;
			}

			found = property;
		}

		return found is null ? null : $"{Text(found.ContainingType)}.@{found.Name}";
	}

	private bool IsListOfEntries(ITypeSymbol type) => type.AllInterfaces.Concat(type is INamedTypeSymbol own ? [own] : []).Any(part =>
		part is { OriginalDefinition.SpecialType: SpecialType.System_Collections_Generic_IEnumerable_T, TypeArguments: [INamedTypeSymbol { Name: "OfferedEntry", TypeArguments: [var settings] }] }
		&& SymbolEqualityComparer.Default.Equals(settings, _Type));

	/// <summary>What is wrong with [OfferEachValue] on a setting. Null if nothing.</summary>
	/// <param name="others">The settings before it.</param>
	private string? WhyNotEach(SettingModel setting, IEnumerable<SettingModel> others) =>
		_IsParts ? "it is a part of a value, and only a setting of the type itself can have it"
		: setting is not { Value: "enum", List: false } ? "it has to be an enum"
		: others.FirstOrDefault(static other => other.OffersEach) is { } other ? $"'{other.PropertyName}' has it already"
		: null;

	/// <summary>What an output shows, described like a setting.</summary>
	private SettingModel? Shown(ITypeSymbol type)
	{
		var problems = _Problems.Count;
		string? problem = null;
		if (type.SpecialType == SpecialType.System_Boolean)
		{
			problem = "it is only on or off, and a ButtonTarget is for that";
		}
		else if (Describe(null, type, null) is not { } described || described.Value is not ("enum" or "parts" or "number" or "integer"))
		{
			problem = $"'{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' has to be an enum, a number, or a struct whose properties are enums, bools and numbers";
		}
		else
		{
			const string name = "value";
			var follows = HasAttribute(_Type, "FollowsAxisAttribute");
			if (follows && described.Value == "parts")
			{
				Add(CustomTypeDiagnostics.InvalidFollowing, _Type, _Type.Name, $"what it shows has parts, so put it on those of '{type.Name}' that can go along");
			}

			return described with
			{
				Name = name, PropertyName = "Value", TypeName = Text(type), ValueTypeName = Text(type), Required = true, Write = WriteOf(described, null, type), FollowsAxis = follows,
			};
		}

		if (_Problems.Count == problems)
		{
			Add(CustomTypeDiagnostics.InvalidValue, _Type, _Type.Name, problem);
		}

		return null;
	}

	/// <summary>One that is made of parts is written with the description of its setting.</summary>
	/// <param name="described">What is known about the value.</param>
	/// <param name="name">The setting. Null for what an output shows.</param>
	/// <param name="type">The type of the value.</param>
	private static string WriteOf(SettingModel described, string? name, ITypeSymbol type) => described.Value == "parts"
		? $"writer.{(name is null ? "ShownParts(" : $"Parts({Literal(name).Replace("{", "{{").Replace("}", "}}")}, ")}{{0}}, {CodeNames.PartsMethod(Text(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated)))}_Write)"
		: described.Write;

	/// <summary>A small struct whose properties are the parts of one value. Null for any other type.</summary>
	private SettingModel? Parts(INamedTypeSymbol type, IPropertySymbol? property)
	{
		if (_IsParts || type is not { TypeKind: TypeKind.Struct, IsGenericType: false, IsTupleType: false, IsRefLikeType: false } || !IsVisible(type))
		{
			return null;
		}

		var parser = new CustomTypeParser(type, _Compilation, _Elsewhere ?? (property is null ? SourceLocation.Of(_Type) : SourceLocation.Of(property)), _Cancellation) { _IsParts = true };
		var parts = parser.Settings();
		if (parts.IsEmpty && parser._Problems.Count == 0)
		{
			return null;
		}

		parser.CheckPreview(parts);
		var grid = parser.Grid(parts);
		_Problems.AddRange(parser._Problems);
		foreach (var part in parts)
		{
			if (part.List || part.Nullable || part.Value is not ("enum" or "bool" or "number" or "integer") && !NumberAttributes.Any(name => CamelCase(name) == part.Value))
			{
				Add(CustomTypeDiagnostics.UnsupportedSetting, (ISymbol?)property ?? _Type, $"{type.Name}.{part.PropertyName}", "the parts of a value can only be enums, bools and numbers");
			}
		}

		var method = CodeNames.PartsMethod(Text(type));
		return Create("parts", $"{method}_Read({{0}}.Parts())", string.Empty) with { Parts = new(parts), Preview = parser._Preview, Grid = grid };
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

		if (_IsConnection && OfProfiles.Contains(described.Value))
		{
			Add(CustomTypeDiagnostics.UnsupportedSetting, property, property.Name, "a connection is set up for the PC, so it can't have anything of a profile");
			return null;
		}

		if (WhyNotInPlace(described) is { } noPlace)
		{
			Add(CustomTypeDiagnostics.UnsupportedSetting, property, property.Name, noPlace);
			return null;
		}

		if (described.Value == SharedSettingsTypes.Category && (_IsParts || list || !nullable || property.IsRequired))
		{
			Add(CustomTypeDiagnostics.UnsupportedSetting, property, property.Name, _IsParts ? "a part of a value can't have shared settings of its own"
				: $"it has to be '{type.Name}?', because null means that nobody has chosen any here");
			return null;
		}

		if (list && described.Value == "connection")
		{
			Add(CustomTypeDiagnostics.UnsupportedSetting, property, property.Name, "it can only be one connection, and not a list");
			return null;
		}

		if (_IsMacroAction && described.Value == "modifier")
		{
			Add(CustomTypeDiagnostics.UnsupportedSetting, property, property.Name, "a macro step can't run a modifier");
			return null;
		}

		if ((_IsAxisSource || _IsValueSource || _IsButtonSource) && described.Value == "macroAction")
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
			Name = StoredName(property, described.Value, type),
			TypeName = Text(property.Type),
			ValueTypeName = Text(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated)),
			Write = WriteOf(described, customName ?? CamelCase(property.Name), type),
			Required = property.IsRequired,
			Nullable = nullable,
			HasValue = nullable && property.Type.IsValueType,
			List = list,
			Advanced = HasAttribute(property, "AdvancedSettingAttribute"),
			OffersEach = HasAttribute(property, "OfferEachValueAttribute"),
			Vendor = property.GetAttributes().FirstOrDefault(static data => data.AttributeClass?.Name == "InputDeviceAttribute")
				?.NamedArguments.FirstOrDefault(static argument => argument.Key == "Vendor").Value.Value is int and > 0 and var vendor ? vendor : null,
			Products = property.GetAttributes().FirstOrDefault(static data => data.AttributeClass?.Name == "InputDeviceAttribute")
				?.NamedArguments.FirstOrDefault(static argument => argument.Key == "Products").Value is { Kind: TypedConstantKind.Array, Values: { IsDefaultOrEmpty: false } products }
				? string.Join(", ", products.Select(static product => Convert.ToString(product.Value, CultureInfo.InvariantCulture))) : null,
			DefaultJson = property.IsRequired ? null : DefaultOf(property, type, described, nullable, list),
			Label = TextOf(property, "DisplayNameAttribute"),
			Description = DescriptionOf(property),
			ShownWithoutRule = HasAttribute(property, "ShownWithoutRuleAttribute"),
			FollowsAxis = HasAttribute(property, "FollowsAxisAttribute"),
		};
		if (_IsShared && SharedSettingsTypes.WhyNotIn(setting) is { } whyNot)
		{
			Add(CustomTypeDiagnostics.InvalidShared, property, property.Name, whyNot);
			return null;
		}

		if (property.GetAttributes().FirstOrDefault(static data => data.AttributeClass?.Name == "InPlaceOfAttribute") is { } inPlaceOf)
		{
			if (SharedSettingsTypes.WhyNot(_Type, property, inPlaceOf, out var settings, out var value) is { } problem)
			{
				Add(CustomTypeDiagnostics.InvalidInPlaceOf, property, property.Name, problem);
				return null;
			}

			setting = setting with
			{
				SettingsFrom = StoredName(settings!, SharedSettingsTypes.Category, settings!.Type), InPlaceOf = StoredName(value!, described.Value, value!.Type),
			};
		}

		if (setting.FollowsAxis && (_IsParts ? WhyNotAlong(setting) : "only a part of what an output shows can have it") is { } reason)
		{
			Add(CustomTypeDiagnostics.InvalidFollowing, property, property.Name, reason);
		}

		if (setting is { Products: not null, Vendor: null })
		{
			Add(CustomTypeDiagnostics.NoVendor, property, property.Name);
		}

		if (setting is { ShownWithoutRule: true, Value: "parts", Required: false, Nullable: false, List: false } && !_HasConstructorCode
		    && property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_Cancellation) is PropertyDeclarationSyntax { Initializer: var written })
		{
			setting = setting with { DefaultJson = WrittenParts(written?.Value, (INamedTypeSymbol)type, described) };
		}

		CheckDefault(property, setting);
		if (setting is { Advanced: true, Required: true })
		{
			Add(CustomTypeDiagnostics.AdvancedRequired, property, property.Name);
		}

		return (setting, attribute?.AttributeClass?.Name == "ButtonNumberAttribute"
			? attribute.ConstructorArguments.FirstOrDefault().Value as string ?? string.Empty
			: null);
	}

	/// <summary>What profiles call it: a time has its unit in the name, and a plain number that is a time has it in C# already.</summary>
	private static string StoredName(IPropertySymbol property, string value, ITypeSymbol type) =>
		property.GetAttributes().FirstOrDefault(static data => data.AttributeClass?.Name == "ConfigNameAttribute")?.ConstructorArguments.FirstOrDefault().Value as string
		?? CamelCase(property.Name) + (value == "duration" && type.SpecialType != SpecialType.System_Double ? "Ms" : "");

	private static bool LooksLikeDevice(string name, ITypeSymbol type) => type.SpecialType switch
	{
		SpecialType.System_Int32 or SpecialType.System_UInt32 => name.EndsWith("DeviceId", StringComparison.Ordinal),
		SpecialType.System_String => name.EndsWith("DeviceName", StringComparison.Ordinal),
		_ => false,
	};

	/// <summary>What the value is and how it is read and written. The names are filled in by the caller.</summary>
	/// <param name="property">Null for what an output shows. That has no attribute either.</param>
	/// <param name="type">Its type, without what makes it a list or nullable.</param>
	/// <param name="attribute">What says more about it.</param>
	private SettingModel? Describe(IPropertySymbol? property, ITypeSymbol type, AttributeData? attribute)
	{
		var meaning = attribute is null ? null : ShortName(attribute);
		var typeName = Text(type.WithNullableAnnotation(NullableAnnotation.NotAnnotated));
		switch (type.SpecialType)
		{
			case SpecialType.System_Double:
				return meaning is "InRange" or "ChooseFrom" ? Limited(Create("number", "{0}.Number()", "writer.Number({0})") with { FromNumber = "{0}" })
					: meaning is null || NumberAttributes.Contains(meaning)
					? Range(property, attribute, Create(meaning is null ? "number" : CamelCase(meaning), "{0}.Number()", "writer.Number({0})") with { FromNumber = "{0}", Holds = meaning == "Duration" ? "number" : null })
					: Wrong();
			case SpecialType.System_Int32:
				return meaning switch
				{
					null => Create("integer", "{0}.Integer()", "writer.Integer({0})") with { Integer = true },
					"InRange" or "ChooseFrom" => Limited(Create("integer", "{0}.Integer()", "writer.Integer({0})") with { Integer = true, Min = int.MinValue, Max = int.MaxValue, FromNumber = "(int){0}" }),
					"MouseCounts" => Range(property, attribute,
						Create("mouseCounts", "{0}.Integer()", "writer.Integer({0})") with { Integer = true, FromNumber = "(int){0}" }),
					"ButtonNumber" => Create("buttonNumber", "{0}.Integer()", "writer.Integer({0})") with { Integer = true, Min = 1 },
					"InputDevice" => Create("inputDevice", "{0}.InputDevice().DeviceId", "writer.InputDevice({0})") with { Holds = "number" },
					_ => Wrong(),
				};
			case SpecialType.System_UInt32:
				var unsigned = Create("integer", "{0}.UnsignedInteger()", "writer.UnsignedInteger({0})") with { Integer = true, Min = 0, Max = uint.MaxValue, FromNumber = "(uint){0}" };
				return meaning switch
				{
					null => unsigned,
					"InRange" or "ChooseFrom" => Limited(unsigned),
					"OutputDevice" => Create("outputDevice", "{0}.OutputDevice().DeviceId", "writer.OutputDevice({0})") with { Holds = "number" },
					_ => Wrong(),
				};
			case SpecialType.System_Byte:
				return Small("byte", byte.MinValue, byte.MaxValue);
			case SpecialType.System_UInt16:
				return Small("ushort", ushort.MinValue, ushort.MaxValue);
			case SpecialType.System_Int16:
				return Small("short", short.MinValue, short.MaxValue);
			case SpecialType.System_Boolean:
				return meaning is null ? Create("bool", "{0}.Boolean()", "writer.Boolean({0})") with { FromNumber = "{0} != 0" } : Wrong();
			case SpecialType.System_String:
				return meaning switch
				{
					null => Create("text", "{0}.Text()", "writer.Text({0})"),
					"LayerName" => Create("layer", "{0}.Text()", "writer.Layer({0})"),
					"ProcessName" => Create("process", "{0}.Text()", "writer.Text({0})"),
					"InputDevice" => Create("inputDevice", "{0}.InputDeviceName()", "writer.InputDeviceName({0})") with { Holds = "text" },
					"OutputDevice" => Create("outputDevice", "{0}.Text()", "writer.OutputDeviceId({0})") with { Holds = "text" },
					"Secret" when _IsConnection => Create("text", "{0}.Text()", "writer.Text({0})") with { Secret = true },
					"Secret" => SecretElsewhere(),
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
					? Range(property, attribute, Create("duration", "{0}.Duration()", "writer.Duration({0})") with { FromNumber = "global::System.TimeSpan.FromMilliseconds({0})" })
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

		if (property is not null && meaning is null && type is INamedTypeSymbol { TypeKind: TypeKind.Class } shared && IsConnection(shared))
		{
			if (shared.GetAttributes().FirstOrDefault(static data => data.AttributeClass?.Name == "DeriveConfigAttribute")?.ConstructorArguments.FirstOrDefault().Value is string { Length: > 0 } connection)
			{
				return Create("connection", $"{{0}}.Connection<{typeName}>()", "writer.Connection({0})") with { Connection = connection };
			}

			Add(CustomTypeDiagnostics.UnsupportedSetting, property, property.Name, $"'{shared.Name}' needs [DeriveConfig], so that it can be set up");
			return null;
		}

		if (property is not null && meaning is null && SharedSettingsTypes.SelfOf(type) is not null)
		{
			if (type.GetAttributes().FirstOrDefault(static data => data.AttributeClass?.Name == "DeriveConfigAttribute")?.ConstructorArguments.FirstOrDefault().Value is string { Length: > 0 } settings)
			{
				return Create(SharedSettingsTypes.Category, $"{{0}}.SharedSettings<{typeName}>()", "writer.SharedSettings({0})") with { SharedSettings = settings };
			}

			Add(CustomTypeDiagnostics.UnsupportedSetting, property, property.Name, $"'{type.Name}' needs [DeriveConfig], so that it can be set anywhere");
			return null;
		}

		var libraryName = typeName.StartsWith(Library, StringComparison.Ordinal) ? typeName.Substring(Library.Length) : typeName;
		if (!LibraryTypes.TryGetValue(libraryName, out var known))
		{
			return meaning is not null ? Wrong() : type is INamedTypeSymbol named ? Parts(named, property) : null;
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

		SettingModel? Small(string name, int min, int max)
		{
			var number = Create("integer", $"checked(({name}){{0}}.Integer())", "writer.Integer({0})") with { Integer = true, Min = min, Max = max, FromNumber = $"({name}){{0}}" };
			return meaning is null ? number : meaning is "InRange" or "ChooseFrom" ? Limited(number) : Wrong();
		}

		// Everything that isn't about a property has no attribute.
		SettingModel? Limited(SettingModel number) => meaning == "InRange" ? InRange(property!, attribute!, number) : ChooseFrom(property!, type, attribute!, number);

		SettingModel? SecretElsewhere()
		{
			Add(CustomTypeDiagnostics.SecretElsewhere, property!, property!.Name);
			return null;
		}

		SettingModel? Wrong()
		{
			Add(CustomTypeDiagnostics.WrongAttribute, property!, property!.Name, meaning!,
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
		var from = new StringBuilder("(int){0} switch {{ ");
		foreach (var (field, name) in options)
		{
			read.Append($"{Literal(name)} => {typeName}.@{field.Name}, ");
			write.Append($"{typeName}.@{field.Name} => {Literal(name)}, ");
			from.Append($"{Array.FindIndex(options, option => option.Name == name)} => {typeName}.@{field.Name}, ");
		}

		return Create("enum", $"({read}_ => throw {{0}}.UnknownOption() }}}})", $"{write}_ => null }}}})") with
		{
			Options = new([..options.Select(static option => option.Name)]),
			FromNumber = $"{from}_ => default({typeName}) }}}}",
			OptionNames = new([..options.Select(static option => option.Field.Name)]),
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

	private SettingModel Range(IPropertySymbol? property, AttributeData? attribute, SettingModel setting)
	{
		if (property is null)
		{
			return setting;
		}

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

	/// <param name="number">With the range of its type.</param>
	private SettingModel InRange(IPropertySymbol property, AttributeData attribute, SettingModel number)
	{
		var limits = attribute.ConstructorArguments.Select(static argument => argument.Value as double? ?? double.NaN).ToArray();
		var (min, max) = limits.Length == 2 ? (limits[0], limits[1]) : (double.NaN, double.NaN);
		var step = attribute.NamedArguments.FirstOrDefault(static argument => argument.Key == "Step").Value.Value is double value && !double.IsNaN(value) ? value : (double?)null;
		var problem = double.IsNaN(min) || double.IsNaN(max) || double.IsInfinity(min) || double.IsInfinity(max) ? "needs two numbers"
			: min >= max ? "is upside down: the first number has to be below the second one"
			: min < number.Min || max > number.Max ? $"goes beyond what the type '{property.Type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}' can have"
			: number.Integer && (min != Math.Floor(min) || max != Math.Floor(max) || step is { } whole && whole != Math.Floor(whole)) ? "can only have whole numbers, like its type"
			: step <= 0 ? "has a Step that is not above 0"
			: null;
		if (problem is not null)
		{
			Add(CustomTypeDiagnostics.InvalidRange, property, property.Name, problem);
			return number;
		}

		return number with { Min = min, Max = max, Step = step, Ranged = true };
	}

	private SettingModel? ChooseFrom(IPropertySymbol property, ITypeSymbol type, AttributeData attribute, SettingModel number)
	{
		var name = attribute.ConstructorArguments.FirstOrDefault().Value as string ?? string.Empty;
		var source = BaseTypes(_Type).SelectMany(part => part.GetMembers(name)).OfType<IPropertySymbol>().FirstOrDefault();
		var isSpan = source?.Type is INamedTypeSymbol { Name: "ReadOnlySpan" or "Span", TypeArguments.Length: 1 };
		var entry = source?.Type switch
		{
			null => null,
			IArrayTypeSymbol { Rank: 1 } array => array.ElementType,
			INamedTypeSymbol named when isSpan => named.TypeArguments[0],
			var list => list.AllInterfaces.Concat(list is INamedTypeSymbol own ? [own] : [])
				.FirstOrDefault(static part => part.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T)?.TypeArguments[0],
		};
		var problem = source is null ? $"there is no property '{name}'"
			: !source.IsStatic ? $"'{name}' has to be static, because there are no settings yet when it is read"
			: source.GetMethod is null || !IsAccessible(source) || !IsVisible(source) ? $"the generated code can't read '{name}'"
			: !SymbolEqualityComparer.Default.Equals(entry, type) ? $"'{name}' has to be a list of '{type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat)}'"
			: null;
		if (problem is not null)
		{
			Add(CustomTypeDiagnostics.WrongAttribute, property, property.Name, "ChooseFrom", problem);
			return null;
		}

		var call = $"{(isSpan ? "OfSpan" : "OfList")}<{Text(type)}>({Text(source!.ContainingType)}.@{name})";
		return number with { Choices = $"global::SharpSticks.Profiles.CustomChoices.{call}", ChoiceNumbers = $"{Library}AxisSteps.{call}" };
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
			Add(CustomTypeDiagnostics.DefaultOutOfRange, property, property.Name, setting.DefaultJson!, HowToGiveOne());
		}

		// Nobody has written that 0, so it isn't clear where it comes from.
		string HowToGiveOne()
		{
			var example = setting.Min is { } min && min > 0 ? Json(min) : setting.Max is { } max && max < 0 ? Json(max) : "1";
			return property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_Cancellation) switch
			{
				ParameterSyntax when _StructConstructor is null => $". That is what it has without a default of its own. Give it one with a constructor such as 'public {_Type.Name}() : this({example}) {{ }}'.",
				PropertyDeclarationSyntax { Initializer: null } => $". That is what it has without a default of its own. Write one behind the property, such as '= {example};'"
					+ (_Type.IsValueType && _StructConstructor is null ? $", and add 'public {_Type.Name}() {{ }}', which C# needs for that in a struct." : "."),
				_ => string.Empty,
			};
		}
	}

	/// <summary>Says that the default of a part can't be read. Without that, a new value in the editor would only look wrong.</summary>
	private string? Hidden(IPropertySymbol property, string why)
	{
		if (!IsFromElsewhere)
		{
			Add(CustomTypeDiagnostics.HiddenDefault, property, property.Name, why, "Write it as a fixed value behind the property, such as '= 1;', and leave the constructor empty");
		}

		return null;
	}

	/// <summary>What the constructor of a positional struct gives to one of its properties.</summary>
	private string? GivenTo(IPropertySymbol property, ITypeSymbol type, SettingModel setting)
	{
		if (_StructConstructor?.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_Cancellation) is not ConstructorDeclarationSyntax { Initializer.ArgumentList.Arguments: var arguments } constructor
		    || PrimaryOf(constructor)?.Parameters.FirstOrDefault(parameter => parameter.Name == property.Name) is not { } parameter)
		{
			return null;
		}

		return ArgumentFor(parameter, arguments) is { } argument ? Constant(_Compilation.GetSemanticModel(argument.SyntaxTree).GetConstantValue(argument, _Cancellation))
			: parameter.HasExplicitDefaultValue ? Constant(new(parameter.ExplicitDefaultValue))
			: null;

		string? Constant(Optional<object?> constant) => constant is { HasValue: true, Value: { } value } ? ConstantJson(value, type, setting) : null;
	}

	/// <summary>Null if only the running program can tell.</summary>
	private string? DefaultOf(IPropertySymbol property, ITypeSymbol type, SettingModel setting, bool nullable, bool list)
	{
		if (setting.Value == "parts")
		{
			// A profile that leaves it out has what the class says, and nobody looks into that here.
			return nullable && property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_Cancellation) is PropertyDeclarationSyntax { Initializer: null } ? "null" : null;
		}

		if (_Type.IsValueType)
		{
			// They can't be parts of a value, and that is reported.
			if (list || nullable)
			{
				return null;
			}

			if (_StructConstructor is null)
			{
				return Zero();
			}

			if (_HasConstructorCode)
			{
				return Hidden(property, $"the constructor of '{_Type.Name}' has code");
			}

			if (property.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax(_Cancellation) is ParameterSyntax)
			{
				return GivenTo(property, type, setting) ?? Hidden(property, $"the constructor of '{_Type.Name}' doesn't give it a fixed value");
			}
		}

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
				: Zero();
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

		if (setting.Value == "duration" && type.SpecialType != SpecialType.System_Double)
		{
			return Milliseconds(initializer, model) is { } milliseconds ? Json(milliseconds) : null;
		}

		return constant is { HasValue: true, Value: { } value } ? ConstantJson(value, type, setting)
			: _Type.IsValueType ? Hidden(property, "it isn't a fixed value")
			: null;

		string? Zero() => ZeroJson(setting, type);
	}

	private static string? ConstantJson(object value, ITypeSymbol type, SettingModel setting) =>
		setting.Value == "enum" ? OptionJson(type, Convert.ToInt64(value, CultureInfo.InvariantCulture)) : value switch
		{
			bool flag => flag ? "true" : "false",
			string text => JsonText(text),
			char => null,
			_ => Json(Convert.ToDouble(value, CultureInfo.InvariantCulture)),
		};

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
