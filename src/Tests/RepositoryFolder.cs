namespace SharpSticks.Tests;

/// <summary>The folder of the repository that the tests were built in.</summary>
public sealed class RepositoryFolder
{
	/// <summary>Found from the program of the tests. A release build writes /_/ in place of the path of a source file.</summary>
	public static string Path { get; } = Find();

	private static string Find()
	{
		var folder = AppContext.BaseDirectory;
		while (!File.Exists(System.IO.Path.Combine(folder, "SharpSticks.slnx")))
		{
			folder = System.IO.Path.GetDirectoryName(folder) ?? throw new DirectoryNotFoundException("The tests don't run inside the repository.");
		}

		return folder;
	}

	/// <summary>Such a test passes until the next release is built.</summary>
	[Fact]
	public void NoTest_LooksForItByThePathOfItsSource()
	{
		const string Attribute = "[CallerFile" + "Path]";
		var tests = Directory.GetFiles(System.IO.Path.Combine(Path, "src", "Tests"), "*.cs", SearchOption.AllDirectories);

		Assert.NotEmpty(tests);
		Assert.DoesNotContain(tests, static file => File.ReadAllText(file).Contains(Attribute, StringComparison.Ordinal));
	}
}
