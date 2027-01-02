using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text;
using Collections.Pooled;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using SharpSticks.InputAbstractions;
using SharpSticks.VJoy;

namespace SharpSticks.Generators;

[Generator]
public sealed class DevicesGenerator : IIncrementalGenerator
{
	private const string NamespaceRoot = $"{nameof(SharpSticks)}.";
	private const string DefaultDevicesClassName = "Devices";

	private const string GenerateDeviceInfosAttributeMetadataName = nameof(GenerateDeviceInfosAttribute);
	private const string RenameDeviceAttributeMetadataName = nameof(RenameDeviceAttribute);
	private const string RenameAxisAttributeMetadataName = nameof(RenameAxis);
	private const string RenameButtonAttributeMetadataName = nameof(RenameButton);
	private const string OutputDeviceAttributeMetadataName = nameof(OutputDeviceAttribute);
	private const GenerateDeviceInfosLevels GenerateDeviceInfosLevelsDefault = GenerateDeviceInfosLevels.DeviceNames;

	const string DiagnosticCodePrefix = "STICKS";

	private static readonly DiagnosticDescriptor TypeMustBePartial = new(
		$"{DiagnosticCodePrefix}001",
		"GenerateDeviceInfos target must be partial",
		"Type '{0}' must be partial to receive generated device info members",
		$"{NamespaceRoot}Generators",
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor InputDevicesUnavailable = new(
		$"{DiagnosticCodePrefix}002",
		"Input device snapshot unavailable",
		"Input device info generation could not enumerate devices: {0}",
		$"{NamespaceRoot}Generators",
		DiagnosticSeverity.Warning,
		isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor OutputDevicesUnavailable = new(
		$"{DiagnosticCodePrefix}003",
		"Output device snapshot unavailable",
		"Output device info generation could not enumerate output devices: {0}",
		$"{NamespaceRoot}Generators",
		DiagnosticSeverity.Warning,
		isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor RenameUsesReservedName = new(
		$"{DiagnosticCodePrefix}004",
		"Rename uses a reserved member name",
		"{0} on device '{1}' is renamed to \"All\", which clashes with the generated 'All' collection property",
		$"{NamespaceRoot}Generators",
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor RenameClashesWithBuiltInName = new(
		$"{DiagnosticCodePrefix}005",
		"Rename clashes with a built-in device member name",
		"{0} on device '{1}' is renamed to \"{2}\", which is the built-in name of a different {3} on the same device",
		$"{NamespaceRoot}Generators",
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor DuplicateRenameName = new(
		$"{DiagnosticCodePrefix}006",
		"Duplicate generated member name",
		"Device '{0}' has multiple {1} members named \"{2}\"; each must resolve to a distinct name",
		$"{NamespaceRoot}Generators",
		DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	private static readonly DiagnosticDescriptor ConflictingRename = new(
		$"{DiagnosticCodePrefix}007",
		"Conflicting renames for the same input",
		"{0} on device '{1}' is renamed more than once with different names; the last rename (\"{2}\") wins",
		$"{NamespaceRoot}Generators",
		DiagnosticSeverity.Warning,
		isEnabledByDefault: true);

	private const string ReservedBindingMemberName = "All";

	public void Initialize(IncrementalGeneratorInitializationContext context)
	{
		GeneratorLog.Log("DevicesGenerator.Initialize");

		var deviceInfoTargets = context.SyntaxProvider.ForAttributeWithMetadataName(
				GenerateDeviceInfosAttributeMetadataName,
				static (node, _) => node is TypeDeclarationSyntax or CompilationUnitSyntax,
				static (syntaxContext, _) =>
				{
					GeneratorLog.Log(
						$"SyntaxProvider: select {nameof(DeviceInfoTarget)} for {syntaxContext.TargetSymbol.GetType().FullName} {syntaxContext.TargetSymbol.ToDisplayString()}");

					var deviceInfoTarget = syntaxContext.TargetSymbol switch
					{
						INamedTypeSymbol targetSymbol => new DeviceInfoTarget(
							DeviceType.FromNameTypeSymbol(targetSymbol),
							syntaxContext.TargetNode.GetLocation(),
							GetDeviceInfoLevels(syntaxContext.Attributes),
							GetDeviceRenames(targetSymbol.GetAttributes()),
							GetAxisRenames(targetSymbol.GetAttributes()),
							GetButtonRenames(targetSymbol.GetAttributes()),
							GetOutputDevices(targetSymbol.GetAttributes()))
						{
							Neutral = AxisFallbacks.Read(targetSymbol.GetAttributes(), syntaxContext.SemanticModel.Compilation),
						},
						ISourceAssemblySymbol targetSymbol
							when targetSymbol.Compilation.GetTypeByMetadataName(
									     DefaultDevicesClassName) is
								     { } d
							     && targetSymbol.GetAttributes().AddRange(d.GetAttributes()) is var allAttributes
							=> new DeviceInfoTarget(
								DeviceType.FromNameTypeSymbol(d),
								syntaxContext.TargetNode.GetLocation(),
								GetDeviceInfoLevels(allAttributes),
								GetDeviceRenames(allAttributes),
								GetAxisRenames(allAttributes),
								GetButtonRenames(allAttributes),
								GetOutputDevices(allAttributes))
							{
								Neutral = AxisFallbacks.Read(allAttributes, syntaxContext.SemanticModel.Compilation),
							},
						ISourceAssemblySymbol targetSymbol
							when targetSymbol.GetAttributes() is var allAttributes
							=> new DeviceInfoTarget(
								new()
								{
									Namespace = null,
									FullyQualifiedDisplayString = DefaultDevicesClassName,
									DisplayString = DefaultDevicesClassName,
									// ContainingTypes is the declaration chain INCLUDING the target itself —
									// GenerateDeviceInfosSource emits one `partial class` wrapper per entry, so
									// the synthesized default must list its own `Devices` class here or the
									// members would be emitted at global scope (no enclosing Devices type).
									ContainingTypes =
									[
										new()
										{
											IsStatic = true,
											IsNested = false,
											IsPartial = true,
											Accessibility = Accessibility.Internal,
											Name = DefaultDevicesClassName,
											TypeKind = DeviceTypeKind.Class,
											ClrTypeKind = TypeKind.Class,
											TypeDeclaration = DefaultDevicesClassName,
										},
									],
									Name = DefaultDevicesClassName,
									IsStatic = true,
									IsNested = false,
									IsPartial = true,
									Accessibility = Accessibility.Internal,
									TypeKind = DeviceTypeKind.Class,
									ClrTypeKind = TypeKind.Class,
									TypeDeclaration = DefaultDevicesClassName
								},
								syntaxContext.TargetNode.GetLocation(),
								GetDeviceInfoLevels(allAttributes),
								GetDeviceRenames(allAttributes),
								GetAxisRenames(allAttributes),
								GetButtonRenames(allAttributes),
								GetOutputDevices(allAttributes))
							{
								Neutral = AxisFallbacks.Read(allAttributes, syntaxContext.SemanticModel.Compilation),
							},
						_ => throw new ArgumentOutOfRangeException(nameof(syntaxContext.TargetSymbol),
							syntaxContext.TargetSymbol,
							$"unsupported target symbol: {syntaxContext.TargetSymbol.ToDisplayString()}"),
					};

					GeneratorLog.Log(
						$"SyntaxProvider: use {nameof(DeviceInfoTarget)} {new { deviceInfoTarget.FirstLocation, deviceInfoTarget.DeviceType.FullyQualifiedDisplayString }}");
					return deviceInfoTarget;
				})
			.Where(static target => target.DeviceType.ClrTypeKind is TypeKind.Class or TypeKind.Struct);

		context.RegisterSourceOutput(
			deviceInfoTargets.Collect(),
			static (sourceProductionContext, targets) =>
			{
				GeneratorLog.Log($"RegisterSourceOutput: {nameof(GenerateDeviceInfos)} targets={targets.Length}");
				GenerateDeviceInfos(sourceProductionContext, targets);
			});

		// Editor-experience bridge. VS Code / Zed load file-based programs with a design-time
		// build that runs generators (so device infos resolve) but applies neither the
		// package's buildTransitive props <Using> items NOR GenerateGlobalUsings — so the
		// package global usings (namespaces, ConsoleExtensions, Macros, PlatformDefault*
		// aliases) never reach IntelliSense. The generator's OWN output IS applied, so we
		// re-derive those usings here from the referenced SharpSticks assemblies + the host
		// OS. Gated on the absence of our usings from the compilation: in a real build
		// GenerateGlobalUsings already emitted them (props are honoured there), and emitting
		// again would duplicate every using — a fatal CS1537 for the alias forms.
		// Only opt in when the consumer referenced the SharpSticks.Editor bundle — that is the
		// package whose purpose is the editor experience. Detected by assembly reference (not a
		// props property): the language server applies lib references but not buildTransitive
		// props, so a property set in Editor's props would never reach us in the editor. A plain
		// SharpSticks.Console consumer does not reference SharpSticks.Editor and is left alone.
		var packageGlobalUsings = context.CompilationProvider.Select(static (compilation, _) =>
			ReferencesEditorBundle(compilation) && !AlreadyHasPackageGlobalUsings(compilation)
				? ComputePackageGlobalUsings(compilation)
				: null);

		context.RegisterSourceOutput(
			packageGlobalUsings,
			static (sourceProductionContext, source) =>
			{
				if (source is null)
				{
					return;
				}

				GeneratorLog.Log("AddSource: SharpSticks.PackageGlobalUsings.g.cs");
				sourceProductionContext.AddSource(
					"SharpSticks.PackageGlobalUsings.g.cs", SourceText.From(source, Encoding.UTF8));
			});
	}

	// The SharpSticks.Editor bundle is the opt-in for the editor global-usings bridge. Detect
	// it by assembly reference — the one signal the language server honours for file-based
	// programs (it applies lib references but not buildTransitive props).
	private static bool ReferencesEditorBundle(Compilation compilation) =>
		compilation.SourceModule.ReferencedAssemblySymbols.Any(static a =>
			a.Name.Equals("SharpSticks.Editor", StringComparison.Ordinal));

	// True when the package global usings are already in the compilation (a real build, where
	// GenerateGlobalUsings honoured the props). An editor design-time build emits at most a
	// System.*-only GlobalUsings, so the sentinel is absent and we proceed to emit.
	private static bool AlreadyHasPackageGlobalUsings(Compilation compilation) =>
		compilation.SyntaxTrees.Any(static tree =>
			tree.FilePath.EndsWith(".GlobalUsings.g.cs", StringComparison.OrdinalIgnoreCase)
			&& tree.ToString().Contains("global using SharpSticks.InputAbstractions;"));

	private static string? ComputePackageGlobalUsings(Compilation compilation)
	{
		bool HasType(string metadataName) => compilation.GetTypeByMetadataName(metadataName) is not null;

		var builder = new StringBuilder();
		builder.AppendLine("// <auto-generated />");
		var wrote = false;

		// Namespace imports for every referenced SharpSticks.* assembly (assembly name ==
		// root namespace in this product). Only referenced assemblies are emitted, so the
		// directive never dangles.
		foreach (var name in compilation.SourceModule.ReferencedAssemblySymbols
			         .Select(static a => a.Name)
			         .Where(static n => n.StartsWith("SharpSticks.", StringComparison.Ordinal)
			                            && !n.Equals("SharpSticks.Generators", StringComparison.Ordinal))
			         .Distinct()
			         .OrderBy(static n => n, StringComparer.Ordinal))
		{
			builder.Append("global using ").Append(name).AppendLine(";");
			wrote = true;
		}

		if (HasType("SharpSticks.InputAbstractions.Macros"))
		{
			builder.AppendLine("global using static SharpSticks.InputAbstractions.Macros;");
			wrote = true;
		}

		// Resolve the platform device/factory types for the host OS, mirroring the props'
		// OS Choose. Only emit aliases whose target type is actually referenced.
		var isLinux = RuntimeInformation.IsOSPlatform(OSPlatform.Linux);
		var inputDevice = isLinux ? "SharpSticks.LinuxInput.LinuxInputJoystickDevice" : "SharpSticks.DirectInput.DirectInputJoystickDevice";
		var inputFactory = isLinux ? "SharpSticks.LinuxInput.LinuxInputJoystickDeviceFactory" : "SharpSticks.DirectInput.DirectInputJoystickDeviceFactory";
		var outputDevice = isLinux ? "SharpSticks.LinuxOutput.LinuxOutputDevice" : "SharpSticks.VJoy.VJoyDevice";
		var outputFactory = isLinux ? "SharpSticks.LinuxOutput.LinuxOutputDeviceFactory" : "SharpSticks.VJoy.VJoyDeviceFactory";
		var combinedFactory = isLinux ? "SharpSticks.PlatformDefaults.LinuxDefaultDeviceFactory" : "SharpSticks.PlatformDefaults.WindowsDefaultDeviceFactory";

		if (HasType("SharpSticks.Console.ConsoleExtensions`2") && HasType(inputDevice) && HasType(outputDevice))
		{
			builder.AppendLine("global using static SharpSticks.Console.ConsoleExtensions;");
			builder.Append("global using static SharpSticks.Console.ConsoleExtensions<")
				.Append(inputDevice).Append(", ").Append(outputDevice).AppendLine(">;");
			wrote = true;
		}

		wrote |= AppendAlias(builder, "PlatformDefaultInputDevice", inputDevice, HasType);
		wrote |= AppendAlias(builder, "PlatformDefaultInputDeviceFactory", inputFactory, HasType);
		wrote |= AppendAlias(builder, "PlatformDefaultOutputDevice", outputDevice, HasType);
		wrote |= AppendAlias(builder, "PlatformDefaultOutputDeviceFactory", outputFactory, HasType);
		wrote |= AppendAlias(builder, "PlatformDefaultDeviceFactory", combinedFactory, HasType);

		return wrote ? builder.ToString() : null;
	}

	private static bool AppendAlias(StringBuilder builder, string alias, string typeName, Func<string, bool> hasType)
	{
		if (!hasType(typeName))
		{
			return false;
		}

		builder.Append("global using ").Append(alias).Append(" = ").Append(typeName).AppendLine(";");
		return true;
	}

	private static void GenerateDeviceInfos(SourceProductionContext context, ImmutableArray<DeviceInfoTarget> targets)
	{
		if (targets.IsDefaultOrEmpty)
		{
			GeneratorLog.Log(
				$"{nameof(GenerateDeviceInfos)}: empty targets");

			return;
		}

		if (!DeviceSnapshots.TryEnumerateInputDevices(out var directInputDevices, out var directInputError))
		{
			context.ReportDiagnostic(Diagnostic.Create(InputDevicesUnavailable, Location.None, directInputError));
			directInputDevices = ImmutableArray<InputDeviceSnapshot>.Empty;
		}

		if (!DeviceSnapshots.TryEnumerateOutputDevices(out var outputDevices, out var outputError))
		{
			context.ReportDiagnostic(Diagnostic.Create(OutputDevicesUnavailable, Location.None, outputError));
			outputDevices = ImmutableArray<OutputDeviceSnapshot>.Empty;
		}

		var coalesced = CoalesceTargets(targets);
		foreach (var problem in coalesced.SelectMany(static target => target.Neutral.Problems).Distinct())
		{
			context.ReportDiagnostic(problem.ToDiagnostic());
		}


		// Carry [OutputDevice] declarations to runtime via a module initializer, so the runtime can
		// materialize each device with its full declared capability (see DeclaredOutputDevices).
		EmitOutputDeviceRegistrations(context, coalesced);

		// `global using static <Devices>` would clash if more than one Devices class is
		// generated. So with multiple classes, only the default one — type `Devices` with no
		// namespace — gets the static import; if none of them is the default, none do. A
		// single class always gets it, whatever its name/namespace.
		var emittableCount = coalesced.Count(static t => t.DeviceType.IsPartial && t.Levels != 0);
		var hasDefault = coalesced.Any(static t =>
			t.DeviceType.IsPartial && t.Levels != 0 && IsDefaultDevicesClass(t.DeviceType));

		using var declaredInputs = new PooledDictionary<int, InputDeviceSnapshot>();
		using var controlNames = new PooledDictionary<string, string>();

		foreach (var target in coalesced)
		{
			if (!target.DeviceType.IsPartial)
			{
				context.ReportDiagnostic(Diagnostic.Create(
					TypeMustBePartial,
					target.FirstLocation,
					target.DeviceType.DisplayString));
				continue;
			}

			if (target.Levels == 0)
			{
				continue;
			}

			// Fold any [OutputDevice] declarations into the enumerated snapshots: merge
			// capabilities with a matching enumerated device (or synthesize one where the
			// platform enumerates none, e.g. uinput on Linux) and turn each CodeName into a
			// device rename so the existing rename machinery emits the aliased accessor.
			var (effectiveOutputs, effectiveDeviceRenames) =
				MergeOutputDeclarations(outputDevices, target.OutputDevices, target.DeviceRenames);

			if (HasLevel(target.Levels, GenerateDeviceInfosLevels.TypedDevices))
			{
				ValidateRenames(
					context,
					target.FirstLocation,
					effectiveDeviceRenames,
					target.AxisRenames,
					target.ButtonRenames,
					directInputDevices,
					effectiveOutputs);
			}

			if (HasLevel(target.Levels, GenerateDeviceInfosLevels.DeviceIds)
			    || HasLevel(target.Levels, GenerateDeviceInfosLevels.TypedDevices))
			{
				CollectDeclaredInputs(directInputDevices, effectiveOutputs, declaredInputs);
				CollectControlNames(directInputDevices, effectiveOutputs, effectiveDeviceRenames,
					target.AxisRenames, target.ButtonRenames, controlNames);
			}

			var source = GenerateDeviceInfosSource(
				target.DeviceType, target.Levels,
				effectiveDeviceRenames, target.AxisRenames, target.ButtonRenames, target.Neutral.Fallbacks,
				directInputDevices, effectiveOutputs);
			var hintName = GetDeviceInfosHintName(target.DeviceType);
			GeneratorLog.Log(
				$"AddSource: {hintName} ({source.Length} chars, target={target.DeviceType.DisplayString})");
			context.AddSource(hintName, SourceText.From(source, Encoding.UTF8));

			var emitGlobalUsings = emittableCount == 1
			                       || (hasDefault && IsDefaultDevicesClass(target.DeviceType));
			if (!emitGlobalUsings)
			{
				GeneratorLog.Log(
					$"Skip GlobalUsings for {target.DeviceType.DisplayString} (multiple Devices classes)");
				continue;
			}

			var fqn = target.DeviceType.FullyQualifiedDisplayString;
			var globalUsings = BuildGlobalUsings(fqn, target.Levels);
			var globalUsingsHintName = hintName.Replace(".DeviceInfos.g.cs", ".GlobalUsings.g.cs");
			GeneratorLog.Log($"AddSource: {globalUsingsHintName} ({globalUsings.Length} chars)");
			context.AddSource(globalUsingsHintName, SourceText.From(globalUsings, Encoding.UTF8));
		}

		EmitInputDeviceRegistrations(context, declaredInputs);
		EmitControlNames(context, controlNames);
	}

	// The names a script gives its devices and controls are only identifiers in the generated
	// code. Exporting the script as a profile needs them at runtime (see DeclaredControlNames).
	private static void CollectControlNames(
		ImmutableArray<InputDeviceSnapshot> inputDevices,
		ImmutableArray<OutputDeviceSnapshot> outputDevices,
		ImmutableArray<DeviceRename> deviceRenames,
		ImmutableArray<AxisRename> axisRenames,
		ImmutableArray<ButtonRename> buttonRenames,
		PooledDictionary<string, string> controlNames)
	{
		var inputNames = GetDirectInputDeviceConstantNames(inputDevices, outputDevices);
		var identifiers = GetDeviceIdentifiers(inputDevices, inputNames, deviceRenames);
		using var outputProductGuids = new PooledSet<Guid>(outputDevices.Select(static d => d.InputProductGuid));
		for (var index = 0; index < inputDevices.Length; index++)
		{
			if (!outputProductGuids.Contains(inputDevices[index].ProductGuid))
			{
				Add($"RegisterInput({inputDevices[index].DeviceId}", inputDevices[index].ProductName, inputNames[index],
					identifiers[index]);
			}
		}

		foreach (var output in outputDevices)
		{
			var baseName = GetOutputBaseName(output);
			var inputIndex = inputNames.IndexOf(baseName);
			Add($"RegisterOutput({output.DeviceId}u", inputIndex >= 0 ? inputDevices[inputIndex].ProductName : baseName,
				baseName, GetOutputDeviceIdentifier(baseName, deviceRenames));
		}

		void Add(string call, string productName, string baseName, string identifier)
		{
			using var axes = BuildAxisPropertyNames(productName, baseName, axisRenames, identifier);
			using var buttons = BuildButtonPropertyNames(productName, baseName, buttonRenames, identifier);
			controlNames[call] =
				$"new() {{ Name = {Literal(identifier)}, " +
				$"Axes = [{string.Join(", ", axes.OrderBy(static a => a.Key).Select(static a => $"(global::SharpSticks.InputAbstractions.Axis.{a.Key.ToStringFast()}, {Literal(a.Value)})"))}], " +
				$"Buttons = [{string.Join(", ", buttons.OrderBy(static b => b.Key).Select(static b => $"({b.Key}, {Literal(b.Value)})"))}] }}";
		}

		static string Literal(string text) => SymbolDisplay.FormatLiteral(text, quote: true);
	}

	private static void EmitControlNames(SourceProductionContext context, PooledDictionary<string, string> controlNames)
	{
		if (controlNames.Count == 0)
		{
			return;
		}

		var builder = new StringBuilder();
		builder.AppendLine("// <auto-generated />");
		builder.AppendLine("using System.Runtime.CompilerServices;");
		builder.AppendLine();
		builder.AppendLine("internal static class __SharpSticksControlNames");
		builder.AppendLine("{");
		builder.AppendLine("\t[ModuleInitializer]");
		builder.AppendLine("\tinternal static void Register()");
		builder.AppendLine("\t{");
		foreach (var entry in controlNames.OrderBy(static entry => entry.Key, StringComparer.Ordinal))
		{
			builder.Append("\t\tglobal::SharpSticks.InputAbstractions.DeclaredControlNames.").Append(entry.Key)
				.Append(", static () => ").Append(entry.Value).AppendLine(");");
		}

		builder.AppendLine("\t}");
		builder.AppendLine("}");
		context.AddSource("SharpSticksControlNames.g.cs", SourceText.From(builder.ToString(), Encoding.UTF8));
	}

	// The inputs a generated DeviceIds constant can stand for: every enumerated device except
	// the input-side counterparts of output devices, which get no DeviceIds constant.
	private static void CollectDeclaredInputs(
		ImmutableArray<InputDeviceSnapshot> inputDevices,
		ImmutableArray<OutputDeviceSnapshot> outputDevices,
		PooledDictionary<int, InputDeviceSnapshot> declaredInputs)
	{
		using var outputProductGuids = new PooledSet<Guid>(
			outputDevices.Select(static d => d.InputProductGuid));
		foreach (var device in inputDevices)
		{
			if (!outputProductGuids.Contains(device.ProductGuid))
			{
				declaredInputs[device.DeviceId] = device;
			}
		}
	}

	// The DeviceIds constants are the enumeration indexes of the build machine at build time,
	// and that order changes with every replug or reboot. This module initializer carries the
	// identity behind each id to runtime, where the platform enumerator hands the id to the
	// device it was declared for (see DeclaredInputDevices). Emits nothing without input ids.
	private static void EmitInputDeviceRegistrations(
		SourceProductionContext context, PooledDictionary<int, InputDeviceSnapshot> declaredInputs)
	{
		if (declaredInputs.Count == 0)
		{
			return;
		}

		var builder = new StringBuilder();
		builder.AppendLine("// <auto-generated />");
		builder.AppendLine("using System.Runtime.CompilerServices;");
		builder.AppendLine();
		builder.AppendLine("internal static class __SharpSticksInputDeviceRegistration");
		builder.AppendLine("{");
		builder.AppendLine("\t[ModuleInitializer]");
		builder.AppendLine("\tinternal static void Register()");
		builder.AppendLine("\t{");
		foreach (var device in declaredInputs.Values.OrderBy(static d => d.DeviceId))
		{
			builder.Append("\t\tglobal::SharpSticks.InputAbstractions.DeclaredInputDevices.Register(")
				.Append(device.DeviceId).Append(", ")
				.Append(SymbolDisplay.FormatLiteral(device.ProductName, quote: true)).Append(", ");
			AppendGuid(builder, device.ProductGuid).Append(", ");
			AppendGuid(builder, device.InstanceGuid).AppendLine(");");
		}

		builder.AppendLine("\t}");
		builder.AppendLine("}");

		context.AddSource("SharpSticksInputDeviceRegistration.g.cs", SourceText.From(builder.ToString(), Encoding.UTF8));

		static StringBuilder AppendGuid(StringBuilder builder, Guid guid) =>
			builder.Append("new global::System.Guid(\"").Append(guid.ToString("D")).Append("\")");
	}

	// Emits a module initializer that registers every [OutputDevice] declaration into the runtime
	// registry as the consumer assembly loads. Deduped by device id (repeat declarations of one id
	// are equivalent). Emits nothing when no output devices are declared.
	private static void EmitOutputDeviceRegistrations(
		SourceProductionContext context, ImmutableArray<DeviceInfoTarget> targets)
	{
		using var byDeviceId = new PooledDictionary<uint, OutputDeviceDeclaration>();
		foreach (var target in targets)
		{
			if (target.OutputDevices.IsDefaultOrEmpty)
			{
				continue;
			}

			foreach (var declaration in target.OutputDevices)
			{
				byDeviceId[declaration.DeviceId] = declaration;
			}
		}

		if (byDeviceId.Count == 0)
		{
			return;
		}

		var builder = new StringBuilder();
		builder.AppendLine("// <auto-generated />");
		builder.AppendLine("using System.Collections.Immutable;");
		builder.AppendLine("using System.Runtime.CompilerServices;");
		builder.AppendLine();
		builder.AppendLine("internal static class __SharpSticksOutputDeviceRegistration");
		builder.AppendLine("{");
		builder.AppendLine("\t[ModuleInitializer]");
		builder.AppendLine("\tinternal static void Register()");
		builder.AppendLine("\t{");
		foreach (var declaration in byDeviceId.Values)
		{
			builder.Append("\t\tglobal::SharpSticks.OutputAbstractions.DeclaredOutputDevices.Register(")
				.Append(declaration.DeviceId).Append("u, ")
				.Append(declaration.ButtonCount).Append("u, ");
			if (declaration.Axes.IsDefaultOrEmpty)
			{
				builder.Append("ImmutableArray<global::SharpSticks.InputAbstractions.Axis>.Empty");
			}
			else
			{
				builder.Append("ImmutableArray.Create(");
				for (var index = 0; index < declaration.Axes.Length; index++)
				{
					if (index > 0)
					{
						builder.Append(", ");
					}

					builder.Append("global::SharpSticks.InputAbstractions.Axis.").Append(declaration.Axes[index].ToStringFast());
				}

				builder.Append(')');
			}

			if (declaration.HatCount > 0)
			{
				builder.Append(", ").Append(declaration.HatCount).Append('u');
			}

			builder.AppendLine(");");
		}

		builder.AppendLine("\t}");
		builder.AppendLine("}");

		context.AddSource("SharpSticksOutputDeviceRegistration.g.cs", SourceText.From(builder.ToString(), Encoding.UTF8));
	}

	private static bool IsDefaultDevicesClass(DeviceType type) =>
		type.Namespace is null && type is { IsNested: false, Name: DefaultDevicesClassName };

	// Mirrors the device iteration in AppendDeviceMembers so the names we validate match
	// the names that will actually be emitted into the typed binding records. Reports at
	// the [GenerateDeviceInfos] location — per-attribute spans aren't kept in the cached
	// model to preserve incrementality, so the message names the device + member instead.
	private static void ValidateRenames(
		SourceProductionContext context,
		Location? location,
		ImmutableArray<DeviceRename> deviceRenames,
		ImmutableArray<AxisRename> axisRenames,
		ImmutableArray<ButtonRename> buttonRenames,
		ImmutableArray<InputDeviceSnapshot> directInputDevices,
		ImmutableArray<OutputDeviceSnapshot> outputDevices)
	{
		var directInputNames = GetDirectInputDeviceConstantNames(directInputDevices, outputDevices);
		var deviceIdentifiers = GetDeviceIdentifiers(directInputDevices, directInputNames, deviceRenames);
		using var outputProductGuids = new PooledSet<Guid>(
			outputDevices.Select(static d => d.InputProductGuid));

		for (var index = 0; index < directInputDevices.Length; index++)
		{
			if (outputProductGuids.Contains(directInputDevices[index].ProductGuid))
			{
				continue;
			}

			var device = directInputDevices[index];
			using var axisMap = BuildAxisPropertyNames(
				device.ProductName, directInputNames[index], axisRenames, deviceIdentifiers[index]);
			using var buttonMap = BuildButtonPropertyNames(
				device.ProductName, directInputNames[index], buttonRenames, deviceIdentifiers[index]);
			ValidateDeviceRenames(
				context, location, deviceIdentifiers[index], device.Axes, device.ButtonCount, axisMap, buttonMap);
		}

		foreach (var outputDevice in outputDevices)
		{
			var vjoyBaseName = GetOutputBaseName(outputDevice);
			var vjoyIdentifier = GetOutputDeviceIdentifier(vjoyBaseName, deviceRenames);
			var diIdx = directInputNames.IndexOf(vjoyBaseName);
			var deviceName = diIdx >= 0 ? directInputDevices[diIdx].ProductName : vjoyBaseName;
			using var axisMap = BuildAxisPropertyNames(deviceName, vjoyBaseName, axisRenames, vjoyIdentifier);
			using var buttonMap = BuildButtonPropertyNames(deviceName, vjoyBaseName, buttonRenames, vjoyIdentifier);
			ValidateDeviceRenames(
				context, location, vjoyIdentifier, outputDevice.Axes, outputDevice.ButtonCount, axisMap, buttonMap);
		}

		// Conflicting renames are a config error regardless of whether the named device is
		// even connected, so detect them on the raw rename arrays grouped by the device name
		// as written, not against the enumerated device list.
		ReportConflictingRenames(context, location, axisRenames, buttonRenames);
	}

	// The maps built by BuildAxisPropertyNames/BuildButtonPropertyNames silently let the
	// last rename for a given axis/button win. Surface that as a warning so a conflicting
	// pair of [RenameButton(dev, 2, "a")] / [RenameButton(dev, 2, "b")] doesn't quietly
	// drop one.
	private static void ReportConflictingRenames(
		SourceProductionContext context,
		Location? location,
		ImmutableArray<AxisRename> axisRenames,
		ImmutableArray<ButtonRename> buttonRenames)
	{
		using var axisLastName = new PooledDictionary<(string Device, Axis Axis), string>();
		using var axisConflicts = new PooledSet<(string Device, Axis Axis)>();
		foreach (var rename in axisRenames)
		{
			var key = (rename.DeviceName, rename.OriginalAxis);
			if (axisLastName.TryGetValue(key, out var previous) && previous != rename.NewPropertyName)
			{
				axisConflicts.Add(key);
			}

			axisLastName[key] = rename.NewPropertyName;
		}

		foreach (var key in axisConflicts)
		{
			context.ReportDiagnostic(Diagnostic.Create(
				ConflictingRename, location, $"Axis {key.Axis}", key.Device, axisLastName[key]));
		}

		using var buttonLastName = new PooledDictionary<(string Device, int Button), string>();
		using var buttonConflicts = new PooledSet<(string Device, int Button)>();
		foreach (var rename in buttonRenames)
		{
			var key = (rename.DeviceName, rename.Button);
			if (buttonLastName.TryGetValue(key, out var previous) && previous != rename.NewPropertyName)
			{
				buttonConflicts.Add(key);
			}

			buttonLastName[key] = rename.NewPropertyName;
		}

		foreach (var key in buttonConflicts)
		{
			context.ReportDiagnostic(Diagnostic.Create(
				ConflictingRename, location, $"Button {key.Button}", key.Device, buttonLastName[key]));
		}
	}

	private static void ValidateDeviceRenames(
		SourceProductionContext context,
		Location? location,
		string deviceDisplayName,
		ImmutableArray<Axis> presentAxes,
		uint buttonCount,
		PooledDictionary<Axis, string> axisMap,
		PooledDictionary<int, string> buttonMap)
	{
		// "All" clashes with the generated collection property even for renames that target
		// an axis/button not present on the device, so check every applicable rename.
		foreach (var rename in axisMap)
		{
			if (rename.Value == ReservedBindingMemberName)
			{
				Report(RenameUsesReservedName, $"Axis {rename.Key}", deviceDisplayName);
			}
		}

		foreach (var rename in buttonMap)
		{
			if (rename.Value == ReservedBindingMemberName)
			{
				Report(RenameUsesReservedName, $"Button {rename.Key}", deviceDisplayName);
			}
		}

		using var builtinAxisNames = new PooledSet<string>(
			presentAxes.Select(static a => a.ToStringFast()), StringComparer.Ordinal);
		using var axisNameCounts = new PooledDictionary<string, int>(StringComparer.Ordinal);
		foreach (var axis in presentAxes)
		{
			var hasRename = axisMap.TryGetValue(axis, out var renamed);
			var finalName = hasRename ? renamed : axis.ToStringFast();

			if (hasRename && finalName != axis.ToStringFast() && builtinAxisNames.Contains(finalName))
			{
				Report(RenameClashesWithBuiltInName, $"Axis {axis}", deviceDisplayName, finalName, "axis");
			}

			if (finalName != ReservedBindingMemberName)
			{
				axisNameCounts[finalName] = axisNameCounts.GetValueOrDefault(finalName) + 1;
			}
		}

		foreach (var pair in axisNameCounts)
		{
			if (pair.Value > 1)
			{
				Report(DuplicateRenameName, deviceDisplayName, "axis", pair.Key);
			}
		}

		using var builtinButtonNames = new PooledSet<string>(StringComparer.Ordinal);
		for (var btn = 1; btn <= buttonCount; btn++)
		{
			builtinButtonNames.Add($"Btn{btn}");
		}

		using var buttonNameCounts = new PooledDictionary<string, int>(StringComparer.Ordinal);
		for (var btn = 1; btn <= buttonCount; btn++)
		{
			var hasRename = buttonMap.TryGetValue(btn, out var renamed);
			var finalName = hasRename ? renamed : $"Btn{btn}";

			if (hasRename && finalName != $"Btn{btn}" && builtinButtonNames.Contains(finalName))
			{
				Report(RenameClashesWithBuiltInName, $"Button {btn}", deviceDisplayName, finalName, "button");
			}

			if (finalName != ReservedBindingMemberName)
			{
				buttonNameCounts[finalName] = buttonNameCounts.GetValueOrDefault(finalName) + 1;
			}
		}

		foreach (var pair in buttonNameCounts)
		{
			if (pair.Value > 1)
			{
				Report(DuplicateRenameName, deviceDisplayName, "button", pair.Key);
			}
		}

		void Report(DiagnosticDescriptor descriptor, params object[] messageArgs) =>
			context.ReportDiagnostic(Diagnostic.Create(descriptor, location, messageArgs));
	}

	private static string BuildGlobalUsings(string qualifiedTypeName, GenerateDeviceInfosLevels levels)
	{
		var usings = new StringBuilder();
		usings.AppendLine("// <auto-generated />");
		usings.Append("global using static ").Append(qualifiedTypeName).AppendLine(";");
		if (HasLevel(levels, GenerateDeviceInfosLevels.TypedDevices))
		{
			usings.Append("global using static ").Append(qualifiedTypeName).AppendLine(".Typed;");
		}

		return usings.ToString();
	}

	private static string GenerateDeviceInfosSource(
		DeviceType target,
		GenerateDeviceInfosLevels levels,
		ImmutableArray<DeviceRename> deviceRenames,
		ImmutableArray<AxisRename> axisRenames,
		ImmutableArray<ButtonRename> buttonRenames,
		ImmutableArray<AxisFallback> fallbacks,
		ImmutableArray<InputDeviceSnapshot> directInputDevices,
		ImmutableArray<OutputDeviceSnapshot> outputDevices)
	{
		var builder = new StringBuilder();
		var namespaceName = target.Namespace;
		var containingTypes = target.ContainingTypes;

		builder.AppendLine("// <auto-generated />");
		builder.AppendLine("#nullable enable");
		if (HasLevel(levels, GenerateDeviceInfosLevels.TypedDevices))
		{
			builder.AppendLine("using System.Collections.Immutable;");
		}

		builder.AppendLine();

		if (namespaceName is not null)
		{
			builder.Append("namespace ").Append(namespaceName).AppendLine(";");
			builder.AppendLine();
		}

		for (var index = 0; index < containingTypes.Length; index++)
		{
			var containingType = containingTypes[index];
			var indent = new string('\t', index);
			builder.Append(indent)
				.Append(GetAccessibility(containingType.Accessibility))
				.Append(' ');

			if (containingType.IsStatic)
			{
				builder.Append("static ");
			}

			builder.Append("partial ")
				.Append(GetTypeKindCode(containingType.TypeKind))
				.Append(' ')
				.Append(containingType.TypeDeclaration)
				.AppendLine();
			builder.Append(indent).AppendLine("{");
		}

		AppendDeviceMembers(builder, levels, deviceRenames, axisRenames, buttonRenames, fallbacks, directInputDevices,
			outputDevices,
			containingTypes.Length);

		for (var index = containingTypes.Length - 1; index >= 0; index--)
		{
			var indent = new string('\t', index);
			builder.Append(indent).AppendLine("}");
		}

		return builder.ToString();
	}

	private static void AppendDeviceMembers(
		StringBuilder builder,
		GenerateDeviceInfosLevels levels,
		ImmutableArray<DeviceRename> deviceRenames,
		ImmutableArray<AxisRename> axisRenames,
		ImmutableArray<ButtonRename> buttonRenames,
		ImmutableArray<AxisFallback> fallbacks,
		ImmutableArray<InputDeviceSnapshot> directInputDevices,
		ImmutableArray<OutputDeviceSnapshot> outputDevices,
		int indentLevel)
	{
		var directInputNames = GetDirectInputDeviceConstantNames(directInputDevices, outputDevices);
		var deviceIdentifiers = GetDeviceIdentifiers(directInputDevices, directInputNames, deviceRenames);
		using var originalNameSet = new PooledSet<string>(directInputNames, StringComparer.Ordinal);

		// Inputs whose ProductGuid matches an output's expected input-side Guid are
		// "output counterparts" (e.g. vJoy's DirectInput entries). Their names still
		// appear in DeviceNames so RenameDevice attributes can target them, but they
		// are excluded from DeviceIds — driving them as inputs makes no sense — and
		// from TypedDevices, where they're rendered as typed OUTPUT classes instead.
		using var outputProductGuids = new PooledSet<Guid>(
			outputDevices.Select(static d => d.InputProductGuid));
		bool IsOutputCounterpart(int index) => outputProductGuids.Contains(directInputDevices[index].ProductGuid);
		var indent = new string('\t', indentLevel);
		var memberIndent = new string('\t', indentLevel + 1);
		var wroteMember = false;

		if (HasLevel(levels, GenerateDeviceInfosLevels.DeviceNames))
		{
			AppendSeparator(builder, ref wroteMember);
			builder.Append(indent).AppendLine("public static class DeviceNames");
			builder.Append(indent).AppendLine("{");
			for (var index = 0; index < directInputDevices.Length; index++)
			{
				builder.Append(memberIndent)
					.Append("public const string ")
					.Append(directInputNames[index])
					.Append(" = ")
					.Append(SymbolDisplay.FormatLiteral(directInputDevices[index].ProductName, quote: true))
					.AppendLine(";");
			}

			for (var index = 0; index < directInputDevices.Length; index++)
			{
				var alias = deviceIdentifiers[index];
				if (alias != directInputNames[index] && !originalNameSet.Contains(alias))
				{
					builder.Append(memberIndent)
						.Append("public const string ")
						.Append(alias)
						.Append(" = ")
						.Append(directInputNames[index])
						.AppendLine(";");
				}
			}

			// Output devices with no input-side counterpart in the enumeration (the loopback isn't
			// live, or the platform doesn't surface one) still need name constants so the typed
			// output class and RenameAxis/RenameButton can reference them. When the loopback IS
			// present its name constant is emitted by the input loop above, so we skip it here.
			foreach (var outputDevice in outputDevices.OrderBy(static device => device.DeviceId))
			{
				var baseName = GetOutputBaseName(outputDevice);
				if (originalNameSet.Contains(baseName))
				{
					continue;
				}

				var deviceName = string.IsNullOrEmpty(outputDevice.ProductName) ? baseName : outputDevice.ProductName;
				builder.Append(memberIndent)
					.Append("public const string ")
					.Append(baseName)
					.Append(" = ")
					.Append(SymbolDisplay.FormatLiteral(deviceName, quote: true))
					.AppendLine(";");

				var alias = GetOutputDeviceIdentifier(baseName, deviceRenames);
				if (alias != baseName)
				{
					builder.Append(memberIndent)
						.Append("public const string ")
						.Append(alias)
						.Append(" = ")
						.Append(baseName)
						.AppendLine(";");
				}
			}

			builder.Append(indent).AppendLine("}");
		}

		if (HasLevel(levels, GenerateDeviceInfosLevels.DeviceIds))
		{
			AppendSeparator(builder, ref wroteMember);
			builder.Append(indent).AppendLine("public static class DeviceIds");
			builder.Append(indent).AppendLine("{");
			for (var index = 0; index < directInputDevices.Length; index++)
			{
				if (IsOutputCounterpart(index))
				{
					continue;
				}

				builder.Append(memberIndent)
					.Append("public const int ")
					.Append(directInputNames[index])
					.Append(" = ")
					.Append(directInputDevices[index].DeviceId)
					.AppendLine(";");
			}

			for (var index = 0; index < directInputDevices.Length; index++)
			{
				if (IsOutputCounterpart(index))
				{
					continue;
				}

				var alias = deviceIdentifiers[index];
				if (alias != directInputNames[index] && !originalNameSet.Contains(alias))
				{
					builder.Append(memberIndent)
						.Append("public const int ")
						.Append(alias)
						.Append(" = ")
						.Append(directInputNames[index])
						.AppendLine(";");
				}
			}

			builder.Append(indent).AppendLine("}");
		}

		if (HasLevel(levels, GenerateDeviceInfosLevels.OutputDeviceIds))
		{
			AppendSeparator(builder, ref wroteMember);
			builder.Append(indent).AppendLine("public static class OutputDeviceIds");
			builder.Append(indent).AppendLine("{");
			foreach (var outputDevice in outputDevices.OrderBy(static device => device.DeviceId))
			{
				var baseName = GetOutputBaseName(outputDevice);
				builder.Append(memberIndent)
					.Append("public const uint ")
					.Append(baseName)
					.Append(" = ")
					.Append(outputDevice.DeviceId)
					.AppendLine("u;");
			}

			foreach (var outputDevice in outputDevices.OrderBy(static device => device.DeviceId))
			{
				var baseName = GetOutputBaseName(outputDevice);
				var alias = GetOutputDeviceIdentifier(baseName, deviceRenames);
				if (alias != baseName)
				{
					builder.Append(memberIndent)
						.Append("public const uint ")
						.Append(alias)
						.Append(" = ")
						.Append(baseName)
						.AppendLine(";");
				}
			}

			builder.Append(indent).AppendLine("}");
		}

		if (!HasLevel(levels, GenerateDeviceInfosLevels.TypedDevices))
		{
			return;
		}


		{
			builder.AppendLine();
			builder.AppendLine("\tpublic static class Types");
			builder.AppendLine("\t{");
			for (var index = 0; index < directInputDevices.Length; index++)
			{
				if (IsOutputCounterpart(index))
				{
					continue;
				}

				// Pass the renamed identifier (deviceIdentifiers[index]) as extraIdentifier so
				// [RenameAxis(DeviceNames.<RenamedAlias>, ...)] and the corresponding
				// RenameButton both resolve against the alias the user actually wrote — same
				// behaviour the output typed-class branch already has via vjoyIdentifier.
				using var axisPropertyNames = BuildAxisPropertyNames(directInputDevices[index].ProductName,
					directInputNames[index], axisRenames, deviceIdentifiers[index]);
				using var buttonPropertyNames = BuildButtonPropertyNames(directInputDevices[index].ProductName,
					directInputNames[index], buttonRenames, deviceIdentifiers[index]);
				AppendSeparator(builder, ref wroteMember);
				var current = index;
				AppendTypedDeviceClass(
					builder,
					deviceIdentifiers[index],
					directInputNames[index],
					directInputDevices[index],
					axis => AxisFallbacks.Of(fallbacks, axis,
						directInputDevices[current].ProductName, directInputNames[current], deviceIdentifiers[current]),
					axisPropertyNames,
					buttonPropertyNames,
					indent + "\t",
					memberIndent + "\t");
			}

			foreach (var outputDevice in outputDevices.OrderBy(static d => d.DeviceId))
			{
				var vjoyBaseName = GetOutputBaseName(outputDevice);
				var vjoyIdentifier = GetOutputDeviceIdentifier(vjoyBaseName, deviceRenames);
				var diIdx = directInputNames.IndexOf(vjoyBaseName);
				var deviceName = diIdx >= 0 ? directInputDevices[diIdx].ProductName : vjoyBaseName;
				using var outputAxisNames =
					BuildAxisPropertyNames(deviceName, vjoyBaseName, axisRenames, vjoyIdentifier);
				using var outputButtonNames =
					BuildButtonPropertyNames(deviceName, vjoyBaseName, buttonRenames, vjoyIdentifier);
				AppendSeparator(builder, ref wroteMember);
				AppendTypedOutputDeviceClass(builder, vjoyIdentifier, vjoyBaseName, outputDevice.Axes, outputAxisNames,
					outputDevice.ButtonCount, outputButtonNames, outputDevice.HatCount, indent + "\t", memberIndent + "\t");
			}

			builder.AppendLine("\t}");

			AppendSeparator(builder, ref wroteMember);
			builder.Append(indent).AppendLine("public static class Typed");
			builder.Append(indent).AppendLine("{");
			for (var index = 0; index < directInputDevices.Length; index++)
			{
				if (IsOutputCounterpart(index))
				{
					continue;
				}

				builder.Append(memberIndent)
					.Append("/// <summary>")
					.Append(directInputDevices[index].ProductName)
					.AppendLine("</summary>");
				builder.Append(memberIndent)
					.Append("public static Types.")
					.Append(deviceIdentifiers[index])
					.Append(' ')
					.Append(deviceIdentifiers[index])
					.AppendLine(" { get; } = new();");
			}

			foreach (var outputDevice in outputDevices.OrderBy(static d => d.DeviceId))
			{
				var vjoyBaseName = GetOutputBaseName(outputDevice);
				var vjoyIdentifier = GetOutputDeviceIdentifier(vjoyBaseName, deviceRenames);
				var diIdx = directInputNames.IndexOf(vjoyBaseName);
				var deviceName = diIdx >= 0 ? directInputDevices[diIdx].ProductName : vjoyBaseName;
				builder.Append(memberIndent)
					.Append("/// <summary>")
					.Append(deviceName)
					.AppendLine("</summary>");
				builder.Append(memberIndent)
					.Append("public static Types.")
					.Append(vjoyIdentifier)
					.Append(' ')
					.Append(vjoyIdentifier)
					.AppendLine(" { get; } = new();");
			}

			builder.Append(indent).AppendLine("}");
		}
	}

	private static void AppendTypedDeviceClass(
		StringBuilder builder,
		string deviceIdentifier,
		string deviceOriginalName,
		InputDeviceSnapshot device,
		Func<Axis, double?> neutral,
		PooledDictionary<Axis, string> axisPropertyNames,
		PooledDictionary<int, string> buttonPropertyNames,
		string indent,
		string memberIndent)
	{
		var classIndent = indent;
		var innerIndent = memberIndent;
		var innerMemberIndent = memberIndent + "\t";

		builder.Append(classIndent).Append("public sealed record ").Append(deviceIdentifier)
			.Append(": IInputDeviceControls").AppendLine();
		builder.Append(classIndent).AppendLine("{");

		builder.Append(innerIndent)
			.Append("public const string DeviceName = DeviceNames.")
			.Append(deviceOriginalName)
			.AppendLine(";");
		builder.Append(innerIndent)
			.Append("public const int DeviceId = DeviceIds.")
			.Append(deviceOriginalName)
			.AppendLine(";");
		builder.Append(innerIndent)
			.AppendLine("int IJoystickDevice.DeviceId => DeviceId;");
		TypedHats.AppendControls(builder, device.Axes.Select(static axis => axis.ToStringFast()), device.ButtonCount, device.HatCount, innerIndent);

		builder.Append(innerIndent).AppendLine("public TypedAxisBindings Axes { get; } = new();");
		builder.Append(innerIndent).AppendLine("public TypedButtonBindings Buttons { get; } = new();");
		TypedHats.AppendProperty(builder, innerIndent);

		builder.AppendLine();
		builder.Append(innerIndent).AppendLine("public sealed record TypedAxisBindings");
		builder.Append(innerIndent).AppendLine("{");

		foreach (var axisName in device.Axes)
		{
			var propName = AxisPropertyName(axisName, axisPropertyNames);
			if (propName != axisName.ToStringFast())
			{
				builder.Append(innerMemberIndent).Append("/// <summary>").Append(axisName).AppendLine("</summary>");
			}

			builder.Append(innerMemberIndent)
				.Append("public AxisBinding ")
				.Append(propName)
				.Append(" { get; } = new(DeviceId, Axis.")
				.Append(axisName)
				.Append(')')
				.Append(AxisFallbacks.Initializer(neutral(axisName)))
				.AppendLine(";");
		}

		builder.Append(innerMemberIndent).AppendLine("public ImmutableArray<AxisBinding> All { get; }");
		builder.AppendLine();
		builder.Append(innerMemberIndent).AppendLine("public TypedAxisBindings()");
		builder.Append(innerMemberIndent).AppendLine("{");
		builder.Append(innerMemberIndent).Append("\tAll = [");
		builder.Append(string.Join(", ", device.Axes.Select(a => AxisPropertyName(a, axisPropertyNames))));
		builder.AppendLine("];");
		builder.Append(innerMemberIndent).AppendLine("}");

		if (device.Axes.Length > 0)
		{
			builder.AppendLine();
			builder.Append(innerMemberIndent).AppendLine("public AxisBinding this[Axis axis] => axis switch");
			builder.Append(innerMemberIndent).AppendLine("{");
			foreach (var axisName in device.Axes)
			{
				var propName = AxisPropertyName(axisName, axisPropertyNames);
				builder.Append(innerMemberIndent).Append("\tAxis.")
					.Append(axisName).Append(" => ").Append(propName).AppendLine(",");
			}

			builder.Append(innerMemberIndent)
				.AppendLine(
					"\t_ => throw new ArgumentOutOfRangeException(nameof(axis), $\"Axis {axis} is not defined for {DeviceName}.\")");
			builder.Append(innerMemberIndent).AppendLine("};");
		}

		builder.Append(innerIndent).AppendLine("}");

		if (device.ButtonCount > 0)
		{
			builder.AppendLine();
			builder.Append(innerIndent).AppendLine("public sealed record TypedButtonBindings");
			builder.Append(innerIndent).AppendLine("{");

			for (var btn = 1; btn <= device.ButtonCount; btn++)
			{
				var propName = buttonPropertyNames.GetValueOrDefault(btn, $"Btn{btn}");
				if (buttonPropertyNames.ContainsKey(btn))
				{
					builder.Append(innerMemberIndent).Append("/// <summary>Button ").Append(btn)
						.AppendLine("</summary>");
				}

				builder.Append(innerMemberIndent)
					.Append("public ButtonBinding ")
					.Append(propName)
					.Append(" { get; } = new(DeviceId, ")
					.Append(btn)
					.AppendLine(");");
			}

			builder.Append(innerMemberIndent).AppendLine("public ImmutableArray<ButtonBinding> All { get; }");
			builder.AppendLine();
			builder.Append(innerMemberIndent).AppendLine("public TypedButtonBindings()");
			builder.Append(innerMemberIndent).AppendLine("{");
			builder.Append(innerMemberIndent).Append("\tAll = [");
			builder.Append(string.Join(", ",
				Enumerable.Range(1, (int)device.ButtonCount)
					.Select(b => buttonPropertyNames.GetValueOrDefault(b, $"Btn{b}"))));
			builder.AppendLine("];");
			builder.Append(innerMemberIndent).AppendLine("}");
			builder.Append(innerIndent).AppendLine("}");
		}
		else
		{
			builder.AppendLine();
			builder.Append(innerIndent).AppendLine("public sealed record TypedButtonBindings");
			builder.Append(innerIndent).AppendLine("{");
			builder.Append(innerMemberIndent).AppendLine("public ImmutableArray<ButtonBinding> All { get; } = [];");
			builder.Append(innerIndent).AppendLine("}");
		}

		TypedHats.AppendTypes(builder, device.HatCount, innerIndent);
		builder.Append(classIndent).AppendLine("}");
	}

	private static void AppendTypedOutputDeviceClass(
		StringBuilder builder,
		string vjoyIdentifier,
		string vjoyOriginalName,
		ImmutableArray<Axis> axes,
		PooledDictionary<Axis, string> axisPropertyNames,
		uint buttonCount,
		PooledDictionary<int, string> buttonPropertyNames,
		uint hatCount,
		string indent,
		string memberIndent)
	{
		var innerIndent = memberIndent;
		var innerMemberIndent = memberIndent + "\t";

		builder.Append(indent).Append("public sealed record ").Append(vjoyIdentifier).Append(": IOutputDevice")
			.AppendLine();
		builder.Append(indent).AppendLine("{");

		builder.Append(innerIndent).Append("public const string DeviceName = DeviceNames.").Append(vjoyOriginalName)
			.AppendLine(";");
		builder.Append(innerIndent).Append("public const uint DeviceId = OutputDeviceIds.").Append(vjoyOriginalName)
			.AppendLine(";");
		builder.Append(innerIndent)
			.AppendLine("uint IOutputDevice.DeviceId => DeviceId;");

		builder.Append(innerIndent).AppendLine("public TypedAxisBindings Axes { get; } = new();");
		builder.Append(innerIndent).AppendLine("public TypedButtonBindings Buttons { get; } = new();");
		TypedHats.AppendProperty(builder, innerIndent);

		builder.AppendLine();
		builder.Append(innerIndent).AppendLine("public sealed record TypedAxisBindings");
		builder.Append(innerIndent).AppendLine("{");

		foreach (var axis in axes)
		{
			var propName = AxisPropertyName(axis, axisPropertyNames);
			if (propName != axis.ToStringFast())
			{
				builder.Append(innerMemberIndent).Append("/// <summary>").Append(axis).AppendLine("</summary>");
			}

			builder.Append(innerMemberIndent)
				.Append("public OutputAxisBinding ")
				.Append(propName)
				.Append(" { get; } = new(DeviceId, Axis.")
				.Append(axis)
				.AppendLine(");");
		}

		builder.Append(innerMemberIndent).AppendLine("public ImmutableArray<OutputAxisBinding> All { get; }");
		builder.AppendLine();
		builder.Append(innerMemberIndent).AppendLine("public TypedAxisBindings()");
		builder.Append(innerMemberIndent).AppendLine("{");
		builder.Append(innerMemberIndent).Append("\tAll = [");
		builder.Append(string.Join(", ", axes.Select(a => AxisPropertyName(a, axisPropertyNames))));
		builder.AppendLine("];");
		builder.Append(innerMemberIndent).AppendLine("}");

		if (axes.Length > 0)
		{
			builder.AppendLine();
			builder.Append(innerMemberIndent).AppendLine("public OutputAxisBinding this[Axis axis] => axis switch");
			builder.Append(innerMemberIndent).AppendLine("{");
			foreach (var axis in axes)
			{
				builder.Append(innerMemberIndent).Append("\tAxis.")
					.Append(axis).Append(" => ").Append(AxisPropertyName(axis, axisPropertyNames)).AppendLine(",");
			}

			builder.Append(innerMemberIndent)
				.AppendLine(
					"\t_ => throw new ArgumentOutOfRangeException(nameof(axis), $\"Axis {axis} is not defined for {DeviceName}.\")");
			builder.Append(innerMemberIndent).AppendLine("};");
		}

		builder.Append(innerIndent).AppendLine("}");

		if (buttonCount > 0)
		{
			builder.AppendLine();
			builder.Append(innerIndent).AppendLine("public sealed record TypedButtonBindings");
			builder.Append(innerIndent).AppendLine("{");

			for (var btn = 1; btn <= buttonCount; btn++)
			{
				var propName = buttonPropertyNames.GetValueOrDefault(btn, $"Btn{btn}");
				if (buttonPropertyNames.ContainsKey(btn))
				{
					builder.Append(innerMemberIndent).Append("/// <summary>Button ").Append(btn)
						.AppendLine("</summary>");
				}

				builder.Append(innerMemberIndent)
					.Append("public OutputButtonBinding ")
					.Append(propName)
					.Append(" { get; } = new(DeviceId, ")
					.Append(btn)
					.AppendLine(");");
			}

			builder.Append(innerMemberIndent).AppendLine("public ImmutableArray<OutputButtonBinding> All { get; }");
			builder.AppendLine();
			builder.Append(innerMemberIndent).AppendLine("public TypedButtonBindings()");
			builder.Append(innerMemberIndent).AppendLine("{");
			builder.Append(innerMemberIndent).Append("\tAll = [");
			builder.Append(string.Join(", ",
				Enumerable.Range(1, (int)buttonCount)
					.Select(b => buttonPropertyNames.GetValueOrDefault(b, $"Btn{b}"))));
			builder.AppendLine("];");
			builder.Append(innerMemberIndent).AppendLine("}");
			builder.Append(innerIndent).AppendLine("}");
		}
		else
		{
			builder.AppendLine();
			builder.Append(innerIndent).AppendLine("public sealed record TypedButtonBindings");
			builder.Append(innerIndent).AppendLine("{");
			builder.Append(innerMemberIndent)
				.AppendLine("public ImmutableArray<OutputButtonBinding> All { get; } = [];");
			builder.Append(innerIndent).AppendLine("}");
		}

		TypedHats.AppendTypes(builder, hatCount, innerIndent, isOutput: true);
		builder.Append(indent).AppendLine("}");
	}

	private static string[] GetDeviceIdentifiers(
		ImmutableArray<InputDeviceSnapshot> devices,
		List<string> baseNames,
		ImmutableArray<DeviceRename> deviceRenames)
	{
		var identifiers = new string[devices.Length];
		for (var i = 0; i < devices.Length; i++)
		{
			var rename = deviceRenames.FirstOrDefault(r =>
				// ReSharper disable AccessToModifiedClosure
				r.DeviceName == devices[i].ProductName || r.DeviceName == baseNames[i]);
			// ReSharper restore AccessToModifiedClosure
			identifiers[i] = rename.DeviceName is not null ? rename.NewName : baseNames[i];
		}

		return identifiers;
	}

	private static string GetOutputDeviceIdentifier(string baseName, ImmutableArray<DeviceRename> deviceRenames)
	{
		foreach (var rename in deviceRenames)
		{
			if (rename.DeviceName == baseName)
			{
				return rename.NewName;
			}
		}

		return baseName;
	}

	// vJoy slots all report the same product name ("vJoy Device"), so a vJoy identifier carries the
	// slot id — always, not only while several slots are configured. Adding a second slot must not
	// rename the first, and DeviceNames lists every slot as its own numbered constant even though
	// the values coincide: rename attributes are resolved by the referenced constant's name, not
	// its value. Other backends name each device per slot (uinput: "SharpSticks Virtual Joystick 3"),
	// so their product name is the identifier and coincides with the input-side loopback's.
	private static string GetOutputBaseName(OutputDeviceSnapshot device)
	{
		if (device.InputProductGuid != VirtualOutputProducts.VJoyProductGuid
		    && !string.IsNullOrEmpty(device.ProductName))
		{
			return ToIdentifier(device.ProductName);
		}

		return $"VJoyDevice{device.DeviceId}";
	}

	// Merges declared output devices with the platform-enumerated snapshots. A declaration for
	// an already-enumerated id widens that snapshot (union of axes, larger button count); a
	// declaration for an id the platform did not enumerate synthesizes a snapshot from the
	// declared capabilities. Each CodeName is appended as a VJoyDevice{id} rename (unless one is
	// already present) so the accessor is emitted under the code name.
	private static (ImmutableArray<OutputDeviceSnapshot> Outputs, ImmutableArray<DeviceRename> DeviceRenames)
		MergeOutputDeclarations(
			ImmutableArray<OutputDeviceSnapshot> enumerated,
			ImmutableArray<OutputDeviceDeclaration> declarations,
			ImmutableArray<DeviceRename> deviceRenames)
	{
		if (declarations.IsDefaultOrEmpty)
		{
			return (enumerated, deviceRenames);
		}

		var outputs = enumerated.IsDefault
			? ImmutableArray.CreateBuilder<OutputDeviceSnapshot>()
			: enumerated.ToBuilder();
		var renames = deviceRenames.IsDefault
			? ImmutableArray.CreateBuilder<DeviceRename>()
			: deviceRenames.ToBuilder();

		foreach (var declaration in declarations)
		{
			var index = -1;
			for (var i = 0; i < outputs.Count; i++)
			{
				if (outputs[i].DeviceId == declaration.DeviceId)
				{
					index = i;
					break;
				}
			}

			if (index >= 0)
			{
				var existing = outputs[index];
				outputs[index] = existing with
				{
					Axes = UnionAxes(existing.Axes, declaration.Axes),
					ButtonCount = Math.Max(existing.ButtonCount, declaration.ButtonCount),
					HatCount = Math.Max(existing.HatCount, declaration.HatCount),
				};
			}
			else
			{
				// Ask the platform for the identity this id will materialize as (name + input-side
				// product GUID), so a live loopback of it is recognized as the same device rather
				// than listed twice — and so the name matches the running device.
				outputs.Add(DeviceSnapshots.DescribeDeclaredOutput(
					declaration.DeviceId, declaration.Axes, declaration.ButtonCount) with { HatCount = declaration.HatCount });
			}

		}

		// Second pass, once the output set is final: map every CodeName onto its device's base
		// identifier. The merged snapshot carries the backend identity (product GUID and name) that
		// decides the identifier, which a bare declaration doesn't have.
		var merged = outputs.ToImmutable();
		foreach (var declaration in declarations)
		{
			if (string.IsNullOrEmpty(declaration.CodeName))
			{
				continue;
			}

			var device = merged.FirstOrDefault(o => o.DeviceId == declaration.DeviceId);
			var baseName = GetOutputBaseName(device);
			if (!renames.Any(r => r.DeviceName == baseName))
			{
				renames.Add(new DeviceRename(baseName, declaration.CodeName!));
			}
		}

		return (merged, renames.ToImmutable());
	}

	private static ImmutableArray<Axis> UnionAxes(ImmutableArray<Axis> first, ImmutableArray<Axis> second)
	{
		if (second.IsDefaultOrEmpty)
		{
			return first;
		}

		if (first.IsDefaultOrEmpty)
		{
			return second;
		}

		var builder = ImmutableArray.CreateBuilder<Axis>(first.Length + second.Length);
		using var seen = new PooledSet<Axis>();
		foreach (var axis in first)
		{
			if (seen.Add(axis))
			{
				builder.Add(axis);
			}
		}

		foreach (var axis in second)
		{
			if (seen.Add(axis))
			{
				builder.Add(axis);
			}
		}

		return builder.ToImmutable();
	}

	private static PooledDictionary<Axis, string> BuildAxisPropertyNames(
		string deviceProductName,
		string deviceBaseIdentifier,
		ImmutableArray<AxisRename> axisRenames,
		string? extraIdentifier = null)
	{
		var result = new PooledDictionary<Axis, string>(axisRenames.Length);
		foreach (var rename in axisRenames)
		{
			if (rename.DeviceName == deviceProductName || rename.DeviceName == deviceBaseIdentifier
			                                           || (extraIdentifier != null &&
			                                               rename.DeviceName == extraIdentifier))
			{
				result[rename.OriginalAxis] = rename.NewPropertyName;
			}
		}

		return result;
	}

	private static string AxisPropertyName(Axis axisName, PooledDictionary<Axis, string> axisPropertyNames) =>
		axisPropertyNames.GetValueOrDefault(axisName, axisName.ToStringFast());

	private static PooledDictionary<int, string> BuildButtonPropertyNames(
		string deviceProductName,
		string deviceBaseIdentifier,
		ImmutableArray<ButtonRename> buttonRenames,
		string? extraIdentifier = null)
	{
		var result = new PooledDictionary<int, string>(buttonRenames.Length);
		foreach (var rename in buttonRenames)
		{
			if (rename.DeviceName == deviceProductName || rename.DeviceName == deviceBaseIdentifier
			                                           || (extraIdentifier != null &&
			                                               rename.DeviceName == extraIdentifier))
			{
				result[rename.Button] = rename.NewPropertyName;
			}
		}

		return result;
	}

	private static ImmutableArray<ButtonRename> GetButtonRenames(IEnumerable<AttributeData> attributes)
	{
		var builder = ImmutableArray.CreateBuilder<ButtonRename>();
		foreach (var attr in attributes)
		{
			if (attr.AttributeClass?.ToDisplayString() != RenameButtonAttributeMetadataName)
			{
				continue;
			}

			if (attr.ApplicationSyntaxReference?.GetSyntax() is not AttributeSyntax { ArgumentList: { } argList }
			    || argList.Arguments.Count != 3)
			{
				continue;
			}

			var deviceName = GetStringFromExpression(argList.Arguments[0].Expression, attr, 0);
			if (deviceName is null)
			{
				continue;
			}

			var buttonNumber = attr.ConstructorArguments.Length > 1
				? GetTypedConstantInt32(attr.ConstructorArguments[1], -1)
				: GetInt32FromExpression(argList.Arguments[1].Expression);
			if (buttonNumber < 1)
			{
				continue;
			}

			var newName = GetStringFromExpression(argList.Arguments[2].Expression, attr, 2);
			if (newName is null)
			{
				continue;
			}

			builder.Add(new(deviceName, buttonNumber, newName));
		}

		return builder.ToImmutable();
	}

	private static int GetInt32FromExpression(ExpressionSyntax expr)
	{
		if (expr is LiteralExpressionSyntax { Token.Value: int i })
		{
			return i;
		}

		return -1;
	}

	private static ImmutableArray<OutputDeviceDeclaration> GetOutputDevices(IEnumerable<AttributeData> attributes)
	{
		var builder = ImmutableArray.CreateBuilder<OutputDeviceDeclaration>();
		foreach (var attr in attributes)
		{
			if (attr.AttributeClass?.ToDisplayString() != OutputDeviceAttributeMetadataName
			    || attr.ConstructorArguments.Length < 1)
			{
				continue;
			}

			var deviceId = (uint)GetTypedConstantInt32(attr.ConstructorArguments[0], 0);
			if (deviceId == 0)
			{
				continue;
			}

			string? codeName = null;
			uint buttons = 0;
			uint capacity = 0;
			uint hats = 0;
			var axes = ImmutableArray<Axis>.Empty;
			foreach (var named in attr.NamedArguments)
			{
				switch (named.Key)
				{
					case nameof(OutputDeviceDeclaration.CodeName):
						codeName = named.Value.Value as string;
						break;
					case "Buttons":
						buttons = (uint)GetTypedConstantInt32(named.Value, 0);
						break;
					case "Hats":
						hats = (uint)Math.Clamp(GetTypedConstantInt32(named.Value, 0), 0, HatStates.MaxHats);
						break;
					case "ButtonCapacity":
						capacity = (uint)GetTypedConstantInt32(named.Value, 0);
						break;
					case nameof(OutputDeviceDeclaration.Axes):
						axes = ReadAxisArray(named.Value);
						break;
				}
			}

			// A preset tier (ButtonCapacity) wins over a raw Buttons count when set (non-None).
			var buttonCount = capacity != 0 ? capacity : buttons;
			builder.Add(new(deviceId, codeName, axes, buttonCount) { HatCount = hats });
		}

		return builder.ToImmutable();
	}

	private static ImmutableArray<Axis> ReadAxisArray(TypedConstant value)
	{
		if (value.Kind != TypedConstantKind.Array || value.Values.IsDefaultOrEmpty)
		{
			return ImmutableArray<Axis>.Empty;
		}

		var builder = ImmutableArray.CreateBuilder<Axis>(value.Values.Length);
		foreach (var element in value.Values)
		{
			if (GetAxis(GetTypedConstantInt32(element, -1)) is { } axis)
			{
				builder.Add(axis);
			}
		}

		return builder.ToImmutable();
	}

	private static ImmutableArray<DeviceRename> GetDeviceRenames(IEnumerable<AttributeData> attributes)
	{
		var builder = ImmutableArray.CreateBuilder<DeviceRename>();
		foreach (var attr in attributes)
		{
			if (attr.AttributeClass?.ToDisplayString() != RenameDeviceAttributeMetadataName)
			{
				continue;
			}

			if (attr.ApplicationSyntaxReference?.GetSyntax() is not AttributeSyntax { ArgumentList: { } argList }
			    || argList.Arguments.Count != 2)
			{
				continue;
			}

			var deviceName = GetStringFromExpression(argList.Arguments[0].Expression, attr, 0);
			var newName = GetStringFromExpression(argList.Arguments[1].Expression, attr, 1);
			if (deviceName is null || newName is null)
			{
				continue;
			}

			builder.Add(new(deviceName, newName));
		}

		return builder.ToImmutable();
	}

	private static ImmutableArray<AxisRename> GetAxisRenames(IEnumerable<AttributeData> attributes)
	{
		var builder = ImmutableArray.CreateBuilder<AxisRename>();
		foreach (var attr in attributes)
		{
			if (attr.AttributeClass?.ToDisplayString() != RenameAxisAttributeMetadataName)
			{
				continue;
			}

			if (attr.ApplicationSyntaxReference?.GetSyntax() is not AttributeSyntax { ArgumentList: { } argList }
			    || argList.Arguments.Count(static argument => argument.NameEquals is null) != 3)
			{
				continue;
			}

			var deviceName = GetStringFromExpression(argList.Arguments[0].Expression, attr, 0);
			if (deviceName is null)
			{
				continue;
			}

			var axisName = GetAxisFromExpression(argList.Arguments[1].Expression, attr, 1);
			if (axisName is null)
			{
				continue;
			}

			var newName = GetStringFromExpression(argList.Arguments[2].Expression, attr, 2);
			if (newName is null)
			{
				continue;
			}

			builder.Add(new(deviceName, axisName.Value, newName));
		}

		return builder.ToImmutable();
	}

	// Extracts a string value from an attribute argument expression.
	// Prefers the semantically-bound value; falls back to the rightmost identifier in a member
	// access for references to generated constants that don't exist in the model yet
	// (e.g. Devices.DeviceNames.LeftVpcStickWarBRD → "LeftVpcStickWarBRD").
	private static string? GetStringFromExpression(ExpressionSyntax expr, AttributeData attr, int index)
	{
		// Syntax-form first. A const reference like `DeviceNames.VJoyDevice1` and a literal
		// `"vJoy Device"` would both have the same compile-time string Value ("vJoy Device"),
		// so two distinct const symbols (VJoyDevice1, VJoyDevice2) referring to devices with
		// duplicate product names would be indistinguishable if we used the value. The symbol
		// identifier ("VJoyDevice1") IS the disambiguator — that's why the generator emits
		// numbered constants in the first place.
		switch (expr)
		{
			case LiteralExpressionSyntax { Token.Value: string literalStr }:
				return literalStr;
			case MemberAccessExpressionSyntax memberAccess:
				return memberAccess.Name.Identifier.ValueText;
			case IdentifierNameSyntax identifier:
				return identifier.Identifier.ValueText;
		}

		// Fallback: the argument is a more complex expression (e.g. ternary, method call)
		// that the C# compiler still resolved to a constant string. Use the value, accepting
		// that we lose disambiguation in that case.
		if (attr.ConstructorArguments.Length > index &&
		    attr.ConstructorArguments[index].Value is string str)
		{
			return str;
		}

		return null;
	}

	private static Axis? GetAxis(int value) => value switch
	{
		< 0 => null,
		_ => (Axis)value,
	};

	private static Axis? GetAxisFromExpression(ExpressionSyntax expr, AttributeData attr, int index)
	{
		if (attr.ConstructorArguments.Length > index)
		{
			var value = GetTypedConstantInt32(attr.ConstructorArguments[index], -1);
			if (value >= 0)
			{
				return GetAxis(value);
			}
		}

		// Fall back to syntax: Axis.Slider1 → parse enum member name
		if (expr is MemberAccessExpressionSyntax memberAccess
		    && Enum.TryParse<Axis>(memberAccess.Name.Identifier.ValueText, out var axis))
		{
			return axis;
		}

		return null;
	}

	private static bool HasLevel(GenerateDeviceInfosLevels levels, GenerateDeviceInfosLevels level) =>
		(levels & level) == level;

	private static void AppendSeparator(StringBuilder builder, ref bool wroteMember)
	{
		if (wroteMember)
		{
			builder.AppendLine();
		}

		wroteMember = true;
	}

	private static List<string> GetDirectInputDeviceConstantNames(
		ImmutableArray<InputDeviceSnapshot> devices,
		ImmutableArray<OutputDeviceSnapshot> outputDevices)
	{
		var baseNames = devices.Select(static device => ToIdentifier(device.ProductName)).ToArray();
		var counts = baseNames
			.GroupBy(static name => name, StringComparer.Ordinal)
			.ToDictionary(static group => group.Key, static group => group.Count(), StringComparer.Ordinal);

		// Base identifiers of output devices (e.g. "VJoyDevice" from "VJoyDevice1")
		// — DirectInput devices sharing this base are always numbered even when count == 1, so the
		// vJoy shadow input aligns with the output id. Outputs identified by their product name
		// (uinput) don't drive this; their loopback already matches by name.
		using var outputBaseNames = new PooledSet<string>(StringComparer.Ordinal);
		foreach (var od in outputDevices)
		{
			var id = GetOutputBaseName(od);
			var end = id.Length - 1;
			while (end >= 0 && char.IsDigit(id[end])) end--;
			outputBaseNames.Add(id.Substring(0, end + 1));
		}

		using var usedNames = new PooledSet<string>(StringComparer.Ordinal);
		using var groupCounters = new PooledDictionary<string, int>(StringComparer.Ordinal);
		var names = new List<string>(devices.Length);

		for (var index = 0; index < devices.Length; index++)
		{
			var name = baseNames[index];
			if (counts[name] > 1 || outputBaseNames.Contains(name))
			{
				var counter = groupCounters.GetValueOrDefault(name, 0);

				groupCounters[name] = ++counter;
				name += counter;
			}

			var uniqueName = name;
			var suffix = 2;
			while (!usedNames.Add(uniqueName))
			{
				uniqueName = name + suffix;
				suffix++;
			}

			names.Add(uniqueName);
		}

		return names;
	}

	private static GenerateDeviceInfosLevels GetDeviceInfoLevels(IEnumerable<AttributeData> attributes)
	{
		var attribute = attributes.FirstOrDefault(static data =>
			data.AttributeClass?.ToDisplayString() == GenerateDeviceInfosAttributeMetadataName);

		if (attribute is null)
		{
			return GenerateDeviceInfosLevelsDefault;
		}

		if (attribute.ConstructorArguments.Length > 0)
		{
			return (GenerateDeviceInfosLevels)GetTypedConstantInt32(attribute.ConstructorArguments[0],
				(int)GenerateDeviceInfosLevelsDefault);
		}

		foreach (var namedArgument in attribute.NamedArguments)
		{
			if (namedArgument.Key == "Levels")
			{
				return (GenerateDeviceInfosLevels)GetTypedConstantInt32(namedArgument.Value,
					(int)GenerateDeviceInfosLevelsDefault);
			}
		}

		return GenerateDeviceInfosLevelsDefault;
	}

	private static int GetTypedConstantInt32(TypedConstant value, int fallback)
	{
		if (value.Value is null)
		{
			return fallback;
		}

		return value.Value is int intValue
			? intValue
			: Convert.ToInt32(value.Value);
	}

	private static ImmutableArray<DeviceInfoTarget> CoalesceTargets(ImmutableArray<DeviceInfoTarget> targets)
	{
		using var byType = new PooledDictionary<string, DeviceInfoTarget>();

		foreach (var target in targets)
		{
			var key = target.DeviceType.FullyQualifiedDisplayString;
			if (byType.TryGetValue(key, out var existing))
			{
				byType[key] = new(
					target.DeviceType,
					null,
					existing.Levels | target.Levels,
					existing.DeviceRenames.IsDefaultOrEmpty ? target.DeviceRenames : existing.DeviceRenames,
					existing.AxisRenames.IsDefaultOrEmpty ? target.AxisRenames : existing.AxisRenames,
					existing.ButtonRenames.IsDefaultOrEmpty ? target.ButtonRenames : existing.ButtonRenames,
					existing.OutputDevices.IsDefaultOrEmpty ? target.OutputDevices : existing.OutputDevices)
				{
					Neutral = (existing.Neutral.Fallbacks.IsEmpty ? target.Neutral.Fallbacks : existing.Neutral.Fallbacks,
						existing.Neutral.Problems.AddRange(target.Neutral.Problems)),
				};
			}
			else
			{
				byType[key] = target;
			}
		}

		var result = ImmutableArray.CreateBuilder<DeviceInfoTarget>(byType.Count);
		foreach (var value in byType.Values)
		{
			result.Add(value);
		}

		return result.MoveToImmutable();
	}

	private static string ToIdentifier(string value)
	{
		var builder = new StringBuilder();
		var word = new StringBuilder();

		foreach (var character in value)
		{
			if (char.IsLetterOrDigit(character))
			{
				word.Append(character);
				continue;
			}

			AppendWord(builder, word);
		}

		AppendWord(builder, word);

		if (builder.Length == 0)
		{
			builder.Append("Device");
		}

		if (char.IsDigit(builder[0]))
		{
			builder.Insert(0, "Device");
		}

		var identifier = builder.ToString();
		return SyntaxFacts.GetKeywordKind(identifier) == SyntaxKind.None
			? identifier
			: "Device" + identifier;
	}

	private static void AppendWord(StringBuilder builder, StringBuilder word)
	{
		if (word.Length == 0)
		{
			return;
		}

		var allUpper = true;
		for (var index = 0; index < word.Length; index++)
		{
			if (char.IsLetter(word[index]) && char.IsLower(word[index]))
			{
				allUpper = false;
				break;
			}
		}

		builder.Append(char.ToUpperInvariant(word[0]));
		for (var index = 1; index < word.Length; index++)
		{
			builder.Append(allUpper ? char.ToLowerInvariant(word[index]) : word[index]);
		}

		word.Clear();
	}

	private static ImmutableArray<DeviceContainingType> GetContainingTypeChain(INamedTypeSymbol target)
	{
		var builder = ImmutableArray.CreateBuilder<DeviceContainingType>();
		for (var current = target; current is not null; current = current.ContainingType)
		{
			builder.Add(new()
			{
				// Only the target itself may get promoted to static; outer
				// types are entirely the user's business.
				IsStatic = ReferenceEquals(current, target) ? ShouldEmitStatic(current) : current.IsStatic,
				IsNested = true,
				IsPartial = IsPartial(current),
				Accessibility = current.DeclaredAccessibility,
				Name = current.Name,
				TypeKind = GetDeviceTypeKind(current),
				ClrTypeKind = current.TypeKind,
				TypeDeclaration = GetTypeDeclaration(current),
			});
		}

		builder.Reverse();
		return builder.ToImmutable();
	}

	// A bare `partial class Devices;` marker gets its generated counterpart
	// declared `static` (any part with `static` makes the merged type static).
	// The promotion only applies to a plain class the user clearly isn't
	// shaping themselves: an explicit abstract/sealed/record declaration, a
	// base type, an interface, or any instance member opts out and the
	// user's modifiers are mirrored as before.
	private static bool ShouldEmitStatic(INamedTypeSymbol target) =>
		target.IsStatic
		|| (
			target is
			{
				TypeKind: TypeKind.Class,
				IsRecord: false,
				IsAbstract: false,
				IsSealed: false,
				BaseType.SpecialType: SpecialType.System_Object,
				AllInterfaces.IsEmpty: true,
			}
			&& HasOnlyStaticOrTypeMembers(target));

	private static bool HasOnlyStaticOrTypeMembers(INamedTypeSymbol target) =>
		target.GetMembers().All(static member =>
			member.IsStatic
			|| member is INamedTypeSymbol
			|| member is IMethodSymbol { MethodKind: MethodKind.Constructor, IsImplicitlyDeclared: true });

	private static bool IsPartial(INamedTypeSymbol target)
	{
		return target.DeclaringSyntaxReferences
			.Select(static syntaxReference => syntaxReference.GetSyntax())
			.OfType<TypeDeclarationSyntax>()
			.Any(static declaration => declaration.Modifiers.Any(SyntaxKind.PartialKeyword));
	}

	private static string GetDeviceInfosHintName(DeviceType target)
	{
		var displayName = target.FullyQualifiedDisplayString;
		var builder = new StringBuilder(displayName.Length);

		foreach (var character in displayName)
		{
			builder.Append(char.IsLetterOrDigit(character) ? character : '_');
		}

		return builder + ".DeviceInfos.g.cs";
	}

	private static string GetAccessibility(Accessibility declaredAccessibility) =>
		declaredAccessibility switch
		{
			Accessibility.Public => "public",
			Accessibility.Protected => "protected",
			Accessibility.Internal => "internal",
			Accessibility.ProtectedOrInternal => "protected internal",
			Accessibility.ProtectedAndInternal => "private protected",
			Accessibility.Private => "private",
			_ => "internal",
		};

	private static DeviceTypeKind GetDeviceTypeKind(INamedTypeSymbol symbol) =>
		symbol switch
		{
			{ IsRecord: true, TypeKind: TypeKind.Struct } => DeviceTypeKind.RecordStruct,
			{ IsRecord: true } => DeviceTypeKind.Record,
			{ TypeKind: TypeKind.Struct } => DeviceTypeKind.Struct,
			_ => DeviceTypeKind.Class,
		};

	private static string GetTypeKindCode(DeviceTypeKind symbol) =>
		symbol switch
		{
			DeviceTypeKind.Class => "class",
			DeviceTypeKind.Record => "record",
			DeviceTypeKind.RecordStruct => "record struct",
			DeviceTypeKind.Struct => "struct",
			_ => throw new ArgumentOutOfRangeException(nameof(symbol), symbol, null),
		};

	private static string GetTypeDeclaration(INamedTypeSymbol symbol)
	{
		if (symbol.TypeParameters.Length == 0)
		{
			return symbol.Name;
		}

		return symbol.Name + "<" + string.Join(", ", symbol.TypeParameters.Select(static parameter => parameter.Name)) +
		       ">";
	}

	private enum DeviceTypeKind
	{
		Class,
		Struct,
		Record,
		RecordStruct,
	}

	abstract record BaseDeviceType
	{
		public required string Name { get; init; }
		public required bool IsStatic { get; init; }

		// ReSharper disable once MemberHidesStaticFromOuterClass
		public required bool IsNested { get; init; }

		// ReSharper disable once MemberHidesStaticFromOuterClass
		public required bool IsPartial { get; init; }
		public required Accessibility Accessibility { get; init; }
		public required DeviceTypeKind TypeKind { get; init; }
		public required TypeKind ClrTypeKind { get; init; }
		public required string TypeDeclaration { get; init; }

		public override int GetHashCode()
		{
			var hc = new HashCode();
			AddToHashCode(ref hc);
			return hc.ToHashCode();
		}

		protected virtual void AddToHashCode(ref HashCode hashCode)
		{
			hashCode.Add(Name);
			hashCode.Add(IsNested);
			hashCode.Add(IsStatic);
			hashCode.Add(IsPartial);
			hashCode.Add(Accessibility);
			hashCode.Add(TypeKind);
			hashCode.Add(ClrTypeKind);
			hashCode.Add(TypeDeclaration);
		}
	}

	sealed record DeviceContainingType : BaseDeviceType;

	sealed record DeviceType : BaseDeviceType
	{
		public static DeviceType FromNameTypeSymbol(INamedTypeSymbol typeSymbol)
		{
			return new()
			{
				Name = typeSymbol.Name,
				IsNested = typeSymbol.ContainingType is not null,
				IsStatic = ShouldEmitStatic(typeSymbol),
				IsPartial = IsPartial(typeSymbol),
				FullyQualifiedDisplayString = typeSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
				DisplayString = typeSymbol.ToDisplayString(),
				Accessibility = typeSymbol.DeclaredAccessibility,
				Namespace = typeSymbol.ContainingNamespace.IsGlobalNamespace
					? null
					: typeSymbol.ContainingNamespace.ToDisplayString(),
				TypeKind = GetDeviceTypeKind(typeSymbol),
				ClrTypeKind = typeSymbol.TypeKind,
				TypeDeclaration = GetTypeDeclaration(typeSymbol),
				ContainingTypes = GetContainingTypeChain(typeSymbol),
			};
		}

		public required string? Namespace { get; init; }
		public required string FullyQualifiedDisplayString { get; init; }
		public required string DisplayString { get; init; }

		// ReSharper disable once TypeWithSuspiciousEqualityIsUsedInRecord.Local
		public required ImmutableArray<DeviceContainingType> ContainingTypes { get; init; }

#pragma warning disable CS8851 // Record defines 'Equals' but not 'GetHashCode'.
		public bool Equals(DeviceType? other)
#pragma warning restore CS8851 // Record defines 'Equals' but not 'GetHashCode'.
		{
			if (other is null)
			{
				return false;
			}

			if (ReferenceEquals(this, other))
			{
				return true;
			}

			return base.Equals(other) &&
			       Namespace == other.Namespace &&
			       ContainingTypes.SequenceEqual(other.ContainingTypes);
		}

		protected override void AddToHashCode(ref HashCode hashCode)
		{
			base.AddToHashCode(ref hashCode);
			hashCode.Add(Namespace);
			hashCode.Add(ContainingTypes.Length);
		}
	}

	private readonly record struct DeviceInfoTarget
	{
		public DeviceInfoTarget(DeviceType DeviceType,
			Location? firstLocation,
			GenerateDeviceInfosLevels Levels,
			ImmutableArray<DeviceRename> DeviceRenames,
			ImmutableArray<AxisRename> AxisRenames,
			ImmutableArray<ButtonRename> ButtonRenames,
			ImmutableArray<OutputDeviceDeclaration> OutputDevices)
		{
			this.DeviceType = DeviceType;
			FirstLocation = firstLocation;
			this.Levels = Levels;
			this.DeviceRenames = DeviceRenames;
			this.AxisRenames = AxisRenames;
			this.ButtonRenames = ButtonRenames;
			this.OutputDevices = OutputDevices;
		}


		public bool Equals(DeviceInfoTarget other) =>
			Levels == other.Levels
			&& DeviceType.Equals(other.DeviceType)
			&& GetLocationTuple(FirstLocation).Equals(GetLocationTuple(other.FirstLocation))
			&& DeviceRenames.SequenceEqual(other.DeviceRenames)
			&& AxisRenames.SequenceEqual(other.AxisRenames)
			&& ButtonRenames.SequenceEqual(other.ButtonRenames)
			&& Neutral.Fallbacks.SequenceEqual(other.Neutral.Fallbacks)
			&& Neutral.Problems.SequenceEqual(other.Neutral.Problems)
			&& OutputDevices.SequenceEqual(other.OutputDevices);

		private static (int? Start, bool? IsInSource, string? FilePath) GetLocationTuple(Location? location) => (
			location?.SourceSpan.Start,
			location?.IsInSource,
			location?.SourceTree?.FilePath);

		public override int GetHashCode()
		{
			var hc = new HashCode();
			hc.Add(Levels);
			hc.Add(DeviceType);
			hc.Add(DeviceRenames.Length);
			hc.Add(AxisRenames.Length);
			hc.Add(ButtonRenames.Length);
			hc.Add(OutputDevices.Length);
			return hc.ToHashCode();
		}

		public DeviceType DeviceType { get; init; }
		public Location? FirstLocation { get; init; }
		public GenerateDeviceInfosLevels Levels { get; init; }
		public ImmutableArray<DeviceRename> DeviceRenames { get; init; }
		public ImmutableArray<AxisRename> AxisRenames { get; init; }
		public ImmutableArray<ButtonRename> ButtonRenames { get; init; }
		public ImmutableArray<OutputDeviceDeclaration> OutputDevices { get; init; }
		public (ImmutableArray<AxisFallback> Fallbacks, ImmutableArray<AxisFallbacks.FallbackProblem> Problems) Neutral { get; init; } = ([], []);
	}


	private readonly record struct DeviceRename(string DeviceName, string NewName);

	private readonly record struct AxisRename(string DeviceName, Axis OriginalAxis, string NewPropertyName);

	private readonly record struct ButtonRename(string DeviceName, int Button, string NewPropertyName);

	// A [OutputDevice] declaration. Axes carries an ImmutableArray, so equality is spelled out
	// to compare the axes by value — the default record-struct equality would compare the array
	// by reference and break the incremental cache.
	private readonly record struct OutputDeviceDeclaration(
		uint DeviceId, string? CodeName, ImmutableArray<Axis> Axes, uint ButtonCount)
	{
		public uint HatCount { get; init; }

		public bool Equals(OutputDeviceDeclaration other) =>
			DeviceId == other.DeviceId
			&& HatCount == other.HatCount
			&& CodeName == other.CodeName
			&& ButtonCount == other.ButtonCount
			&& Axes.SequenceEqual(other.Axes);

		public override int GetHashCode()
		{
			var hc = new HashCode();
			hc.Add(DeviceId);
			hc.Add(CodeName);
			hc.Add(ButtonCount);
			hc.Add(Axes.Length);
			return hc.ToHashCode();
		}
	}
}