using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Which device file is the library of a PC, if there are some from before. All devices here are made up.</summary>
public sealed class OneLibraryTests : IDisposable
{
	private const string Old = "My devices.devices.json";
	private const string Broken = """{ "formatVersion": 1, "fileKind": "devices", "devices": 5 }""";

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	/// <summary>The app is started.</summary>
	private ProfileStore Open() => new(new(_Folder), static () => null);

	private string PathOf(string file) => Path.Combine(_Folder, file);

	private void Write(string file, params string[] sticks) => File.WriteAllText(PathOf(file),
		$$"""{ "formatVersion": 1, "fileKind": "devices", "devices": { {{string.Join(", ", sticks.Select(static stick => $$"""
			"{{stick}}": { "name": "{{stick}}" }
			"""))}} } }""");

	private static string Text(string id, string? file) =>
		$$"""{ "formatVersion": 1, "id": "{{id}}", "name": "{{id}}", {{(file is null ? null : $"\"deviceFile\": \"{file}\", ")}}"layers": [ { "id": "main" } ], "routes": [] }""";

	/// <param name="file">What the profile follows. Null for none.</param>
	/// <param name="branches">What its other branches follow.</param>
	private void Profile(string id, string? file, params string?[] branches)
	{
		var store = Open();
		store.Create(id, Text(id, file));
		foreach (var other in branches)
		{
			store.CreateBranch(id, BranchList.MainId, "Other", Text(id, other));
		}
	}

	[Fact]
	public void WithoutAny_ItIsTheUsualOne()
	{
		Assert.Equal(DeviceLibrary.FileName, Open().LibraryFile());
		Profile("one", null);
		Assert.Equal(DeviceLibrary.FileName, Open().LibraryFile());
	}

	[Fact]
	public void TheOnlyFile_IsIt()
	{
		Write(Old, "stick");
		Assert.Equal(Old, Open().LibraryFile());
	}

	/// <summary>The one of before has two profiles, and the third one follows the new one now.</summary>
	[Theory]
	[InlineData(Old, DeviceLibrary.FileName)]
	[InlineData(DeviceLibrary.FileName, Old)]
	[InlineData("a.devices.json", "b.devices.json")]
	[InlineData("b.devices.json", "a.devices.json")]
	public void TheOneThatMostProfilesFollow_IsIt_AndStaysIt(string most, string other)
	{
		Write(most, "stick");
		Write(other, "stick", "pedals", "throttle");
		Profile("one", most);
		Profile("two", most);
		Profile("three", other);
		Assert.Equal(most, Open().LibraryFile());

		// Not by itself, whatever happens to the profiles later.
		Profile("four", other);
		Profile("five", other);
		Assert.Equal(most, Open().LibraryFile());

		// But if it is gone and nobody needs it.
		File.Delete(PathOf(most));
		Assert.Equal(most, Open().LibraryFile());
		File.WriteAllText(Open().Find("one")!.Path, Text("one", other));
		File.WriteAllText(Open().Find("two")!.Path, Text("two", other));
		Assert.Equal(other, Open().LibraryFile());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void EachBranchCounts_AsItIsNow(bool isDraft)
	{
		Write(Old, "stick");
		Write(DeviceLibrary.FileName, "stick", "pedals");
		Profile("one", Old);
		Profile("two", DeviceLibrary.FileName);
		Profile("three", null, isDraft ? null : Old);
		if (isDraft)
		{
			Open().WriteDraft("three", BranchList.MainId, $$"""{ "document": {{Text("three", Old)}} }""");
		}

		Assert.Equal(Old, Open().LibraryFile());
	}

	[Theory]
	[InlineData(Old, DeviceLibrary.FileName)]
	[InlineData(DeviceLibrary.FileName, Old)]
	public void IfAsManyFollowEach_TheOneWithMoreInItIsIt(string more, string less)
	{
		Write(less, "stick");
		Write(more, "stick", "pedals");
		Profile("one", more);
		Profile("two", less);
		Assert.Equal(more, Open().LibraryFile());
	}

	/// <summary>It can be readable again a moment later, so nothing is decided for good.</summary>
	[Theory]
	[InlineData(Broken)]
	[InlineData("{ half of")]
	public void OneThatCantBeRead_IsThere(string text)
	{
		File.WriteAllText(PathOf(Old), text);
		Assert.Equal(Old, Open().LibraryFile());
		Assert.Equal([Old], Open().DeviceFiles());

		Write(DeviceLibrary.FileName, "stick");
		Profile("one", Old);
		Assert.Equal(Old, Open().LibraryFile());

		Write(Old, "stick");
		Profile("two", DeviceLibrary.FileName);
		Profile("three", DeviceLibrary.FileName);
		Assert.Equal(DeviceLibrary.FileName, Open().LibraryFile());
	}

	[Fact]
	public void WhileAProfileCantBeRead_NothingIsDecidedForGood()
	{
		Write(Old, "stick");
		Write(DeviceLibrary.FileName, "stick", "pedals");
		Profile("one", Old);
		Profile("two", DeviceLibrary.FileName);
		File.WriteAllText(PathOf("three.sharpsticks.json"), "{ half of");
		Assert.Equal(DeviceLibrary.FileName, Open().LibraryFile());

		File.WriteAllText(PathOf("three.sharpsticks.json"), Text("three", Old));
		Assert.Equal(Old, Open().LibraryFile());
	}

	/// <summary>A profile that follows a file which isn't one, or which is outside of the folder, doesn't make it the library.</summary>
	[Theory]
	[InlineData("two.sharpsticks.json")]
	[InlineData("../other.devices.json")]
	public void NoOtherFile_BecomesIt(string file)
	{
		Profile("two", null);
		Profile("one", file);
		Assert.Equal(DeviceLibrary.FileName, Open().LibraryFile());

		Write(Old, "stick");
		Assert.Equal(Old, Open().LibraryFile());
	}

	/// <summary>Its copies are its own, and the app makes it again under its name.</summary>
	[Theory]
	[InlineData(null)]
	[InlineData(Broken)]
	public void ItsCopy_TakesItsPlace(string? text)
	{
		Write(Old, "stick");
		Profile("one", Old);
		var store = Open();
		store.Refresh();
		Assert.Equal((Old, null), (store.LibraryFile(), store.LibraryCopy()));

		// The copy of another device file isn't one of the library.
		Write("other.devices.json", "throttle");
		store.Refresh();
		File.Delete(PathOf("other.devices.json"));
		store.Refresh();
		Assert.Null(store.LibraryCopy());

		var was = File.ReadAllText(PathOf(Old));
		if (text is null)
		{
			File.Delete(PathOf(Old));
		}
		else
		{
			File.WriteAllText(PathOf(Old), text);
		}

		store.Refresh();
		var copy = store.LibraryCopy()!;
		Assert.Equal(was, store.ReadLibraryCopy(copy));
		Assert.True(store.RenewLibrary(was, out var kept));
		Assert.Equal(was, File.ReadAllText(PathOf(Old)));
		Assert.False(File.Exists(PathOf(DeviceLibrary.FileName)));

		Assert.True(store.TakeBackLibrary(was, kept));
		Assert.Equal(text, File.Exists(PathOf(Old)) ? File.ReadAllText(PathOf(Old)) : null);
	}

	/// <summary>Two pages, also when one of them asks for a library that is there but can't be read.</summary>
	[Theory]
	[InlineData(null)]
	[InlineData(Broken)]
	[InlineData("{ half of")]
	public void NoneIsMadeBesideIt(string? text)
	{
		Write(Old, "stick");
		if (text is not null)
		{
			File.WriteAllText(PathOf(Old), text);
		}

		var was = File.ReadAllText(PathOf(Old));
		using var session = new EditorSession(Open(), "secret");
		session.Handle(EditorHello.Text);
		var reply = JsonElement.Parse(session.Handle($$"""{ "type": "deviceFile.create", "id": 2, "name": "library", "library": true, "document": { "formatVersion": 1, "fileKind": "devices", "devices": {} } }""")!);
		Assert.Equal("deviceFile.exists", reply.GetProperty("code").GetString());
		Assert.Equal(was, File.ReadAllText(PathOf(Old)));
		Assert.Equal([Old], Directory.GetFiles(_Folder, "*.devices.json").Select(static path => Path.GetFileName(path)));
		Assert.Equal(Old, JsonElement.Parse(session.Handle("""{ "type": "deviceFiles.get", "id": 3 }""")!).GetProperty("library").GetString());
	}
}
