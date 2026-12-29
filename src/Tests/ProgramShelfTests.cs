using SharpSticks.App;

namespace SharpSticks.Tests;

/// <summary>Which programs with a version in them stay.</summary>
public sealed class ProgramShelfTests : IDisposable
{
	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks-shelf").FullName;
	private readonly ProgramShelf _Shelf;

	public ProgramShelfTests() => _Shelf = new(Path.Combine(_Home, "shelf"));

	public void Dispose() => Directory.Delete(_Home, recursive: true);

	private void Add(string key, string version, bool isAsked = false, DateTimeOffset? workedAt = null, bool isBroken = false)
	{
		var program = Directory.CreateDirectory(Path.Combine(_Home, "made", key)).FullName;
		File.WriteAllText(Path.Combine(program, HostProject.VersionProgramFile), "12345");
		_Shelf.Add("p:1", key, new() { Versions = [version], IsAsked = isAsked, WorkedAt = workedAt, IsBroken = isBroken }, program, []);
	}

	private string Left(int keep, string? running = null, params string[] versions)
	{
		_Shelf.CleanUp("p:1", versions.ToHashSet(), keep, running);
		return string.Concat(_Shelf.List("p:1").Select(static program => program.Key));
	}

	[Fact]
	public void TheNewest_Stay()
	{
		Add("a", "1");
		Add("b", "2");
		Add("c", "3");
		Assert.Equal("cba", Left(3, null, "1", "2", "3"));
		Assert.Equal("cb", Left(2, null, "1", "2", "3"));
		Assert.Equal("b", Left(2, null, "2"));
	}

	[Fact]
	public void SomeAlwaysStay()
	{
		var time = DateTimeOffset.UnixEpoch;
		Add("a", "1", workedAt: time);
		Add("b", "2", workedAt: time.AddDays(1));
		// It has worked before, but it doesn't start anymore.
		Add("c", "3", workedAt: time.AddDays(2), isBroken: true);
		Add("d", "4");
		Add("e", "5", isAsked: true);
		Add("f", "6");
		Assert.Equal("fedb", Left(1, "d", "1", "2", "3", "4", "5", "6"));
		// Their versions are gone, and one still runs.
		Assert.Equal("db", Left(1, "d"));
	}

	[Fact]
	public void WhatIsKnown_IsStored()
	{
		Add("a", "1");
		_Shelf.Change("p:1", "a", static about => about with { Versions = [..about.Versions, "2"], IsBroken = true });
		_Shelf.Change("p:1", "nowhere", static about => about);
		var again = Assert.Single(new ProgramShelf(Path.Combine(_Home, "shelf")).List("p:1"));
		Assert.Equal(["1", "2"], again.About.Versions);
		Assert.True(again.About.IsBroken);
		Assert.True(again.Size() > 5);
		Assert.True(File.Exists(again.Path));

		// A second one with the same key takes its place.
		Add("a", "3");
		Assert.Equal(["3"], Assert.Single(_Shelf.List("p:1")).About.Versions);
		Assert.True(_Shelf.Remove("p:1", "a"));
		Assert.False(_Shelf.Remove("p:1", "a"));
	}

	/// <summary>Somebody has deleted a file, or the app ended while it wrote.</summary>
	[Fact]
	public void WhatCanNotBeRead_IsLeftOut()
	{
		Add("a", "1");
		Add("b", "2");
		File.WriteAllText(Path.Combine(_Shelf.Find("p:1", "a")!.Folder, "about.json"), "{ broken");
		Assert.Equal("b", string.Concat(_Shelf.List("p:1").Select(static program => program.Key)));
		Assert.Empty(_Shelf.List("nobody"));
	}
}
