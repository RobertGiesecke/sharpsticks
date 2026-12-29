using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// The project of a program with extensions: the same process for a profile as the app's own, and the
/// answers of <c>HostProxyServer</c>. It lies in the app's cache and only refers to packages in exact versions, so
/// a finished program never changes.
/// </summary>
/// <param name="version">Of our packages, which is the app's.</param>
/// <param name="packageFolders">The packages on this PC, sources beside nuget.org.</param>
//TODO: compile it ahead of time, one program for each version of a profile (app design, "One exe per profile version").
internal sealed class HostProject(string version, params ImmutableArray<string> packageFolders)
{
	public const string ProjectFile = "host.csproj";
	public const string ProgramFile = "sharpsticks-host.dll";

	/// <summary>Imported by all projects of the build, so that nothing is written into the user's folders.</summary>
	public const string RedirectFile = "redirect.props";

	/// <summary>Where the program is afterwards, seen from the project.</summary>
	public static readonly string OutputFolder = Path.Combine("bin", "host", "Release", "net11.0");

	/// <summary>In front of the resource names. See App.csproj.</summary>
	private const string ResourceFolder = "HostFiles/";

	private static readonly string[] _SourceFiles =
	[
		"HostMain.cs", "HostProxyServer.cs", "HostWire.cs", "RunnerLoop.cs", "RunnerMessage.cs", "RunnerProcess.cs", "RunnerTelemetry.cs",
	];

	/// <summary>The packages with the devices. Tests have others, which open nothing.</summary>
	public ImmutableArray<string> DevicePackages { get; init; } = ["SharpSticks.PlatformDefaults"];

	/// <summary>Says which devices the program uses.</summary>
	public string Program { get; init; } =
		"return SharpSticks.App.HostMain.Run<PlatformDefaultInputDevice, PlatformDefaultOutputDevice>(args, static () => CustomTypes.All);\n";

	/// <summary>Makes the generator write <c>CustomTypes</c> with the types of all referenced assemblies.</summary>
	private const string ExtensionExport = "using SharpSticks.InputAbstractions;\n\n[assembly: GenerateExtensionExport]\n";

	/// <summary>Name and text of each file.</summary>
	/// <param name="packages">Each in one exact version.</param>
	public ImmutableArray<(string Name, string Text)> Files(ImmutableArray<PackageDto> packages) =>
	[
		(ProjectFile, Project(packages)),
		("Program.cs", Program),
		("ExtensionExport.cs", ExtensionExport),
		(RedirectFile, Redirect),
		("NuGet.Config", NuGetConfig),
		// They keep files of the same name in the folders above out of the build.
		("Directory.Build.props", "<Project />\n"),
		("Directory.Build.targets", "<Project />\n"),
		("Directory.Packages.props", "<Project />\n"),
		.._SourceFiles.Select(static name => (name, Resource(name))),
	];

	/// <summary>Names the folder in which programs with the same packages are built, whatever their versions.</summary>
	public static string Key(ImmutableArray<PackageDto> packages) => Hash(hash =>
	{
		foreach (var package in packages)
		{
			AddText(hash, package.Id.ToLowerInvariant());
		}
	});

	/// <summary>
	/// Names a finished program: another content of anything that goes into it gives another name.
	/// </summary>
	public string ContentHash(ImmutableArray<PackageDto> packages) => Hash(hash =>
	{
		AddText(hash, $"{RuntimeInformation.OSArchitecture} {Environment.OSVersion.Platform}");
		foreach (var (name, text) in Files(packages))
		{
			AddText(hash, name);
			AddText(hash, text);
		}
	});

	/// <summary>
	/// Stands for all files that go into a package of the user's code, also those that a project names in other folders.
	/// Only the solution's folder is watched, so a change elsewhere counts with the next build.
	/// </summary>
	/// <exception cref="ProfileException">A file can't be read.</exception>
	public string SourceHash(CodeSolution solution) =>
		HashFiles(solution.Folder, WithReferences(solution.Folder), $"{solution.Id} {version}");

	private static IEnumerable<string> WithReferences(string solution)
	{
		string[] files = [..SourceFiles(solution)];
		return files.Concat(SourceReferences.Outside(files, solution));
	}

	/// <summary>Stands for what a build has made, and for the project, which says what else is in the package.</summary>
	/// <exception cref="ProfileException">A file can't be read.</exception>
	public static string OutputHash(string folder, string projectFile) =>
		HashFiles(folder, Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal), File.ReadAllText(projectFile));

	private static string HashFiles(string folder, IEnumerable<string> files, string more)
	{
		try
		{
			return Hash(hash =>
			{
				AddText(hash, more);
				foreach (var file in files)
				{
					AddText(hash, Path.GetRelativePath(folder, file));
					// An editor may be writing it right now.
					using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
					AddText(hash, Convert.ToHexString(SHA256.HashData(stream)));
				}
			});
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error, Code = "custom.folder", Path = string.Empty,
				Message = $"Your own code can’t be read: {exception.Message}",
			});
		}
	}

	private static IEnumerable<string> SourceFiles(string solution)
	{
		return Below(solution, isTop: true).Order(StringComparer.Ordinal);

		static IEnumerable<string> Below(string folder, bool isTop) =>
			Directory.EnumerateFiles(folder).Where(static file => Path.GetExtension(file) is not (".md" or ".user"))
				.Concat(Directory.EnumerateDirectories(folder).Where(sub => IsSource(Path.GetFileName(sub), isTop)).SelectMany(static sub => Below(sub, isTop: false)));

		static bool IsSource(string name, bool isTop) =>
			SourceReferences.IsSource(name) && !(isTop && name == CustomCodeTemplate.TestsProject);
	}

	private static string Hash(Action<IncrementalHash> add)
	{
		using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
		add(hash);
		// Short, because Windows still has programs that can't use long paths.
		return Convert.ToHexStringLower(hash.GetHashAndReset().AsSpan(0, 12));
	}

	// With the length, two texts can't be taken for two others.
	private static void AddText(IncrementalHash hash, string text)
	{
		var bytes = Encoding.UTF8.GetBytes(text);
		hash.AppendData(BitConverter.GetBytes(bytes.Length));
		hash.AppendData(bytes);
	}

	private static string Resource(string name)
	{
		using var stream = typeof(HostProject).Assembly.GetManifestResourceStream(ResourceFolder + name)
		                   ?? throw new InvalidOperationException($"The file {name} is missing in this program.");
		using var reader = new StreamReader(stream);
		return reader.ReadToEnd();
	}

	private static string Escape(string text) => SecurityElement.Escape(text);

	private string Project(ImmutableArray<PackageDto> all)
	{
		string[] ours = [..DevicePackages, "SharpSticks.Profiles", "SharpSticks.Generators"];
		var packages = all.Where(package => !ours.Contains(package.Id, StringComparer.OrdinalIgnoreCase)).ToArray();
		return $"""
		        <Project Sdk="Microsoft.NET.Sdk">
		          <!-- SharpSticks writes this file. -->
		          <PropertyGroup>
		            <OutputType>Exe</OutputType>
		            <TargetFramework>net11.0</TargetFramework>
		            <AssemblyName>sharpsticks-host</AssemblyName>
		            <RootNamespace>SharpSticks.App</RootNamespace>
		            <LangVersion>preview</LangVersion>
		            <Nullable>enable</Nullable>
		            <ImplicitUsings>enable</ImplicitUsings>
		            <InvariantGlobalization>true</InvariantGlobalization>
		            <UseAppHost>false</UseAppHost>
		            <!-- One extension can ask for the release of another one, and a debug version of that counts as older. -->
		            <NoWarn>$(NoWarn);NU1605</NoWarn>
		          </PropertyGroup>
		          <ItemGroup>
		        {Items(ours.Select(id => $"""<PackageReference Include="{id}" Version="[{Escape(version)}]" />"""))}
		        {Items(packages.Select(static package => $"""<PackageReference Include="{Escape(package.Id)}" Version="[{Escape(package.Version)}]" />"""))}
		          </ItemGroup>
		          <!-- Tells the program which types came with which package. -->
		          <Target Name="WriteExtensionList" AfterTargets="Build" DependsOnTargets="ResolveReferences">
		            <ItemGroup>
		        {Items(packages.Select(static package => $"""<_Extension Include="@(ReferencePath)" Condition="'%(ReferencePath.NuGetPackageId)' == '{Escape(package.Id)}'" />"""), "      ")}
		            </ItemGroup>
		            <WriteLinesToFile File="$(OutDir)extensions.txt" Overwrite="true" Lines="@(_Extension->'%(Filename)|%(NuGetPackageId)|%(NuGetPackageVersion)')" />
		          </Target>
		        </Project>

		        """;

		static string Items(IEnumerable<string> lines, string indent = "    ") => string.Join('\n', lines.Select(line => indent + line));
	}

	/// <summary>The text of the <see cref="RedirectFile"/>. The user's projects are built with it too.</summary>
	public const string Redirect =
		"""
		<Project>
		  <PropertyGroup>
		    <_HostName>$(MSBuildProjectName)-$([MSBuild]::StableStringHash('$(MSBuildProjectFullPath)').ToString('x'))</_HostName>
		    <_HostName Condition="'$(MSBuildProjectFullPath)' == '$(MSBuildThisFileDirectory)host.csproj'">host</_HostName>
		    <BaseIntermediateOutputPath>$(MSBuildThisFileDirectory)obj\$(_HostName)\</BaseIntermediateOutputPath>
		    <BaseOutputPath>$(MSBuildThisFileDirectory)bin\$(_HostName)\</BaseOutputPath>
		    <!-- What the user's own builds have left in the project's folder. -->
		    <DefaultItemExcludes>$(DefaultItemExcludes);bin/**;obj/**</DefaultItemExcludes>
		  </PropertyGroup>
		</Project>

		""";

	private string NuGetConfig =>
		$"""
		 <?xml version="1.0" encoding="utf-8"?>
		 <configuration>
		   <packageSources>
		     <clear />
		 {Lines(static (name, folder) => $"""    <add key="{name}" value="{Escape(folder)}" />""")}
		     <add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3" />
		   </packageSources>
		   <packageSourceMapping>
		     <clear />
		 {Lines(static (name, _) => $"""    <packageSource key="{name}"><package pattern="*" /></packageSource>""")}
		     <packageSource key="nuget.org">
		       <package pattern="*" />
		     </packageSource>
		   </packageSourceMapping>
		 </configuration>

		 """;

	private string Lines(Func<string, string, string> line) =>
		string.Join('\n', packageFolders.Select((folder, index) => line($"sharpsticks-local-{index + 1}", folder)));
}
