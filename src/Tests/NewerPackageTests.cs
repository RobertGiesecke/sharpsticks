using System.Collections.Concurrent;
using System.IO.Compression;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Newer versions of the packages of others: where the app looks for them by itself, and what it takes for one.</summary>
public sealed class NewerPackageTests : CustomBuildTestBase
{
	private const string Theirs = "Contoso.Smooth";

	private readonly Feed _Feed = new();
	private readonly Later _Clock = new();
	private bool _IsOn = true;
	private string? _Kept;

	private PackageNews NewNews() => new(_Feed) { IsOn = () => _IsOn, Clock = _Clock, Kept = () => _Kept, Keep = text => _Kept = text };

	private EditorSession Open(PackageNews news, params ImmutableArray<PackageDto> packages)
	{
		var store = new ProfileStore(new(ProfileFolder), static () => null);
		store.Create("Test", ProfileJson.Write(With(packages).Document));
		var session = new EditorSession(store, "secret") { Services = new() { Custom = _Custom, Builds = _Builds, Feed = _Feed, News = news }, Parts = new PartText() };
		session.Handle(EditorHello.Text);
		return session;
	}

	private static JsonElement Send(EditorSession session, string type, string more = """ "more": 0 """) => Ask(session, $$"""{ "type": "extensions.{{type}}", "id": 40, "profile": "test", {{more}} }""");
	private static JsonElement Row(EditorSession session) => Send(session, "list").GetProperty("extensions")[0];

	/// <summary>Such as "1.1.0 file". Null if there is none.</summary>
	private static string? Update(EditorSession session) =>
		Row(session).TryGetProperty("update", out var update) ? $"{update.GetProperty("version").GetString()} {update.GetProperty("origin").GetString()}" : null;

	private static PackageDto Uses(string version) => new() { Id = Theirs, Version = version };

	private void Pack(string version, string id = Theirs, string more = "", string? named = null)
	{
		Directory.CreateDirectory(PackageFolder);
		using var zip = ZipFile.Open(Path.Combine(PackageFolder, $"{Theirs}.{named ?? version}.nupkg"), ZipArchiveMode.Create);
		using var writer = new StreamWriter(zip.CreateEntry($"{id}.nuspec").Open());
		writer.Write($"<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>{id}</id><version>{version}</version><authors>Contoso</authors>{more}</metadata></package>");
	}

	/// <summary>What NuGet leaves behind after it has got a package.</summary>
	private void Restored(string version, string source)
	{
		var folder = Directory.CreateDirectory(Path.Combine(_Home, "nuget", Theirs.ToLowerInvariant(), version)).FullName;
		File.WriteAllText(Path.Combine(folder, ".nupkg.metadata"), $$"""{ "version": 2, "contentHash": "x", "source": {{JsonSerializer.Serialize(source)}} }""");
	}

	private const string NuGet = "https://api.nuget.org/v3/index.json";

	// ---- In the folders of the user -----------------------------------------------------------------

	[Theory]
	[InlineData("1.0.0", "1.1.0 file")]
	[InlineData("1.0.0-alpha.6", "1.2.0-alpha.1 file")]
	[InlineData("1.2.0-alpha.1", null)]
	[InlineData("1.1.0", null)]
	public void WhoUsesReleases_OnlyHearsOfReleases(string used, string? expected)
	{
		foreach (var version in new[] { used, "1.1.0", "1.2.0-alpha.1", "0.9.0" }.Distinct())
		{
			Pack(version);
		}

		using var news = NewNews();
		using var session = Open(news, Uses(used));

		Assert.Equal(expected, Update(session));
	}

	[Fact]
	public void AFile_ThatIsHalfThere_OrIsSomethingElse_IsNoNewerVersion()
	{
		Pack("1.0.0");
		Pack("1.1.0");
		Pack("1.2.0", id: "Contoso.Else");
		Pack("1.0.5", named: "1.3.0");
		File.WriteAllText(Path.Combine(PackageFolder, $"{Theirs}.1.4.0.nupkg"), "PK, and the rest is still on its way");
		using var news = NewNews();
		using var session = Open(news, Uses("1.0.0"));

		Assert.Equal("1.1.0 file", Update(session));
	}

	[Fact]
	public void ItSaysWhatIsNew_AndWhatItNeeds()
	{
		Pack("1.0.0");
		Pack("1.1.0", more: """
			<releaseNotes>Smoother &lt;b&gt;now&lt;/b&gt;.

			- One&#x202E; more</releaseNotes>
			<dependencies><group targetFramework="net11.0"><dependency id="SharpSticks.Profiles" version="[1.2.4, )" /><dependency id="Other" version="9.0.0" /></group></dependencies>
			""");
		using var news = NewNews();
		using var session = Open(news, Uses("1.0.0"));

		var update = Row(session).GetProperty("update");
		Assert.Equal("Contoso", update.GetProperty("by").GetString());
		Assert.Equal("Smoother <b>now</b>.\n\n- One more", update.GetProperty("notes").GetString());
		// This SharpSticks is 1.2.3-test.
		Assert.True(update.GetProperty("tooNew").GetBoolean());
		Assert.Equal("package.tooNew", Send(session, "update", $""" "package": "{Theirs}", "version": "1.1.0", "origin": "file" """).GetProperty("code").GetString());
		Assert.Equal("1.0.0", Row(session).GetProperty("version").GetString());
	}

	[Fact]
	public void TheClick_IsThePermission_ForThisVersionOnly()
	{
		Pack("1.0.0");
		Pack("1.1.0");
		using var news = NewNews();
		using var session = Open(news, Uses("1.0.0"));
		Assert.False(_Builds.Get(With(Uses("1.1.0"))).PackagesToAgree.IsEmpty);

		// Another one has come since the user has read about it.
		Pack("1.2.0");
		Assert.Equal("package.version", Send(session, "update", $""" "package": "{Theirs}", "version": "1.1.0", "origin": "file" """).GetProperty("code").GetString());
		Assert.Equal("1.0.0", Row(session).GetProperty("version").GetString());

		Assert.Equal("reply", Send(session, "update", $""" "package": "{Theirs}", "version": "1.2.0", "origin": "file" """).GetProperty("type").GetString());
		Assert.Equal("1.2.0", Row(session).GetProperty("version").GetString());
		Assert.Empty(_Builds.Get(With(Uses("1.2.0"))).PackagesToAgree);
		Assert.False(_Builds.Get(With(Uses("1.1.0"))).PackagesToAgree.IsEmpty);
	}

	[Fact]
	public async Task AFileThatComes_IsNoticedWhileAPageIsOpen()
	{
		Directory.CreateDirectory(PackageFolder);
		using var changed = new SemaphoreSlim(0);
		((IExtensionPackages)_Builds).PackageFilesChanged += () => changed.Release();
		var follower = new object();
		_Builds.Follow(follower, With());

		Pack("1.1.0");
		Assert.True(await changed.WaitAsync(_Patience, TestContext.Current.CancellationToken));
		_Builds.Unfollow(follower);
	}

	// ---- On nuget.org -------------------------------------------------------------------------------

	[Theory]
	[InlineData(true, NuGet)]
	[InlineData(true, "file")]
	[InlineData(false, "file")]
	[InlineData(false, null)]
	[InlineData(false, "https://nuget.example/v3/index.json")]
	public void TheIdOfAPackage_FromAFolder_IsNeverSent(bool isInFolder, string? source)
	{
		_Feed.Versions = ["9.0.0", "1.0.0"];
		if (isInFolder)
		{
			Pack("1.0.0");
		}

		if (source is not null)
		{
			Restored("1.0.0", source == "file" ? PackageFolder : source);
		}

		using var news = NewNews();
		using var session = Open(news, Uses("1.0.0"));

		Assert.Null(Update(session));
		if (isInFolder)
		{
			Assert.Equal("package.file", Send(session, "look", $""" "package": "{Theirs}" """).GetProperty("code").GetString());
		}

		// It would have been noted before the answer to the list.
		Assert.False(news.IsLooking);
		Assert.Empty(_Feed.Asked);
	}

	[Fact]
	public void ABuild_AsksNuGetOrg_OnlyForWhatIsNotHere()
	{
		var project = new HostProject("1.0.0", PackageFolder) { IsHere = package => package.Id == Theirs };

		var config = project.Files([Uses("1.0.0"), new() { Id = "Acme.Curves", Version = "1.0.0" }]).Single(static file => file.Name == "NuGet.Config").Text;

		var lines = config.Split('\n');
		Assert.All(lines.Where(static line => line.Contains("<packageSource key=\"sharpsticks-local-", StringComparison.Ordinal)),
			static line => Assert.Contains($"<package pattern=\"{Theirs}\" />", line));
		Assert.DoesNotContain(lines, static line => line.Contains("nuget.org", StringComparison.Ordinal) && line.Contains(Theirs, StringComparison.Ordinal));
		Assert.DoesNotContain("Acme.Curves", config);
	}

	[Fact]
	public async Task NuGetOrg_IsAskedOnceADay_AlsoAfterANewStart()
	{
		Restored("1.0.0", NuGet);
		_Feed.Versions = ["2.0.0-beta.1", "1.1.0", "1.0.0"];
		using (var news = NewNews())
		{
			using var session = Open(news, Uses("1.0.0"));
			await Until(() => Update(session) == "1.1.0 nuget");
			var row = Row(session);
			Assert.Equal(("nuget", "contoso"), (row.GetProperty("origin").GetString(), row.GetProperty("by").GetString()));
			Assert.Equal(("contoso", "New in 1.1.0"), (row.GetProperty("update").GetProperty("by").GetString(), row.GetProperty("update").GetProperty("notes").GetString()));
			Assert.Equal(["1.1.0", "1.0.0"], row.GetProperty("online").EnumerateArray().Select(static version => version.GetString()));
			Assert.True(news.Tell(Theirs, "1.1.0"));
		}

		using var again = NewNews();
		again.LookSoon([Theirs]);
		Assert.False(again.IsLooking);
		Assert.False(again.Tell(Theirs.ToUpperInvariant(), "1.1.0"));
		Assert.True(again.Tell(Theirs, "1.1.1"));
		_Clock.By = TimeSpan.FromHours(23);
		again.LookSoon([Theirs]);
		Assert.Equal([Theirs], _Feed.Asked);

		_Clock.By = TimeSpan.FromHours(25);
		again.LookSoon([Theirs]);
		await Until(() => _Feed.Asked.Count == 2 && !again.IsLooking);
	}

	[Fact]
	public async Task NoAnswer_SaysNothing_KeepsWhatIsKnown_AndIsTriedAgain()
	{
		_Feed.Versions = ["1.1.0"];
		using var news = NewNews();
		news.LookSoon([Theirs]);
		await Until(() => news.Of(Theirs) is not null && !news.IsLooking);
		var changes = 0;
		news.Changed += () => changes++;

		_Feed.IsDown = true;
		_Clock.By = TimeSpan.FromHours(25);
		news.LookSoon([Theirs]);
		await Until(() => news.Of(Theirs)!.HasFailed && !news.IsLooking);
		Assert.Equal(["1.1.0"], news.Of(Theirs)!.Package!.Versions);
		Assert.Equal(0, changes);

		_Feed.IsDown = false;
		_Clock.By += TimeSpan.FromMinutes(59);
		news.LookSoon([Theirs]);
		Assert.Equal(2, _Feed.Asked.Count);
		_Clock.By += TimeSpan.FromMinutes(2);
		news.LookSoon([Theirs]);
		await Until(() => _Feed.Asked.Count == 3 && !news.IsLooking);
		Assert.False(news.Of(Theirs)!.HasFailed);
	}

	[Fact]
	public void TurnedOff_NothingIsAsked()
	{
		(_IsOn, _Feed.Versions) = (false, ["1.1.0"]);
		using var news = NewNews();
		news.LookSoon([Theirs]);
		Assert.False(news.IsLooking);
		Assert.Empty(_Feed.Asked);
	}

	[Fact]
	public async Task ABrokenFile_IsAskedAnew()
	{
		(_Kept, _Feed.Versions) = ("{ \"looks\": 7", ["1.1.0"]);
		using var news = NewNews();
		news.LookSoon([Theirs]);
		await Until(() => news.Of(Theirs) is not null);
		Assert.Contains("1.1.0", _Kept);
	}

	private sealed class Later : TimeProvider
	{
		public TimeSpan By { get; set; }
		public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + By;
	}

	/// <summary>nuget.org with one package.</summary>
	private sealed class Feed : IPackageFeed
	{
		public ConcurrentQueue<string> Asked { get; } = new();
		public ImmutableArray<string> Versions { get; set; } = [];
		public bool IsDown { get; set; }

		public Task<ImmutableArray<FoundPackage>> SearchAsync(string text, CancellationToken cancellation) => throw new NotSupportedException();
		public Task<FoundPackage?> FindAsync(string id, CancellationToken cancellation) => throw new NotSupportedException();
		public Task<bool> HasVersionAsync(string id, string version, CancellationToken cancellation) => throw new NotSupportedException();

		public Task<FoundPackage?> LookAsync(string id, CancellationToken cancellation)
		{
			Asked.Enqueue(id);
			return IsDown
				? Task.FromException<FoundPackage?>(new ProfileException(new ProfileProblem { Severity = ProblemSeverity.Error, Code = "feed.unavailable", Path = string.Empty, Message = "No answer." }))
				: Task.FromResult<FoundPackage?>(Versions.IsEmpty ? null : new() { Id = id, Versions = Versions, By = "contoso" });
		}

		public Task<PackageAbout?> AboutAsync(string id, string version, CancellationToken cancellation) =>
			Task.FromResult<PackageAbout?>(new() { By = "Anybody", Notes = $"New in {version}" });
	}
}
