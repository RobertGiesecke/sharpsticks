using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Which profile the editor opens, with the app's own store in a temporary folder.</summary>
public sealed class LastPlaceTests : IDisposable
{
	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly ProfileStore _Store;

	public LastPlaceTests()
	{
		_Store = NewStore();
		foreach (var id in new[] { "a", "b", "c" })
		{
			_Store.Create(id.ToUpperInvariant(), Json(ButtonRoute).Replace("\"id\": \"test\"", $"\"id\": \"{id}\""));
		}

		Assert.Equal(["a", "b", "c"], _Store.List().Select(static profile => profile.Id).Order());
	}

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	private ProfileStore NewStore() => new(new(_Folder), static () => null);

	/// <summary>What a page is told that opens now, in an app that was started again.</summary>
	private string[] Told()
	{
		var reply = JsonElement.Parse(new EditorSession(NewStore(), "secret").Handle("""{ "type": "hello", "id": 1, "protocol": 1, "token": "secret" }"""));
		return [..LastPlace.Read(reply).Select(static place => $"{place.ProfileId}: {place.Place}")];
	}

	private string Save(string profile, string place)
	{
		var page = new EditorSession(_Store, "secret");
		page.Handle("""{ "type": "hello", "id": 1, "protocol": 1, "token": "secret" }""");
		return JsonElement.Parse(page.Handle($$"""{ "type": "place.save", "id": 2, "profile": "{{profile}}", "place": "{{place}}" }""")).GetProperty("type").GetString()!;
	}

	[Fact]
	public void Nothing_WithoutAHistory() => Assert.Empty(Told());

	[Fact]
	public void Newest_IsFirst_AndEachProfileOnce()
	{
		Save("a", "profile=a");
		Save("b", "profile=b");
		Assert.Equal("reply", Save("a", "profile=a&tab=inputs"));

		Assert.Equal(["a: profile=a&tab=inputs", "b: profile=b"], Told());
	}

	[Fact]
	public void GoneProfile_LeavesTheNextNewest()
	{
		Save("a", "1");
		Save("b", "2");
		File.Delete(_Store.Find("b")!.Path);

		Assert.Equal(["a: 1"], Told());
	}

	[Fact]
	public void BrokenFile_IsNoHistory()
	{
		Save("a", "1");
		File.WriteAllText(Path.Combine(_Folder, "versions", "last-places.json"), "{ \"last\": [ 5, { \"profile\": 1 }");

		Assert.Empty(Told());
		Save("b", "2");
		Assert.Equal(["b: 2"], Told());
	}

	[Fact]
	public void UnknownProfileAndLongText_AreRefused()
	{
		Assert.Equal("error", Save("z", "1"));
		Assert.Equal("error", Save("a", new string('x', LastPlace.MaxLength + 1)));
		Assert.Empty(Told());
	}
}
