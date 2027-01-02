using System.Reflection;
using Globals.Extensions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SharpSticks.Generators.CustomTypes;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What the generator makes of importers and companions, and what it refuses.</summary>
public sealed class PlaceTypesTests
{
	private const string Importer = "{ public ProfileImportResult Import(ProfileImportRequest request) => null!; ";
	private const string Companion = "{ public CompanionAnswer Start(CompanionRequest request) => null!; ";

	private static readonly ImmutableArray<MetadataReference> References =
	[
		..((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
			.Where(static path => !Path.GetFileName(path).StartsWith("SharpSticks.Tests", StringComparison.Ordinal))
			.Select(static path => MetadataReference.CreateFromFile(path)),
	];

	[Theory]
	[InlineData("[ImportsFiles(\"Lists\", \".a\", \".b\", Folders = [\"~/x\"]), ImportsFiles(\"More\", \".c\")] public sealed record A : IProfileImporter " + Importer + "}", null)]
	[InlineData("public sealed record A : IProfileImporter " + Importer + "}", "STICKS050")]
	[InlineData("[ImportsFiles(\"Lists\")] public sealed record A : IProfileImporter " + Importer + "}", "STICKS050")]
	[InlineData("[ImportsFiles(\"Lists\", \"*.a\")] public sealed record A : IProfileImporter " + Importer + "}", "STICKS050")]
	[InlineData("[ImportsFiles(\"\", \".a\")] public sealed record A : IProfileImporter " + Importer + "}", "STICKS050")]
	[InlineData("[ImportsFiles(\"Lists\", \".a\")] public sealed record A : IProfileImporter " + Importer + "public int Number { get; init; } }", "STICKS026")]
	[InlineData("[ProfileSwitch(\"Do it\")] public sealed record A : IProfileCompanion " + Companion + "public int Number { get; init; } [InputDevice] public InputDeviceRef Stick { get; init; } }", null)]
	[InlineData("public sealed record A : IProfileCompanion " + Companion + "}", "STICKS051")]
	[InlineData("[ProfileSwitch(\" \")] public sealed record A : IProfileCompanion " + Companion + "}", "STICKS051")]
	[InlineData("[ProfileSwitch(\"Do it\")] public sealed record A : IProfileCompanion " + Companion + "public IButtonSource? Button { get; init; } }", "STICKS026")]
	[InlineData("[ProfileSwitch(\"Do it\"), ImportsFiles(\"Lists\", \".a\")] public sealed record A : IProfileCompanion " + Companion + "}", "STICKS050")]
	[InlineData("[ProfileSwitch(\"Do it\"), ImportsFiles(\"Lists\", \".a\")] public sealed record A : IProfileCompanion, IProfileImporter " + Companion + "public ProfileImportResult Import(ProfileImportRequest request) => null!; }", "STICKS021")]
	public void WhatTheySay_IsChecked(string type, string? id)
	{
		var compilation = CSharpCompilation.Create("Mine", [CSharpSyntaxTree.ParseText("using SharpSticks.InputAbstractions; [DeriveConfig(\"test.a\")] " + type, new(LanguageVersion.Preview), cancellationToken: TestContext.Current.CancellationToken)],
			References, new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

		var driver = CSharpGeneratorDriver.Create([new CustomTypesGenerator().AsSourceGenerator()], parseOptions: new(LanguageVersion.Preview));
		var result = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _, TestContext.Current.CancellationToken).GetRunResult();

		Assert.Equal(id is null ? [] : [id], result.Diagnostics.Select(static diagnostic => diagnostic.Id));
		Assert.DoesNotContain(output.GetDiagnostics(TestContext.Current.CancellationToken), static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
	}

	[Fact]
	public void TheirDescription_IsInTheListAndInTheAssembly()
	{
		var importer = CustomTypes.All.Find<ButtonList>()!.Schema;
		var companion = CustomTypes.All.Find<NowRunning>()!.Schema;

		Assert.Equal((CustomCategories.Importer, "Button list"), (importer.Category, importer.Label));
		var file = Assert.Single(importer.Files);
		Assert.Equal(("Button list", ".buttons", 2), (file.Name, Assert.Single(file.Extensions), file.Folders.Length));
		Assert.True(file.Takes("MINE.Buttons"));
		Assert.False(file.Takes("buttons.txt"));
		Assert.Equal((CustomCategories.Companion, "Write the name of this profile into a file while it runs"), (companion.Category, companion.Switch));
		Assert.Equal("filePath", Assert.Single(companion.Properties).Name);

		// All of it arrives in a program that has only the description.
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			CustomTypes.All.WriteSchemas(writer);
		}

		using var json = JsonDocument.Parse(stream.ToArray());
		var read = CustomKinds.ReadSchemas(json.RootElement);
		Assert.Equal(file.Folders.AsEnumerable(), Assert.Single(read.Find("globals.buttonList")!.Schema.Files).Folders);
		Assert.Equal(companion.Switch, read.Find("globals.nowRunning")!.Schema.Switch);
	}

	/// <summary>Only the code knows it, so the program that has it is asked.</summary>
	[Fact]
	public void WhetherAProfileNeedsIt_IsAskedOfTheCode()
	{
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			CustomTypes.All.WriteSchemas(writer);
		}

		using var json = JsonDocument.Parse(stream.ToArray());
		var read = CustomKinds.ReadSchemas(json.RootElement);
		Assert.True(read.Find("test.neededCompanion")!.Schema.IsNeeded);
		Assert.False(read.Find("globals.nowRunning")!.Schema.IsNeeded);
	}
}

/// <summary>A companion that does nothing, but that its profile needs.</summary>
[DeriveConfig("test.neededCompanion")]
[ProfileSwitch("Do what the profile needs")]
public sealed record NeededCompanion : IProfileCompanion
{
	public bool IsNeeded => true;
	public CompanionAnswer Start(CompanionRequest request) => CompanionAnswer.Ready();
}
