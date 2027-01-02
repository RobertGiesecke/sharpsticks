using System.Text.RegularExpressions;

namespace SharpSticks.App;

/// <summary>
/// The files of a new solution for the user's own code. The README and the C# files are in CustomCodeFiles.
/// Those C# files are also compiled and run by the tests of this repository, so that they and the
/// README, which shows them, always fit the library.
/// </summary>
//TODO: change what the README calls planned as soon as it is built.
internal static partial class CustomCodeTemplate
{
	/// <summary>Folder and project of the modifiers. Only this one is packed, so it must build without the other.</summary>
	public const string ExtensionsProject = "Extensions";

	public const string TestsProject = "Tests";

	/// <summary>The only file that is written again after an app update.</summary>
	public const string OurVersionsFile = "SharpSticks.Packages.props";

	/// <summary>Created once. It imports <see cref="OurVersionsFile"/>, and the user adds versions of other packages here.</summary>
	public const string CentralVersionsFile = "Directory.Packages.props";

	/// <summary>In front of the resource names. See App.csproj.</summary>
	private const string ResourceFolder = "CustomCodeFiles/";

	// Third-party versions as in src\Tests\Tests.csproj.
	private const string TestSdkVersion = "17.12.0";
	private const string XunitVersion = "3.1.0";
	private const string XunitRunnerVersion = "3.1.5";

	/// <summary>
	/// The library packages that code for profiles may name. Not Console and the platform packages, which open real devices.
	/// </summary>
	private static readonly string[] OurPackages =
	[
		"Config", "Generators", "InputAbstractions", "InputSynthesis", "OutputAbstractions", "Profiles", "Shared", "Testing",
	];

	/// <param name="id">The id of the package, such as <c>Acme.SharpSticks.ButtonBox</c>.</param>
	/// <param name="version">The version of our packages.</param>
	/// <returns>Path in the folder and text of each file.</returns>
	public static IEnumerable<(string Name, string Text)> Files(string id, string version) =>
	[
		($"{id}.slnx", Lines(SolutionFile)),
		("README.md", Readme(id, version)),
		("NuGet.Config", Lines(NuGetConfig)),
		("Directory.Build.props", Lines(BuildProperties)),
		(CentralVersionsFile, Lines(CentralVersions)),
		(OurVersionsFile, OurVersions(version)),
		($"{ExtensionsProject}/{ExtensionsProject}.csproj", Lines(Extensions(id))),
		($"{ExtensionsProject}/MouseAssist.cs", Code("MouseAssist.cs", id)),
		($"{ExtensionsProject}/Chord.cs", Code("Chord.cs", id)),
		($"{ExtensionsProject}/ButtonAxis.cs", Code("ButtonAxis.cs", id)),
		($"{ExtensionsProject}/BothPressed.cs", Code("BothPressed.cs", id)),
		($"{ExtensionsProject}/WordInFile.cs", Code("WordInFile.cs", id)),
		($"{ExtensionsProject}/Exports.cs", Code("Exports.cs", id)),
		($"{TestsProject}/{TestsProject}.csproj", Lines(Tests(id))),
		($"{TestsProject}/MouseAssistTests.cs", Code("MouseAssistTests.cs", id)),
		($"{TestsProject}/ChordTests.cs", Code("ChordTests.cs", id)),
		($"{TestsProject}/ButtonAxisTests.cs", Code("ButtonAxisTests.cs", id)),
		($"{TestsProject}/BothPressedTests.cs", Code("BothPressedTests.cs", id)),
		($"{TestsProject}/WordInFileTests.cs", Code("WordInFileTests.cs", id)),
	];

	/// <summary>The example that a new class of the user starts as, without what it isn't about.</summary>
	private static string ExampleOf(CustomClassKind kind) => kind switch
	{
		CustomClassKind.Modifier => "Smooth",
		CustomClassKind.MacroAction => "RandomWait",
		CustomClassKind.AxisSource => "ButtonAxis",
		CustomClassKind.ButtonSource => "BothPressed",
		CustomClassKind.Output => "StatusFile",
		CustomClassKind.ValueOutput => "StatusColor",
		_ => throw new ArgumentOutOfRangeException(nameof(kind)),
	};

	/// <summary>A class that works as it is, with its test, for the user to change.</summary>
	/// <param name="kind">What it is.</param>
	/// <param name="name">Its name, such as <c>SoftCentre</c>. See <see cref="WhyNotClass"/>.</param>
	/// <param name="id">The id of the package that it goes into.</param>
	public static (string Class, string Test) NewClass(CustomClassKind kind, string name, string id)
	{
		var example = ExampleOf(kind);
		return (Named(Code($"{example}.cs", id)), Named(Code($"{example}Tests.cs", id)));

		string Named(string text) => Word(example).Replace(text, name)
			.Replace($"{example}Tests", $"{name}Tests").Replace($"{example}Value", $"{name}Value").Replace($"{example}Level", $"{name}Level")
			.Replace($".{Camel(example)}\")]", $".{Camel(name)}\")]");
	}

	/// <summary>Why a new class can't have this name. Null if it can.</summary>
	/// <param name="kind">What it is.</param>
	/// <param name="name">The name.</param>
	/// <param name="existing">The code that is in the project. Null for that of a new solution.</param>
	public static string? WhyNotClass(CustomClassKind kind, string name, IEnumerable<string>? existing)
	{
		if (!ClassName().IsMatch(name))
		{
			return "A name starts with a letter, and has letters from A to Z, digits and spaces.";
		}

		// A second meaning of a name that is used anywhere, such as Math or a setting of the class itself, breaks that code.
		var example = ExampleOf(kind);
		var word = Word(name);
		return new[] { $"{example}.cs", $"{example}Tests.cs" }.Select(file => Word(example).Replace(Resource(file), string.Empty))
			.Concat(existing ?? Files("My.Extensions", string.Empty).Where(static file => file.Name.EndsWith(".cs", StringComparison.Ordinal)).Select(static file => file.Text))
			.Any(text => word.IsMatch(CommentOrText().Replace(text, string.Empty)))
			? $"The code uses the name {name} already."
			: null;
	}

	private static string Camel(string name) => char.ToLowerInvariant(name[0]) + name[1..];

	private static Regex Word(string name) => new($@"\b{name}\b");

	/// <summary>Good enough to find names: a comment to the end of its line, or a text in quotes.</summary>
	[GeneratedRegex(@"//.*|""[^""\n]*""")]
	private static partial Regex CommentOrText();

	[GeneratedRegex(@"^[A-Z][A-Za-z0-9]{0,59}\z")]
	private static partial Regex ClassName();

	public static string OurVersions(string version) => Lines(
		$"""
		 <Project>
		   <!-- SharpSticks writes this file after an update. Put the versions of other packages into {CentralVersionsFile}. -->
		   <ItemGroup>
		 {string.Join('\n', OurPackages.Select(name => $"""    <PackageVersion Include="SharpSticks.{name}" Version="{version}" />"""))}
		   </ItemGroup>
		 </Project>

		 """);

	private static string Readme(string id, string version) =>
		Placeholder().Replace(Resource("README.md"), match => match.Groups["name"].Value switch
		{
			"id" => id,
			"namespace" => ExtensionId.NamespaceOf(id),
			"prefix" => ExtensionId.PrefixOf(id),
			"version" => version,
			"tag" => NuGetFeed.Tag,
			"vendorTag" => ExtensionTags.Vendor,
			"deviceTag" => ExtensionTags.Device,
			"gameTag" => ExtensionTags.Game,
			"importTag" => ExtensionTags.Import,
			"sharedVendors" => string.Join(", ", ExtensionTags.SharedVendors.Select(static vendor => $"`{vendor:x4}`")),
			"file" => Code(match.Groups["file"].Value, id).TrimEnd(),
			var name => throw new InvalidOperationException($"The README has an unknown placeholder '{name}'."),
		});

	[GeneratedRegex(@"\{\{(?<name>\w+)(:(?<file>[\w.]+))?\}\}")]
	private static partial Regex Placeholder();

	/// <summary>The files are written for the id Globals.Extensions, which makes them normal code.</summary>
	private static string Code(string name, string id) =>
		Resource(name)
			.Replace("Globals.Extensions", ExtensionId.NamespaceOf(id))
			.Replace("\"globals.", $"\"{ExtensionId.PrefixOf(id)}.");

	private static string Resource(string name)
	{
		using var stream = typeof(CustomCodeTemplate).Assembly.GetManifestResourceStream(ResourceFolder + name)
		                   ?? throw new InvalidOperationException($"The file {name} is missing in this program.");
		using var reader = new StreamReader(stream);
		return Lines(reader.ReadToEnd());
	}

	// The line ends of all texts here depend on how the repository was checked out.
	private static string Lines(string text) => text.ReplaceLineEndings();

	private const string SolutionFile =
		$"""
		 <Solution>
		   <Project Path="{ExtensionsProject}/{ExtensionsProject}.csproj" />
		   <Project Path="{TestsProject}/{TestsProject}.csproj" />
		 </Solution>

		 """;

	// Both sources are mapped to all packages. Without a mapping, NuGet warns about more than one source.
	private const string NuGetConfig =
		"""
		<?xml version="1.0" encoding="utf-8"?>
		<configuration>
		  <packageSources>
		    <clear />
		    <!-- The folder "packages" in your sharpsticks folder, for packages that are only on this PC. -->
		    <add key="sharpsticks-local" value="../../packages" />
		    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3" />
		  </packageSources>
		  <packageSourceMapping>
		    <clear />
		    <packageSource key="sharpsticks-local">
		      <package pattern="*" />
		    </packageSource>
		    <packageSource key="nuget.org">
		      <package pattern="*" />
		    </packageSource>
		  </packageSourceMapping>
		</configuration>

		""";

	private const string BuildProperties =
		"""
		<Project>
		  <PropertyGroup>
		    <TargetFramework>net11.0</TargetFramework>
		    <LangVersion>preview</LangVersion>
		    <Nullable>enable</Nullable>
		    <ImplicitUsings>enable</ImplicitUsings>
		  </PropertyGroup>
		</Project>

		""";

	private const string CentralVersions =
		$"""
		 <Project>
		   <PropertyGroup>
		     <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
		   </PropertyGroup>

		   <!-- The versions of the SharpSticks packages. SharpSticks keeps that file up to date. -->
		   <Import Project="{OurVersionsFile}" />

		   <!-- This file is yours. Add the packages you use here, and name them without a version in the project. -->
		   <ItemGroup>
		     <PackageVersion Include="Microsoft.NET.Test.Sdk" Version="{TestSdkVersion}" />
		     <PackageVersion Include="xunit.v3" Version="{XunitVersion}" />
		     <PackageVersion Include="xunit.runner.visualstudio" Version="{XunitRunnerVersion}" />
		   </ItemGroup>
		 </Project>

		 """;

	private static string Extensions(string id) =>
		$$"""
		<Project Sdk="Microsoft.NET.Sdk">
		  <PropertyGroup>
		    <!-- The id of the package. Another id is another package: profiles that name the old one don't find this code anymore. -->
		    <PackageId>{{id}}</PackageId>
		    <!-- The version of the next release. SharpSticks adds -debug.1, -debug.2 and so on for its own builds. -->
		    <Version>1.0.0</Version>
		    <!-- With this tag, SharpSticks finds the package if you publish it on nuget.org. SharpSticks itself never publishes anything.
		         Add what it is for, with a space in between, and people with such a device or game get it suggested. The README has the whole table.
		         {{ExtensionTags.Vendor}}3344       about everything of one maker. The number is the first half of "Vendor : product" in the details of a device
		         {{ExtensionTags.Device}}044f-0404  only this device, one tag for each
		         {{ExtensionTags.Game}}dcs          a game: its program without .exe, in small letters, with a - for each space -->
		    <PackageTags>{{NuGetFeed.Tag}}</PackageTags>
		    <!-- With the id as their names, a profile can use this code together with that of other packages. -->
		    <AssemblyName>{{id}}</AssemblyName>
		    <RootNamespace>{{ExtensionId.NamespaceOf(id)}}</RootNamespace>
		    <!-- Profiles are compiled ahead of time. This warns about code that doesn't work there. -->
		    <IsAotCompatible>true</IsAotCompatible>
		  </PropertyGroup>

		  <ItemGroup>
		    <!-- Writes the code for [DeriveConfig] while this project is built. Nothing of it is needed afterwards. -->
		    <PackageReference Include="SharpSticks.Generators" PrivateAssets="all" />
		    <PackageReference Include="SharpSticks.InputAbstractions" />
		    <PackageReference Include="SharpSticks.Profiles" />
		  </ItemGroup>

		  <!-- For "dotnet pack": tells the classes which package they are in. Used directly, they are in none. -->
		  <ItemGroup>
		    <CompilerVisibleProperty Include="SharpSticksExtensionPackageId" />
		    <CompilerVisibleProperty Include="SharpSticksExtensionPackageVersion" />
		    <CompilerVisibleProperty Include="SharpSticksExtensionPackageTags" />
		  </ItemGroup>
		  <Target Name="NameExtensionPackage" BeforeTargets="GenerateMSBuildEditorConfigFileShouldRun;GenerateMSBuildEditorConfigFileCore" Condition="'$(_IsPacking)' == 'true'">
		    <PropertyGroup>
		      <SharpSticksExtensionPackageId>$(PackageId)</SharpSticksExtensionPackageId>
		      <SharpSticksExtensionPackageVersion>$(PackageVersion)</SharpSticksExtensionPackageVersion>
		      <SharpSticksExtensionPackageTags>$([System.Text.RegularExpressions.Regex]::Replace('$(PackageTags)', '[\s;,]+', ' '))</SharpSticksExtensionPackageTags>
		    </PropertyGroup>
		  </Target>
		</Project>

		""";

	private static string Tests(string id) =>
		$"""
		 <Project Sdk="Microsoft.NET.Sdk">
		   <PropertyGroup>
		     <AssemblyName>{id}.Tests</AssemblyName>
		     <RootNamespace>{ExtensionId.NamespaceOf(id)}.Tests</RootNamespace>
		     <OutputType>Exe</OutputType>
		     <IsPackable>false</IsPackable>
		   </PropertyGroup>

		   <ItemGroup>
		     <PackageReference Include="Microsoft.NET.Test.Sdk" />
		     <PackageReference Include="SharpSticks.Testing" />
		     <PackageReference Include="xunit.runner.visualstudio" />
		     <PackageReference Include="xunit.v3" />
		     <Using Include="Xunit" />
		   </ItemGroup>

		   <ItemGroup>
		     <ProjectReference Include="../{ExtensionsProject}/{ExtensionsProject}.csproj" />
		   </ItemGroup>
		 </Project>

		 """;
}
