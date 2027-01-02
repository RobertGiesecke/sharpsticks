using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace SharpSticks.Tests;

/// <summary>
/// Compiles the text of a script and runs it up to where it would start its profile. The call that starts it and the
/// lists of declared devices are replaced, so it reaches neither a device nor the other tests.
/// </summary>
internal sealed record CompiledScript
{
	private const string Host =
		"""
		global using System;
		global using System.Collections.Generic;
		global using System.Linq;
		global using System.Threading;
		global using SharpSticks.Config;
		global using SharpSticks.InputAbstractions;
		global using SharpSticks.InputSynthesis;
		global using SharpSticks.OutputAbstractions;
		global using SharpSticks.Shared;
		global using static SharpSticks.InputAbstractions.Macros;
		global using static Host;
		global using DeclaredInputDevices = Inputs;
		global using DeclaredOutputDevices = Outputs;
		using System.Collections.Immutable;

		public static class Inputs
		{
			public static List<(int, string, Guid, Guid)> All = [];
			public static DeclaredInputDevice Register(int id, string name, Guid product, Guid instance)
			{
				All.Add((id, name, product, instance));
				return new() { DeviceId = id, Identity = new() { ProductName = name, ProductGuid = product, InstanceGuid = instance } };
			}
		}

		public static class Outputs
		{
			public static List<(uint, uint, string)> All = [];
			public static DeclaredOutputDevice Register(uint id, uint buttons, ImmutableArray<Axis> axes, uint hatCount = 0)
			{
				All.Add((id, buttons, string.Join(",", axes)));
				return new(id, buttons, axes) { HatCount = hatCount };
			}
		}

		public static class Host
		{
			public static Options? Started;
			public static void BuildAndRunAsConsole(Options options) => Started = options;

			public sealed record Options
			{
				public required string Name { get; init; }
				public ImmutableArray<IConfigurableRoute> Routes { get; init; } = [];
				public ImmutableArray<Layer> Layers { get; init; } = [];
				public Layer? MainLayer { get; init; }
				public ImmutableArray<ReadBackControl> ReadBack { get; init; } = [];
				public ImmutableArray<OutputRules> Outputs { get; init; } = [];
				public ImmutableArray<PausedAxisOutput> WhilePaused { get; init; } = [];
				public ImmutableArray<SmoothedAxisOutput> SmoothedOutputs { get; init; } = [];
				public ImmutableArray<SharedSettings> Defaults { get; init; } = [];
				public SettingsOfThisPc? DefaultsOfThisPc { get; init; }
				public LayerReference? StartLayer { get; init; }
				public ILastLayer? LastLayer { get; init; }
				public IButtonSource? PauseWhilePressed { get; init; }
				public ImmutableArray<IProfileCompanion> Companions { get; init; } = [];
				public ImmutableArray<StartAxisOutput> AtStart { get; init; } = [];
			}
		}
		""";

	private static readonly ImmutableArray<MetadataReference> References =
	[
		..((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
			.Where(static path => !Path.GetFileName(path).StartsWith("SharpSticks.Tests", StringComparison.Ordinal))
			.Select(static path => MetadataReference.CreateFromFile(path)),
	];

	public required string Name { get; init; }
	public required ImmutableArray<IConfigurableRoute> Routes { get; init; }
	public required ImmutableArray<Layer> Layers { get; init; }
	public required Layer? MainLayer { get; init; }
	public required ImmutableArray<ReadBackControl> ReadBack { get; init; }
	public required ImmutableArray<OutputRules> Shown { get; init; }
	public required ImmutableArray<PausedAxisOutput> WhilePaused { get; init; }
	public required ImmutableArray<SmoothedAxisOutput> SmoothedOutputs { get; init; }
	public required ImmutableArray<SharedSettings> Defaults { get; init; }
	public required SettingsOfThisPc? DefaultsOfThisPc { get; init; }
	public required LayerReference? StartLayer { get; init; }
	public required ILastLayer? LastLayer { get; init; }
	public required IButtonSource? PauseWhilePressed { get; init; }
	public required ImmutableArray<IProfileCompanion> Companions { get; init; }
	public required ImmutableArray<StartAxisOutput> AtStart { get; init; }
	public required List<(int Id, string Name, Guid Product, Guid Instance)> Inputs { get; init; }
	public required List<(uint Id, uint Buttons, string Axes)> Outputs { get; init; }

	/// <param name="script">The text of the script.</param>
	/// <param name="types">Classes that somebody has to add to it.</param>
	public static CompiledScript Run(string script, string types = "")
	{
		// Without the feature, the lines for packages are errors.
		var options = new CSharpParseOptions(LanguageVersion.Preview).WithFeatures([new("FileBasedProgram", "true")]);
		var cancellation = TestContext.Current.CancellationToken;
		var compilation = CSharpCompilation.Create("script" + Guid.NewGuid().ToString("N"),
			[
				CSharpSyntaxTree.ParseText(script, options, "script.cs", cancellationToken: cancellation),
				CSharpSyntaxTree.ParseText(Host, options, "host.cs", cancellationToken: cancellation),
				CSharpSyntaxTree.ParseText(types, options, "types.cs", cancellationToken: cancellation),
			],
			References, new(OutputKind.ConsoleApplication, nullableContextOptions: NullableContextOptions.Enable));
		using var file = new MemoryStream();
		var result = compilation.Emit(file, cancellationToken: cancellation);
		Assert.True(result.Success, string.Join("\n", result.Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)) + "\n\n" + script);

		var assembly = Assembly.Load(file.ToArray());
		assembly.EntryPoint!.Invoke(null, assembly.EntryPoint.GetParameters().Length == 0 ? null : [Array.Empty<string>()]);
		var started = Field("Host", "Started") ?? throw new InvalidOperationException("The script did not start its profile.");
		return new()
		{
			Name = Property<string>("Name")!,
			Routes = Property<ImmutableArray<IConfigurableRoute>>("Routes"),
			Layers = Property<ImmutableArray<Layer>>("Layers"),
			MainLayer = Property<Layer>("MainLayer"),
			ReadBack = Property<ImmutableArray<ReadBackControl>>("ReadBack"),
			Shown = Property<ImmutableArray<OutputRules>>("Outputs"),
			WhilePaused = Property<ImmutableArray<PausedAxisOutput>>("WhilePaused"),
			SmoothedOutputs = Property<ImmutableArray<SmoothedAxisOutput>>("SmoothedOutputs"),
			Defaults = Property<ImmutableArray<SharedSettings>>("Defaults"),
			DefaultsOfThisPc = Property<SettingsOfThisPc>("DefaultsOfThisPc"),
			StartLayer = Property<LayerReference?>("StartLayer"),
			LastLayer = Property<ILastLayer>("LastLayer"),
			PauseWhilePressed = Property<IButtonSource>("PauseWhilePressed"),
			Companions = Property<ImmutableArray<IProfileCompanion>>("Companions"),
			AtStart = Property<ImmutableArray<StartAxisOutput>>("AtStart"),
			Inputs = (List<(int, string, Guid, Guid)>)Field("Inputs", "All")!,
			Outputs = (List<(uint, uint, string)>)Field("Outputs", "All")!,
		};

		object? Field(string type, string name) => assembly.GetType(type)!.GetField(name)!.GetValue(null);
		T? Property<T>(string name) => (T?)started.GetType().GetProperty(name)!.GetValue(started);
	}
}
