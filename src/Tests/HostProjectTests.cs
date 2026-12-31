using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SharpSticks.App;

namespace SharpSticks.Tests;

/// <summary>The sources of the program that is built for extensions.</summary>
public sealed class HostProjectTests
{
	/// <summary>
	/// The app is compiled with the same files, but may use what is internal in the library. The program can't, and then no extension
	/// could be built anymore. So whatever only goes wrong under the program's name is such a mistake.
	/// </summary>
	[Fact]
	public void TheProgram_UsesOnlyWhatIsPublic()
	{
		string[] sources = [..new HostProject("1.0.0").Files([]).Where(static file => file.Name.EndsWith(".cs", StringComparison.Ordinal) && file.Name is not ("Program.cs" or "ExtensionExport.cs")).Select(static file => file.Text)];
		Assert.True(sources.Length > 5);

		var asTheApp = Errors("sharpsticks", sources);
		var asTheProgram = Errors("sharpsticks-host", sources);

		Assert.Empty(asTheProgram.Except(asTheApp));
	}

	private static ImmutableHashSet<string> Errors(string name, string[] sources)
	{
		const string usings = "global using System; global using System.Collections.Generic; global using System.IO; global using System.Linq; global using System.Net.Http; global using System.Threading; global using System.Threading.Tasks;";
		var options = new CSharpParseOptions(LanguageVersion.Preview);
		var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
			// It has the same files in it.
			.Where(static path => Path.GetFileName(path) is not "SharpSticks.Tests.dll")
			.Select(static path => MetadataReference.CreateFromFile(path));
		var compilation = CSharpCompilation.Create(name, sources.Append(usings).Select(source => CSharpSyntaxTree.ParseText(source, options)), references,
			new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
		return [..compilation.GetDiagnostics().Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).Select(static diagnostic => diagnostic.ToString())];
	}
}
