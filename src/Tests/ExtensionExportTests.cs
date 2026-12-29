using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SharpSticks.Generators.CustomTypes;

namespace SharpSticks.Tests;

/// <summary>[assembly: GenerateExtensionExport], with real assemblies that reference each other.</summary>
public sealed partial class ExtensionExportTests
{
	private const string Export = "[assembly: GenerateExtensionExport]\n";

	private static readonly ImmutableArray<MetadataReference> Library =
	[
		..((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
			.Where(static path => !Path.GetFileName(path).StartsWith("SharpSticks.Tests", StringComparison.Ordinal))
			.Select(static path => MetadataReference.CreateFromFile(path)),
	];

	/// <summary>A compiled assembly, with everything it references.</summary>
	private sealed record Built(string Name, ImmutableArray<byte> Image, ImmutableArray<Built> References, ImmutableArray<Diagnostic> Problems, string Code)
	{
		public IEnumerable<Built> WithReferences => References.SelectMany(static reference => reference.WithReferences).Append(this).DistinctBy(static built => built.Name);
	}

	private static string Modifier(string key, string type, string settings = "", string access = "public") =>
		$$"""
		[DeriveConfig("{{key}}")]
		{{access}} sealed record {{type}} : IAxisModifier
		{
			{{settings}}
			public void FillDevices(ICollection<int> deviceIds) { }
			public IRuntimeAxisModifier CreateModifierRuntimeContext<T>(IRuntimeContext<T> context) where T : JoystickDevice => null!;
		}

		""";

	private static Built Build(string name, string code, ImmutableArray<Built> references = default, bool withGenerator = true)
	{
		var cancellation = TestContext.Current.CancellationToken;
		references = references.IsDefault ? [] : references;
		Compilation compilation = CSharpCompilation.Create(name,
			[
				CSharpSyntaxTree.ParseText("using System; using System.Collections.Generic; using SharpSticks.InputAbstractions;\n" + code,
					new(LanguageVersion.Preview), "code.cs", cancellationToken: cancellation),
			],
			[
				..Library,
				..references.SelectMany(static reference => reference.WithReferences).DistinctBy(static built => built.Name)
					.Select(static built => MetadataReference.CreateFromImage(built.Image)),
			],
			new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
		ImmutableArray<Diagnostic> problems = [];
		var generated = "";
		if (withGenerator)
		{
			var result = CSharpGeneratorDriver.Create([new CustomTypesGenerator().AsSourceGenerator()], parseOptions: new(LanguageVersion.Preview))
				.RunGeneratorsAndUpdateCompilation(compilation, out compilation, out _, cancellation).GetRunResult();
			Assert.Null(Assert.Single(result.Results).Exception);
			problems = result.Diagnostics;
			generated = result.GeneratedTrees.SingleOrDefault()?.ToString() ?? "";
		}

		using var image = new MemoryStream();
		var emitted = compilation.Emit(image, cancellationToken: cancellation);
		Assert.Empty(emitted.Diagnostics.Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
		return new(name, [..image.ToArray()], references, problems, generated);
	}

	/// <summary>Loads the assembly and calls its generated class.</summary>
	private static (CustomKinds All, Func<string, CustomKind?> Get) Load(Built built)
	{
		var context = new AssemblyLoadContext(built.Name, isCollectible: true);
		// All of them, and the assembly itself is the last one.
		var assembly = built.WithReferences.Select(part => context.LoadFromStream(new MemoryStream([..part.Image]))).ToArray()[^1];
		var type = assembly.GetType($"{built.Name}.CustomTypes", throwOnError: true)!;
		return ((CustomKinds)type.GetProperty("All")!.GetValue(null)!, key =>
		{
			object?[] arguments = [key, null];
			var isFound = (bool)type.GetMethod("TryGet")!.Invoke(null, arguments)!;
			Assert.Equal(isFound, arguments[1] is not null);
			return (CustomKind?)arguments[1];
		});
	}

	private static string[] KeysOf(IEnumerable<CustomKind> kinds) => [..kinds.Select(static kind => kind.Schema.Type).Order(StringComparer.Ordinal)];

	[Fact]
	public void AnExport_HasItsOwnTypes_ThoseWithoutAnExport_AndTheOtherExports()
	{
		var exporting = Build("Exporting", Modifier("demo.exported", "Exported"));
		var plain = Build("Plain", Modifier("demo.plain", "Plain", "[Ratio] public required double Strength { get; init; } public LayerReference? Layer { get; init; }"),
			withGenerator: false);
		var host = Build("Host", Export + Modifier("demo.own", "Own"), [exporting, plain]);

		Assert.Empty(host.Problems);
		// Passed on, not written again.
		Assert.DoesNotContain("Create = Create2", host.Code);
		var (all, get) = Load(host);
		Assert.Equal(["demo.exported", "demo.own", "demo.plain"], KeysOf(all));
		Assert.Equal(["demo.exported"], KeysOf(Assert.Single(all.Exports)));
		foreach (var key in KeysOf(all))
		{
			Assert.True(all.TryGet(key, out var kind));
			Assert.Same(kind, get(key));
			Assert.NotNull(kind.Create);
			Assert.Equal(typeof(CustomKind<>), kind.GetType().GetGenericTypeDefinition());
		}

		Assert.Same(all.Exports[0].Find("demo.exported"), get("demo.exported"));
		Assert.Equal(["strength", "layer"], get("demo.plain")!.Schema.Properties.Select(static setting => setting.Name));
		Assert.Null(get("demo.nothing"));
	}

	[Fact]
	public void AnExport_IsAlsoFoundThroughAnother()
	{
		var first = Build("First", Modifier("demo.first", "FirstModifier"));
		var second = Build("Second", Export, [first]);
		var third = Build("Third", Export, [second]);

		Assert.Empty(third.Problems);
		var (all, get) = Load(third);
		Assert.Equal(["demo.first"], KeysOf(all));
		Assert.NotNull(get("demo.first"));
	}

	[Fact]
	public void ADiamond_ListsATypeOnce()
	{
		var exporting = Build("Exporting", Modifier("demo.exported", "Exported"));
		// Both sides write the code for this one.
		var plain = Build("Plain", Modifier("demo.plain", "Plain"), withGenerator: false);
		var left = Build("Left", Export + Modifier("demo.left", "LeftModifier"), [exporting, plain]);
		var right = Build("Right", Export + Modifier("demo.right", "RightModifier"), [exporting, plain]);
		var host = Build("Host", Export, [left, right]);

		Assert.Empty(host.Problems);
		var (all, _) = Load(host);
		Assert.Equal(4, all.Count);
		Assert.Equal(["demo.exported", "demo.left", "demo.plain", "demo.right"], KeysOf(all));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void TwoTypesWithOneKey_AreACompileErrorWithBothNames(bool hasExport)
	{
		var other = Build("Other", Modifier("demo.same", "Theirs"), withGenerator: hasExport);
		var middle = Build("Middle", Export, [other]);
		var host = Build("Host", Export + Modifier("demo.same", "Mine"), [middle]);

		var problem = Assert.Single(host.Problems);
		Assert.Equal("STICKS025", problem.Id);
		Assert.Contains("Theirs (Other)", problem.GetMessage());
		Assert.Contains("Mine (Host)", problem.GetMessage());
	}

	[Fact]
	public void TwoExportsWithOneKey_AreACompileErrorAtTheAttribute()
	{
		var host = Build("Host", Export, [Build("One", Modifier("demo.same", "A")), Build("Two", Modifier("demo.same", "B"))]);

		var problem = Assert.Single(host.Problems);
		Assert.Equal("STICKS025", problem.Id);
		Assert.Equal((1, "code.cs"), (problem.Location.GetLineSpan().StartLinePosition.Line, problem.Location.GetLineSpan().Path));
	}

	[Theory]
	[InlineData("internal", "", "'Hidden' in 'Plain'")]
	[InlineData("public", "public int Number { get; internal init; }", "'Hidden.Number' in 'Plain'")]
	public void WhatIsNotPublicElsewhere_IsACompileError(string access, string settings, string text)
	{
		var plain = Build("Plain", Modifier("demo.hidden", "Hidden", settings, access), withGenerator: false);
		var host = Build("Host", Export, [plain]);

		var problem = Assert.Single(host.Problems);
		Assert.Equal("STICKS035", problem.Id);
		Assert.Contains(text, problem.GetMessage());

		// Its own list can have it.
		Assert.Empty(Build("Host", Export, [Build("Plain", Modifier("demo.hidden", "Hidden", settings, access))]).Problems);
	}

	[Fact]
	public void WithoutTheAttribute_OnlyTheOwnTypesAreThere()
	{
		var other = Build("Other", Modifier("demo.other", "Other1"));

		Assert.Equal(["demo.own"], KeysOf(Load(Build("Host", Modifier("demo.own", "Own"), [other])).All));
		Assert.Equal("", Build("Empty", "public class Nothing;", [other]).Code);
	}
}
