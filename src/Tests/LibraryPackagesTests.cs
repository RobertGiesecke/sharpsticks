using SharpSticks.Profiles;

namespace SharpSticks.Tests;

public sealed class LibraryPackagesTests
{
	/// <summary>A new project of the library would otherwise be offered as an extension.</summary>
	[Fact]
	public void Projects_AreAllThatArePacked()
	{
		var packed = Directory.GetDirectories(Path.Combine(RepositoryFolder.Path, "src")).Select(static folder => Path.Combine(folder, Path.GetFileName(folder) + ".csproj"))
			.Where(static project => File.Exists(project) && !File.ReadAllText(project).Contains("<IsPackable>false</IsPackable>", StringComparison.Ordinal))
			.Select(static project => Path.GetFileNameWithoutExtension(project)).Order(StringComparer.Ordinal);
		Assert.Equal(packed, LibraryPackages.Projects.Order(StringComparer.Ordinal));
	}

	[Theory]
	[InlineData("SharpSticks.Editor", true)]
	[InlineData("sharpsticks.platforminput", true)]
	[InlineData("SharpSticks.Overlay.Integration", false)]
	[InlineData("SharpSticks.Virpil", false)]
	[InlineData("SharpSticks.SC.Telemetry", false)]
	[InlineData("Contoso.Editor", false)]
	public void Has_GoesByTheWholeName(string id, bool isLibrary) => Assert.Equal(isLibrary, LibraryPackages.Has(id));
}
