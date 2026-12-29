using SharpSticks.App;

namespace SharpSticks.Tests;

/// <summary>Which files of other folders belong to the user's code.</summary>
public sealed class SourceReferencesTests : IDisposable
{
	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks-references").FullName;

	private string Solution => Path.Combine(_Home, "solution");

	public void Dispose() => Directory.Delete(_Home, recursive: true);

	private string Write(string path, string text = "")
	{
		var full = Path.GetFullPath(Path.Combine(_Home, path));
		Directory.CreateDirectory(Path.GetDirectoryName(full)!);
		File.WriteAllText(full, text);
		return full;
	}

	private string[] Names(IEnumerable<string> files) =>
		[..files.Select(file => Path.GetRelativePath(_Home, file).Replace('\\', '/')).Order(StringComparer.Ordinal)];

	private string[] Outside(string items)
	{
		var project = Write("solution/Extensions/Extensions.csproj", $"<Project><ItemGroup>{items}</ItemGroup></Project>");
		return Names(SourceReferences.Outside([project, Write("solution/Extensions/Own.cs")], Solution));
	}

	[Fact]
	public void Files_AreFound()
	{
		Write("shared/One.cs");
		Write("shared/Two.cs");
		Write("shared/deep/Three.cs");
		Write("shared/obj/Made.cs");
		Write("shared/Notes.txt");
		Assert.Empty(Outside(""));
		Assert.Equal(["shared/One.cs"], Outside("""<Compile Include="..\..\shared\One.cs" Link="One.cs" />"""));
		Assert.Equal(["shared/One.cs", "shared/Two.cs"], Outside("""<Compile Include="$(MSBuildThisFileDirectory)../../shared/One.cs; ../../shared/Two.cs" />"""));
		Assert.Equal(["shared/One.cs", "shared/Two.cs"], Outside("""<Compile Include="..\..\shared\*.cs" />"""));
		Assert.Equal(["shared/One.cs", "shared/Two.cs", "shared/deep/Three.cs"], Outside("""<Compile Include="..\..\shared\**\*.cs" />"""));
	}

	[Theory]
	[InlineData("""<Compile Include="Own.cs" />""")]
	[InlineData("""<Compile Include="..\..\shared\Nowhere.cs" />""")]
	[InlineData("""<Compile Include="$(Elsewhere)\One.cs" />""")]
	[InlineData("""<PackageReference Include="../../shared/One.cs" />""")]
	[InlineData("<broken")]
	public void OtherThings_AreNot(string items)
	{
		Write("shared/One.cs");
		Assert.Empty(Outside(items));
	}

	/// <summary>Two projects that refer to each other are wrong, but this has to end for them too.</summary>
	[Fact]
	public void AProject_ComesWithItsFilesAndWhatItRefersTo()
	{
		Write("a/A.csproj", """<Project><Import Project="..\common.props" /><ItemGroup><ProjectReference Include="..\b\B.csproj" /></ItemGroup></Project>""");
		Write("a/A.cs");
		Write("a/bin/A.dll");
		Write("b/B.csproj", """<Project><ItemGroup><ProjectReference Include="..\a\A.csproj" /></ItemGroup></Project>""");
		Write("b/B.cs");
		Write("common.props", "<Project />");
		Assert.Equal(["a/A.cs", "a/A.csproj", "b/B.cs", "b/B.csproj", "common.props"], Outside("""<ProjectReference Include="..\..\a\A.csproj" />"""));
	}

	[Fact]
	public void AScript_NamesFilesAndProjects()
	{
		Write("scripts/more.cs");
		Write("a/A.csproj", "<Project />");
		Write("a/A.cs");
		var script = Write("scripts/one.cs");
		Assert.Empty(SourceReferences.OfScript(script, "#:package Contoso@1.0.0\n// #:include more.cs\n"));
		Assert.Equal(["scripts/more.cs"], Names(SourceReferences.OfScript(script, "#:include more.cs\r\nreturn;\r\n")));
		Assert.Equal(["a/A.cs", "a/A.csproj"], Names(SourceReferences.OfScript(script, "#:project ../a/A.csproj\n")));
		Assert.Equal(["a/A.cs", "a/A.csproj"], Names(SourceReferences.OfScript(script, "#:project ../a")));
	}
}
