using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>The copies of the device library that the app keeps by itself. All devices here are made up.</summary>
public sealed class LibraryCopyTests : IDisposable
{
	private const string Broken = """{ "formatVersion": 1, "fileKind": "devices", "devices": 5 }""";

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly Days _Clock = new();
	private readonly EditorServices _Services = new();
	private ProfileStore _Store;

	public LibraryCopyTests()
	{
		_Store = Open();
		Assert.True(_Store.RenewLibrary(Library("0"), out _));
	}

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	/// <summary>The app is started, and has looked at the folder.</summary>
	private ProfileStore Open()
	{
		var store = new ProfileStore(new(_Folder), static () => null) { Clock = _Clock };
		store.Refresh();
		return store;
	}

	private sealed class Days : TimeProvider
	{
		public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
		public override DateTimeOffset GetUtcNow() => Now;
		public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
		public void Pass(double hours) => Now = Now.AddHours(hours);
	}

	private static string Library(string name) => $$"""{ "formatVersion": 1, "fileKind": "devices", "devices": { "stick": { "name": "{{name}}" } } }""";

	private string FilePath => Path.Combine(_Folder, DeviceLibrary.FileName);
	private string CopiesFolder => Path.Combine(_Folder, "library-copies");

	/// <summary>What the copies call the stick, the oldest first.</summary>
	private string[] Copies => !Directory.Exists(CopiesFolder) ? []
		: [..Directory.GetFiles(CopiesFolder).Where(static path => StoredVersion.Parse(Path.GetFileNameWithoutExtension(path)) is not null).Order(StringComparer.Ordinal).Select(NameIn)];

	private static string NameIn(string path) => ProfileJson.ParseDevices(File.ReadAllText(path)).Devices!["stick"].Name!;

	private void Save(string name) => _Store.WriteDeviceFile(DeviceLibrary.FileName, Library(name));

	/// <summary>Another program does something to the file, and the app notices it.</summary>
	/// <param name="text">Null deletes it.</param>
	private void ChangeOutside(string? text)
	{
		if (text is null)
		{
			File.Delete(FilePath);
		}
		else
		{
			File.WriteAllText(FilePath, text);
		}

		_Store.Refresh();
	}

	[Fact]
	public void BeforeTheFirstChangeOfADay_ThereIsACopy()
	{
		Assert.Empty(Copies);
		Save("1");
		Assert.Equal(["0"], Copies);
		_Clock.Pass(1);
		Save("2");
		Assert.Equal(["0"], Copies);

		_Clock.Pass(24);
		Save("3");
		_Clock.Pass(1);
		Save("4");
		Assert.Equal(["0", "2"], Copies);
		Assert.Equal(_Clock.Now.AddHours(-1), _Store.LibraryCopy()!.SavedAt);
	}

	[Fact]
	public void AChangeByAnotherProgram_CountsToo()
	{
		ChangeOutside(Library("theirs"));
		Assert.Equal(["0"], Copies);
		Save("1");
		Assert.Equal(["0"], Copies);

		// It was changed while the app wasn't running, so nobody knows what it was before.
		File.WriteAllText(FilePath, Library("later"));
		_Clock.Pass(24);
		_Store = Open();
		Save("2");
		Assert.Equal(["0", "later"], Copies);
	}

	[Fact]
	public void NoMoreThanTenStay()
	{
		for (var day = 1; day <= 12; day++)
		{
			Save($"{day}");
			_Clock.Pass(24);
		}

		Assert.Equal(["2", "3", "4", "5", "6", "7", "8", "9", "10", "11"], Copies);

		// The first copy of a day and what was there last, and still ten in all.
		Save("13");
		_Clock.Pass(1);
		ChangeOutside(null);
		Assert.Equal(["4", "5", "6", "7", "8", "9", "10", "11", "12", "13"], Copies);
	}

	[Theory]
	[InlineData(null)]
	[InlineData(Broken)]
	[InlineData("{ half of")]
	public void WhatIsLost_IsKeptAsItWasLast(string? text)
	{
		Save("1");
		_Clock.Pass(1);
		Save("2");
		ChangeOutside(text);
		Assert.Equal(["0", "2"], Copies);

		// Somebody tries to repair it by hand, again and again.
		for (var time = 1; time <= 12; time++)
		{
			_Clock.Pass(0.1);
			ChangeOutside(Library($"try {time}"));
			ChangeOutside(text);
		}

		Assert.Equal(["0", "try 12"], Copies);
	}

	[Fact]
	public void ACopyThatCantBeRead_IsNotOffered()
	{
		Assert.Null(_Store.LibraryCopy());
		Save("1");
		var good = _Store.LibraryCopy()!;
		_Clock.Pass(24);
		Save("2");
		var bad = _Store.LibraryCopy()!;
		Assert.NotEqual(good, bad);

		File.WriteAllText(Path.Combine(CopiesFolder, bad.Version + ".json"), "{ half of");
		Assert.Equal(good, _Store.LibraryCopy());
		Assert.Null(_Store.ReadLibraryCopy(bad));
	}

	/// <summary>An edit is saved all the same, and what a crash left is cleaned up with the next copy.</summary>
	[Fact]
	public void HalfACopy_IsNone()
	{
		File.WriteAllText(CopiesFolder, "A file is in the way.");
		Save("1");
		Assert.Equal("1", NameIn(FilePath));
		File.Delete(CopiesFolder);

		var half = Path.Combine(Directory.CreateDirectory(CopiesFolder).FullName, "20261130-090000-000.json.new");
		File.WriteAllText(half, "{ half of");
		Assert.Null(_Store.LibraryCopy());
		Save("2");
		Assert.Equal(["1"], Copies);
		Assert.False(File.Exists(half));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void AFileThatCantBeRead_IsKeptUnderAnotherName(bool byAnEdit)
	{
		ChangeOutside(Broken);
		if (byAnEdit)
		{
			Save("1");
		}
		else
		{
			Assert.True(_Store.RenewLibrary(Library("1"), out _));
		}

		Assert.Equal("1", NameIn(FilePath));
		var kept = Assert.Single(Directory.GetFiles(CopiesFolder, "unreadable-*"));
		Assert.Equal(Broken, File.ReadAllText(kept));

		// Whatever comes later.
		for (var day = 1; day <= 12; day++)
		{
			_Clock.Pass(24);
			Save($"{day}");
		}

		Assert.Equal(Broken, File.ReadAllText(kept));
		Assert.Equal(10, Copies.Length);
		Assert.False(_Store.RenewLibrary(Library("other"), out _));
	}

	[Fact]
	public void TheCopies_AreNoDeviceFilesAndNoProfiles()
	{
		Save("1");
		ChangeOutside(null);
		Assert.NotEmpty(Copies);
		Assert.Empty(_Store.DeviceFiles());
		Assert.Empty(_Store.List());
	}

	/// <summary>Two windows. One uses the copy, and the other hears of it.</summary>
	[Theory]
	[InlineData(null)]
	[InlineData(Broken)]
	public void TheCopy_TakesThePlaceOfTheLibrary(string? text)
	{
		var events = new List<JsonElement>();
		using var first = new EditorSession(_Store, "secret") { Services = _Services };
		using var second = new EditorSession(_Store, "secret") { Services = _Services, Push = message => events.Add(JsonElement.Parse(message)) };
		foreach (var session in (EditorSession[])[first, second])
		{
			session.Handle($$"""{ "type": "hello", "id": 1, "protocol": {{EditorSession.ProtocolVersion}}, "token": "secret" }""");
		}

		JsonElement Ask(string request) => JsonElement.Parse(first.Handle(request)!);
		Save("1");
		Assert.False(Ask("""{ "type": "deviceFiles.get", "id": 2 }""").TryGetProperty("libraryCopy", out _));

		ChangeOutside(text);
		var copy = Ask("""{ "type": "deviceFiles.get", "id": 3 }""").GetProperty("libraryCopy").GetString()!;
		Assert.Equal("invalid", Ask("""{ "type": "library.restore", "id": 4, "copy": "../one" }""").GetProperty("code").GetString()!.Split('.')[1]);
		Assert.Equal("library.copy", Ask("""{ "type": "library.restore", "id": 4, "copy": "20200101-000000-000" }""").GetProperty("code").GetString());

		var reply = Ask($$"""{ "type": "library.restore", "id": 5, "copy": "{{copy}}" }""");
		Assert.Equal("1", reply.GetProperty("document").GetProperty("devices").GetProperty("stick").GetProperty("name").GetString());
		Assert.Equal("1", NameIn(FilePath));
		var heard = events.Last(static message => message.GetProperty("type").GetString() == "deviceFile.changed");
		Assert.Equal((reply.GetProperty("revision").GetInt32(), false), (heard.GetProperty("revision").GetInt32(), heard.TryGetProperty("libraryCopy", out _)));
		Assert.Equal("deviceFile.exists", Ask($$"""{ "type": "library.restore", "id": 6, "copy": "{{copy}}" }""").GetProperty("code").GetString());

		// Undo brings back exactly what was there, and the copy stays. Once somebody has changed the library, it is too late.
		var kept = reply.TryGetProperty("kept", out var name) ? $", \"kept\": \"{name.GetString()}\"" : null;
		Assert.Equal(text is null, kept is null);
		var takeBack = $$"""{ "type": "library.takeBack", "id": 7, "copy": "{{copy}}"{{kept}} }""";
		Assert.Equal(copy, Ask(takeBack).GetProperty("libraryCopy").GetString());
		Assert.Equal(text, File.Exists(FilePath) ? File.ReadAllText(FilePath) : null);
		Assert.Empty(Directory.GetFiles(CopiesFolder, "unreadable-*"));
		Assert.Equal(copy, events.Last(static message => message.GetProperty("type").GetString() == "deviceFile.changed").GetProperty("libraryCopy").GetString());

		reply = Ask($$"""{ "type": "library.restore", "id": 8, "copy": "{{copy}}" }""");
		kept = reply.TryGetProperty("kept", out name) ? $", \"kept\": \"{name.GetString()}\"" : null;
		Save("2");
		Assert.Equal("library.changed", Ask($$"""{ "type": "library.takeBack", "id": 9, "copy": "{{copy}}"{{kept}} }""").GetProperty("code").GetString());
		Assert.Equal("2", NameIn(FilePath));
	}
}