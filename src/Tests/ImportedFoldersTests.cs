using SharpSticks.Profiles;

namespace SharpSticks.Tests;

public sealed class ImportedFoldersTests : IDisposable
{
	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks-imports-").FullName;

	public void Dispose() => Directory.Delete(_Home, recursive: true);

	private ImportedFolders Folders => new() { Home = _Home, Variable = name => name == "PLACE" ? _Home : null };

	private void Write(string path, int age)
	{
		var file = Path.Combine(_Home, path);
		Directory.CreateDirectory(Path.GetDirectoryName(file)!);
		File.WriteAllText(file, string.Empty);
		File.SetLastWriteTimeUtc(file, DateTime.UnixEpoch.AddDays(100 - age));
	}

	[Fact]
	public void TheFilesInTheUsualFolders_AreListedOnce_TheNewestFirst()
	{
		Write("other/old.xml", 3);
		Write("other/new.XML", 1);
		Write("other/note.txt", 0);
		Write("other/deep/hidden.xml", 0);
		var found = Folders.Find([new() { Name = "File", Extensions = [".xml"], Folders = [$"%PLACE%{Path.DirectorySeparatorChar}other", "~/other", "~/missing", "%UNKNOWN%/other"] }]);
		Assert.Equal(["new.XML", "old.xml"], found.Select(static file => Path.GetFileName(file.Path)));
	}

	[Theory]
	[InlineData(@"\\server\share")]
	[InlineData("//server/share")]
	[InlineData("relative")]
	[InlineData("%UNKNOWN%")]
	public void OtherPlaces_ArentLookedAt(string folder) => Assert.Null(Folders.FolderOf(folder));
}
