using SharpSticks.App;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>What the app without an editor hears of its files.</summary>
public sealed class PlainProfileNewsTests : IDisposable
{
	private readonly string _Folder = Path.Combine(Path.GetTempPath(), $"sharpsticks-news-{Guid.NewGuid():N}");

	public PlainProfileNewsTests() => Directory.CreateDirectory(_Folder);
	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	[Fact]
	public void AChangedFile_AndANewOne_AreNews()
	{
		var file = Path.Combine(_Folder, "test.json");
		File.WriteAllText(file, Json(ButtonRoute));
		var news = new PlainProfileNews(new ProfileStore(new(_Folder), static () => null));
		var told = new List<string>();
		news.FileChanged += told.Add;
		news.ListChanged += () => told.Add("list");
		news.Look();
		told.Clear();
		news.Look();
		Assert.Empty(told);

		File.WriteAllText(file, Json(AxisRoute()));
		news.Look();
		Assert.Equal(["test"], told);

		told.Clear();
		File.WriteAllText(Path.Combine(_Folder, "other.json"), Json(ButtonRoute).Replace("\"id\": \"test\",", "\"id\": \"other\","));
		news.Look();
		Assert.Contains("list", told);

		told.Clear();
		File.Delete(file);
		news.Look();
		Assert.Contains("list", told);
	}
}
