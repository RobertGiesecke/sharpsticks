using System.Security;
using SharpSticks.Profiles;

namespace SharpSticks.App;

// The solution for the types of an imported script.
internal static partial class CustomCodeTemplate
{
	/// <summary>What the script asks for: packages, and what it can name without a using directive.</summary>
	private const string ScriptProperties = "Script.props";

	public static IEnumerable<(string Name, string Text)> ScriptFiles(string id, string version, ScriptClasses script, bool isCopy) =>
	[
		($"{id}.slnx", Lines(
			$"""
			 <Solution>
			   <Project Path="{ExtensionsProject}/{ExtensionsProject}.csproj" />
			 </Solution>

			 """)),
		("NuGet.Config", Lines(NuGetConfig)),
		("Directory.Build.props", Lines(BuildProperties)),
		(CentralVersionsFile, Lines(CentralVersions)),
		(OurVersionsFile, OurVersions(version)),
		($"{ExtensionsProject}/{ExtensionsProject}.csproj", Lines(Extensions(id).Replace("</Project>",
			$"""
			   <!-- The packages that the script uses. -->
			   <Import Project="{ScriptProperties}" />
			 </Project>
			 """))),
		($"{ExtensionsProject}/Exports.cs", Code("Exports.cs", id)),
		..CodeOf(id, script, isCopy),
	];

	/// <summary>The files that change with the script.</summary>
	public static IEnumerable<(string Name, string Text)> CodeOf(string id, ScriptClasses script, bool isCopy) =>
	[
		($"{ExtensionsProject}/{CodeFile(script)}", Lines(script.ToFile(ExtensionId.NamespaceOf(id), isCopy
			? [$"Copied from {script.FileName}. This code is yours: SharpSticks doesn’t look at the script anymore."]
			: [$"The types of {script.FileName}. SharpSticks writes this file again with “Pack again”, so change the script and not this."]))),
		($"{ExtensionsProject}/{ScriptProperties}", Lines(Properties(script))),
	];

	private static string CodeFile(ScriptClasses script) =>
		Path.GetFileNameWithoutExtension(script.FileName) is { Length: > 0 } name && !name.Equals("Exports", StringComparison.OrdinalIgnoreCase) ? name + ".cs" : "Script.cs";

	private static string Properties(ScriptClasses script) =>
		$"""
		 <Project>
		   <PropertyGroup>
		     <AllowUnsafeBlocks>{(script.AllowsUnsafe ? "true" : "false")}</AllowUnsafeBlocks>
		     <CentralPackageFloatingVersionsEnabled>true</CentralPackageFloatingVersionsEnabled>
		   </PropertyGroup>

		   <ItemGroup>
		     <PackageReference Include="SharpSticks.Config" />
		     <PackageReference Include="SharpSticks.InputSynthesis" />
		     <PackageReference Include="SharpSticks.OutputAbstractions" />
		     <PackageReference Include="SharpSticks.Shared" />
		 {string.Concat(script.Packages.Select(static package => $"    <PackageReference Include=\"{package.Id}\" VersionOverride=\"{SecurityElement.Escape(package.Version ?? "*")}\" />\n"))}  </ItemGroup>

		   <!-- A script can name these without a using directive. -->
		   <ItemGroup>
		     <Using Include="SharpSticks.Config" />
		     <Using Include="SharpSticks.InputAbstractions" />
		     <Using Include="SharpSticks.InputSynthesis" />
		     <Using Include="SharpSticks.OutputAbstractions" />
		     <Using Include="SharpSticks.Shared" />
		     <Using Include="SharpSticks.InputAbstractions.Macros" Static="true" />
		   </ItemGroup>
		 </Project>

		 """;
}
