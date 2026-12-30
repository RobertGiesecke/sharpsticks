using SharpSticks.App;

namespace SharpSticks.Tests;

/// <summary>The list of the profiles, which is read anew for every request.</summary>
public sealed class ProfileCatalogTests : IDisposable
{
	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-catalog").FullName;
	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	/// <summary>It is only parsed again when its text is another one, whatever its time and its size say.</summary>
	[Fact]
	public void AFile_IsReadAnew_AlsoWithTheSameTimeAndSize()
	{
		var path = Path.Combine(_Folder, "one.sharpsticks.json");
		var catalog = new ProfileCatalog(_Folder);
		var time = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
		Write("""{ "formatVersion": 1, "id": "one", "name": "First" }""");
		var first = Assert.Single(catalog.Read());
		Assert.Equal("First", first.Name);
		Assert.Same(first, Assert.Single(catalog.Read()));

		Write("""{ "formatVersion": 1, "id": "one", "name": "Other" }""");
		Assert.Equal("Other", Assert.Single(catalog.Read()).Name);

		Write("{ broken");
		Assert.False(Assert.Single(catalog.Read()).IsReadable);
		Write("""{ "formatVersion": 1, "fileKind": "devices", "devices": {} }""");
		Assert.Empty(catalog.Read());
		Assert.Empty(catalog.Read());
		Write("""{ "formatVersion": 1, "id": "one", "name": "First" }""");
		Assert.Equal(first, Assert.Single(catalog.Read()));

		void Write(string text)
		{
			File.WriteAllText(path, text);
			File.SetLastWriteTimeUtc(path, time);
		}
	}

	/// <summary>Whether a profile has a twin depends on the other files, so it is not kept.</summary>
	[Fact]
	public void ATwin_IsNoticed_AndForgottenWhenItIsGone()
	{
		var catalog = new ProfileCatalog(_Folder);
		var (one, two) = (Path.Combine(_Folder, "one.json"), Path.Combine(_Folder, "two.json"));
		File.WriteAllText(one, """{ "formatVersion": 1, "id": "one", "name": "First" }""");
		Assert.False(Assert.Single(catalog.Read()).HasTwin);
		File.Copy(one, two);
		Assert.All(catalog.Read(), static entry => Assert.True(entry.HasTwin));
		File.Delete(two);
		Assert.False(Assert.Single(catalog.Read()).HasTwin);
	}
}