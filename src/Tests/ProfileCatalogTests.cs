using SharpSticks.App;
using SharpSticks.Profiles;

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

	/// <summary>
	/// While a file is replaced, Windows can leave it out of the list of its folder, although it is there all the time. A profile that
	/// seems gone would be stopped, and an edit of it couldn't be saved.
	/// </summary>
	[Fact]
	public void AFileThatTheListLeavesOut_IsStillThere()
	{
		var (one, two, library) = (Path.Combine(_Folder, "one.json"), Path.Combine(_Folder, "two.json"), Path.Combine(_Folder, DeviceLibrary.FileName));
		File.WriteAllText(one, """{ "formatVersion": 1, "id": "one", "name": "First" }""");
		File.WriteAllText(two, """{ "formatVersion": 1, "id": "two", "name": "Second" }""");
		File.WriteAllText(library, """{ "formatVersion": 1, "fileKind": "devices", "devices": {} }""");
		HashSet<string> left = [];
		var catalog = new ProfileCatalog(_Folder) { List = folder => Directory.EnumerateFiles(folder, "*.json").Where(file => !left.Contains(file)) };
		var store = new ProfileStore(catalog, static () => null);
		store.Refresh();
		var before = catalog.Read();
		Assert.Equal(["First", "Second"], before.Select(static entry => entry.Name));

		left.UnionWith([one, library]);
		Assert.Equal(before, catalog.Read());
		AssertNothingChanged(store.Refresh());
		File.WriteAllText(one, """{ "formatVersion": 1, "id": "one", "name": "Changed" }""");
		Assert.Equal("Changed", store.Find("one")!.Name);

		// Really gone is gone at once, also if the list has just left it out, and it doesn't come back.
		store.Refresh();
		File.Delete(one);
		File.Delete(library);
		Assert.Null(store.Find("one"));
		var gone = store.Refresh();
		Assert.Equal(["one"], gone.Removed);
		Assert.Equal([DeviceLibrary.FileName], gone.DeviceFiles);
		left.Clear();
		Assert.Equal("Second", Assert.Single(catalog.Read()).Name);
		File.Move(two, one);
		Assert.Equal(one, Assert.Single(catalog.Read()).Path);

		void AssertNothingChanged(FolderChanges changes)
		{
			Assert.Empty(changes.Changed);
			Assert.Empty(changes.Removed);
			Assert.Empty(changes.DeviceFiles);
			Assert.False(changes.IsListChanged);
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