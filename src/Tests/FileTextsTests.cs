using System.Text;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Each file of the profile folder is kept once.</summary>
public sealed class FileTextsTests : IDisposable
{
	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-texts").FullName;

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	private string PathOf(string name) => Path.Combine(_Folder, name);

	/// <summary>As if it had been there for long.</summary>
	private string Write(string name, string text, int secondsAgo = 60)
	{
		var path = PathOf(name);
		File.WriteAllText(path, text);
		File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-secondsAgo));
		return path;
	}

	// Large enough that its text has more than 85,000 bytes, which no small collection takes away.
	private static string Devices(string name = "Stick") =>
		$$"""{ "formatVersion": 1, "fileKind": "devices", "devices": { {{string.Join(", ", Enumerable.Range(0, 900).Select(number => $$""" "d{{number}}": { "name": "{{name}} {{number}} with a long name of its own" } """))}} } }""";

	[Fact]
	public void TheSameFile_IsTheSameText_AndLeavesNothingBehind()
	{
		var (texts, path, json) = (new FileTexts(), Write("a.json", Devices()), Devices());
		Assert.True(json.Length * sizeof(char) > 85_000);
		var first = texts.Read(path);
		Assert.Equal(json, first);
		texts.Read(path);
		var before = GC.GetAllocatedBytesForCurrentThread();
		for (var round = 0; round < 10; round++)
		{
			Assert.Same(first, texts.Read(path));
		}

		// Opening a file takes a few hundred bytes.
		Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 10 * 1500);
	}

	[Fact]
	public void AChange_IsSeen_AlsoWithTheSameTimeAndSize()
	{
		var (texts, path) = (new FileTexts(), Write("a.json", Devices()));
		texts.Read(path);

		var written = File.GetLastWriteTimeUtc(path);
		File.WriteAllText(path, Devices("Stock"));
		File.SetLastWriteTimeUtc(path, written);
		Assert.Equal(Devices("Stock"), texts.Read(path));
	}

	[Fact]
	public void AChangedFile_IsReadAgain()
	{
		var (texts, path) = (new FileTexts(), Write("a.json", "one"));
		Assert.Equal("one", texts.Read(path));
		Write("a.json", "two", secondsAgo: 30);
		Assert.Equal("two", texts.Read(path));
		Write("a.json", "three", secondsAgo: 30);
		Assert.Equal("three", texts.Read(path));
		File.Delete(path);
		Assert.Null(texts.ReadOrNull(path));
		Assert.Throws<FileNotFoundException>(() => texts.ReadAtOnce(path));
	}

	/// <summary>An editor can write a file with a mark at its beginning, or not in UTF-8 at all.</summary>
	[Fact]
	public void EveryEncoding_IsReadAsBefore()
	{
		foreach (var encoding in (Encoding[])[new UTF8Encoding(true), new UTF8Encoding(false), Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32])
		{
			var path = PathOf("a.json");
			File.WriteAllText(path, "Höhe über Grund", encoding);
			Assert.Equal(SafeRead.Text(path), new FileTexts().Read(path));
			Assert.Equal("Höhe über Grund", new FileTexts().Read(path));
		}

		File.WriteAllBytes(PathOf("broken.json"), [(byte)'a', 0xFF, (byte)'b']);
		Assert.Equal(SafeRead.Text(PathOf("broken.json")), new FileTexts().Read(PathOf("broken.json")));
		File.WriteAllBytes(PathOf("empty.json"), []);
		Assert.Empty(new FileTexts().Read(PathOf("empty.json")));
	}

	/// <summary>Everything that the page asks for begins with the library. That must not read the device files again each time.</summary>
	[Fact]
	public void TheLibrary_IsFound_WithoutReadingItAgain()
	{
		Write("My devices.devices.json", Devices());
		Write("other.devices.json", Devices("Other"));
		var store = new ProfileStore(new(_Folder), static () => null);
		store.SetLibrary("My devices.devices.json", []);
		store.LibraryFile();
		var before = GC.GetAllocatedBytesForCurrentThread();
		Assert.Equal("My devices.devices.json", store.LibraryFile());
		Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 10_000);

		// The first look reads the other one.
		store.DeviceFiles();
		before = GC.GetAllocatedBytesForCurrentThread();
		Assert.Equal(2, store.DeviceFiles().Length);
		Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 20_000);
	}
}
