using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SharpSticks.Generators.CustomTypes;

namespace SharpSticks.Tests;

/// <summary>The doc comments of custom types are the help text in the editor.</summary>
public sealed class DocCommentTests
{
	/// <summary>None is what the compiler uses in a project that doesn't generate a documentation file.</summary>
	public static TheoryData<DocumentationMode> Modes => [DocumentationMode.None, DocumentationMode.Parse, DocumentationMode.Diagnose];

	private static readonly ImmutableArray<MetadataReference> References =
	[
		..((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
			.Where(static path => !Path.GetFileName(path).StartsWith("SharpSticks.Tests", StringComparison.Ordinal))
			.Select(static path => MetadataReference.CreateFromFile(path)),
	];

	private static CSharpCompilation Compilation(string code, DocumentationMode mode, params MetadataReference[] more) =>
		CSharpCompilation.Create("Docs", [Tree("using System.Collections.Generic;\nusing System.ComponentModel;\nusing SharpSticks.InputAbstractions;\n" + code, mode)],
			[..References, ..more], new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

	private static SyntaxTree Tree(string code, DocumentationMode mode) =>
		CSharpSyntaxTree.ParseText(code, new(LanguageVersion.Preview, mode), cancellationToken: TestContext.Current.CancellationToken);

	private static string Type(string typeComment, string settings, string attributes = "") =>
		$$"""
		{{typeComment}}
		[DeriveConfig("a")]{{attributes}}
		public sealed record A : IAxisModifier
		{
		{{settings}}
			/// <summary>Not a setting.</summary>
			public void FillDevices(ICollection<int> deviceIds) { }
			public IRuntimeAxisModifier CreateModifierRuntimeContext<T>(IRuntimeContext<T> context) where T : JoystickDevice => null!;
		}
		""";

	/// <summary>The descriptions in the order of the generated code: the settings after the type.</summary>
	private static string[] Descriptions(CSharpCompilation compilation)
	{
		var driver = CSharpGeneratorDriver.Create([new CustomTypesGenerator().AsSourceGenerator()], parseOptions: new(LanguageVersion.Preview));
		var result = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _, TestContext.Current.CancellationToken).GetRunResult();
		Assert.Empty(result.Diagnostics);
		Assert.Empty(output.GetDiagnostics(TestContext.Current.CancellationToken).Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
		return
		[
			..Assert.Single(result.GeneratedTrees).GetRoot(TestContext.Current.CancellationToken).DescendantNodes()
				.OfType<Microsoft.CodeAnalysis.CSharp.Syntax.AssignmentExpressionSyntax>()
				.Where(static assignment => assignment.Left.ToString() == "Description")
				.Select(static assignment => ((Microsoft.CodeAnalysis.CSharp.Syntax.LiteralExpressionSyntax)assignment.Right).Token.ValueText),
		];
	}

	[Theory]
	[MemberData(nameof(Modes))]
	public void SummariesAndRemarks_AreTheDescriptions(DocumentationMode mode) => Assert.Equal(
		["Adds the mouse\n\nMore about it.", "How far.", "Old style.", "Between other comments."],
		Descriptions(Compilation(Type(
			"""
			/// <remarks>More about it.</remarks>
			/// <summary>
			/// Adds
			///    the mouse
			/// </summary>
			""",
			"""
				/// <summary>How far.</summary>
				[Ratio] public double Limit { get; init; }

				/**
				 * <summary>Old
				 * style.</summary>
				 */
				public bool Flag { get; init; }

				// An ordinary comment <summary>.
				//// /// <summary>Disabled.</summary>
				#region Settings
				/// <summary>Between other comments.</summary>
				// Another one.
				public int Number { get; init; }
				#endregion

				// Has none.
				public int Other { get; init; }
			"""), mode)));

	[Theory]
	[MemberData(nameof(Modes))]
	public void TheAttribute_Wins(DocumentationMode mode) => Assert.Equal(["Attribute.", "Setting."],
		Descriptions(Compilation(Type("/// <summary>Comment.</summary>\n/// <remarks>More.</remarks>",
			"/// <summary>Comment.</summary>\n[Description(\"Setting.\")] public int Number { get; init; }", """[Description("Attribute.")]"""), mode)));

	[Theory]
	[InlineData("""Reads <see cref="Mouse"/>, <see cref="System.Collections.Generic.List{T}.Add(T)"/> and <see cref="T:Some.Thing"/>.""", "Reads Mouse, Add and Thing.")]
	[InlineData("""A <paramref name="value"/>, <typeparamref name="T"/>, <see langword="null"/> or <see cref="Mouse">the mouse</see>.""", "A value, T, null or the mouse.")]
	[InlineData("From <c>-1</c> to <c>1</c>, &lt; 2 &amp; \"more\".", "From -1 to 1, < 2 & \"more\".")]
	[InlineData("One.<para>Two\t  three.</para><para>Four.</para>", "One.\n\nTwo three.\n\nFour.")]
	[InlineData("Either:<list type=\"bullet\"><item><description>one</description></item><item>two</item></list>", "Either:\n\n- one\n\n- two")]
	public void ItIsPlainText(string xml, string expected)
	{
		foreach (var mode in (ReadOnlySpan<DocumentationMode>)[DocumentationMode.None, DocumentationMode.Parse])
		{
			Assert.Equal([expected], Descriptions(Compilation(Type($"/// <summary>{xml}</summary>", ""), mode)));
		}
	}

	[Theory]
	[InlineData("/// <summary>Broken <b.</summary>")]
	[InlineData("/// <summary> </summary>")]
	[InlineData("/// Without any element.")]
	[InlineData("/// <inheritdoc/>")]
	public void WithoutAUsableText_ThereIsNone(string comment) =>
		Assert.Empty(Descriptions(Compilation(Type(comment, ""), DocumentationMode.None)));

	[Theory]
	[MemberData(nameof(Modes))]
	public void InheritedComments_AreFollowed(DocumentationMode mode) => Assert.Equal(["Of the type.", "Of the interface.", "Its own."],
		Descriptions(Compilation(Type("/// <inheritdoc/>",
				"""
				/// <inheritdoc/>
				public int Number { get; init; }
				/// <inheritdoc/>
				/// <summary>Its own.</summary>
				public int Other { get; init; }
				/// <inheritdoc/>
				public int Nowhere { get; init; }
				// Says nothing, so it doesn't want the text of the interface.
				public int Silent { get; init; }
				""").Replace(": IAxisModifier", ": IAxisModifier, IShared") +
			"""

			/// <summary>Of the type.</summary>
			public interface IShared : ISilent
			{
				/// <summary>Of the interface.</summary>
				int Number { get; }
				/// <summary>Not this.</summary>
				int Other { get; }
			}
			public interface ISilent
			{
				/// <summary>Not wanted.</summary>
				int Silent { get; }
			}
			""", mode)));

	[Theory]
	[MemberData(nameof(Modes))]
	public void InheritedComments_CanNameTheirSource(DocumentationMode mode) => Assert.Equal(["Of the other.", "Its number.", "Of the list."],
		Descriptions(Compilation(Type("/// <inheritdoc cref=\"Other\"/>",
				"""
				/// <inheritdoc cref="Other.Count"/>
				public int Number { get; init; }
				/// <inheritdoc cref="Many{T}"/>
				public int Many { get; init; }
				/// <inheritdoc cref="Nobody.Knows"/>
				public int Nowhere { get; init; }
				/// <inheritdoc cref="not a name("/>
				public int Broken { get; init; }
				/// <inheritdoc cref="Circle"/>
				public int Circle { get; init; }
				""") +
			"""

			/// <summary>Of the other.</summary>
			public sealed class Other
			{
				/// <summary>Its number.</summary>
				public int Count { get; init; }
			}
			/// <summary>Of the list.</summary>
			public sealed class Many<T>;
			""", mode)));

	/// <summary>An assembly that has no list of its own has no comments either, only the attributes.</summary>
	[Fact]
	public void ATypeOfAnotherAssembly_HasOnlyTheAttribute()
	{
		var library = Compilation(Type("/// <summary>Lost.</summary>",
			"/// <summary>Lost too.</summary>\n[Description(\"Kept.\")] public int Number { get; init; }\n/// <summary>Lost.</summary>\npublic int Other { get; init; }"),
			DocumentationMode.Parse).WithAssemblyName("Library");
		using var image = new MemoryStream();
		Assert.True(library.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
		const string export = "[assembly: GenerateExtensionExport]";

		Assert.Equal(["Kept."], Descriptions(Compilation(export, DocumentationMode.None, MetadataReference.CreateFromImage(image.ToArray()))));
		// The same as a project in an IDE, where the source is there.
		Assert.Equal(["Kept."], Descriptions(Compilation(export, DocumentationMode.None, library.ToMetadataReference())));
	}

	[Fact]
	public void OnlyAnotherText_WritesTheCodeAgain()
	{
		var compilation = Compilation(Type("/// <summary>Text.</summary>", ""), DocumentationMode.None);
		GeneratorDriver driver = CSharpGeneratorDriver.Create([new CustomTypesGenerator().AsSourceGenerator()],
			parseOptions: new(LanguageVersion.Preview), driverOptions: new(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
		driver = driver.RunGenerators(compilation, TestContext.Current.CancellationToken);

		// The type is read again each time, because its file is another one. Its model decides. The comments
		// have the same length, because the place of the type is part of the model.
		Assert.Equal([IncrementalStepRunReason.Cached], Reasons("///<summary>Text. </summary>"));
		Assert.Equal([IncrementalStepRunReason.Modified], Reasons("/// <summary>Next.</summary>"));

		IncrementalStepRunReason[] Reasons(string comment)
		{
			var old = Assert.Single(compilation.SyntaxTrees);
			compilation = compilation.ReplaceSyntaxTree(old, Compilation(Type(comment, ""), DocumentationMode.None).SyntaxTrees[0]);
			driver = driver.RunGenerators(compilation, TestContext.Current.CancellationToken);
			return [..driver.GetRunResult().Results[0].TrackedOutputSteps.SelectMany(static step => step.Value).SelectMany(static step => step.Outputs).Select(static output => output.Reason)];
		}
	}
}
