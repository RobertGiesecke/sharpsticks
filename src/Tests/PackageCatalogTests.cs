using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>The list of all extensions that is kept on this PC: when it is asked for, and what nuget.org gets to know by that.</summary>
public sealed class PackageCatalogTests
{
	private readonly Feed _Feed = new();
	private readonly Later _Clock = new();
	private bool _IsOn = true;
	private string? _Kept;

	private PackageCatalog New() => new(_Feed) { IsOn = () => _IsOn, Clock = _Clock, Kept = () => _Kept, Keep = text => _Kept = text };

	private static async Task LookAsync(PackageCatalog catalog)
	{
		catalog.LookSoon();
		using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		limit.CancelAfter(TimeSpan.FromSeconds(20));
		while (catalog.IsLooking)
		{
			await Task.Delay(5, limit.Token);
		}
	}

	private static FoundPackage Package(string id, params string[] tags) => new() { Id = id, Versions = ["1.0.0"], Tags = [..tags] };

	[Fact]
	public async Task ItIsAskedForOnceADay_AndOutlastsTheApp()
	{
		_Feed.All = [Package("SharpSticks.Box", "sharpsticks-vendor-3344") with { Owners = ["RobertGiesecke"] }];
		using (var catalog = New())
		{
			Assert.Empty(catalog.Known);
			await LookAsync(catalog);
			Assert.Equal("SharpSticks.Box", Assert.Single(catalog.Known).Id);
			await LookAsync(catalog);
		}

		using var next = New();
		Assert.Equal(["sharpsticks-vendor-3344"], Assert.Single(next.Known).Tags);
		Assert.Equal("0.1.0", next.Needs[PackageCatalog.KeyOf(next.Known[0])]);
		// What follows from the accounts is worked out anew each time.
		Assert.Equal((true, "RobertGiesecke"), (next.Known[0].IsOurs, next.Known[0].Maker));
		Assert.DoesNotContain("isOurs", _Kept, StringComparison.Ordinal);
		await LookAsync(next);
		Assert.Single(_Feed.Searched);

		_Clock.By = TimeSpan.FromHours(25);
		await LookAsync(next);
		// What its newest version needs is known already.
		Assert.Equal(2, _Feed.Searched.Count);
		Assert.Single(_Feed.Read);
	}

	/// <summary>The questions are the same on every PC, whatever is connected to it and whatever is played on it.</summary>
	[Fact]
	public async Task NothingAboutThisPc_IsSent()
	{
		_Feed.All = [Package("Acme.Box", "sharpsticks-vendor-3344"), Package("Acme.Game", "sharpsticks-game-dcs"), Package("Acme.Plain")];
		using var catalog = New();
		await LookAsync(catalog);

		Assert.Equal([string.Empty], _Feed.Searched);
		Assert.Equal(["Acme.Box 1.0.0", "Acme.Game 1.0.0"], _Feed.Read);
	}

	[Fact]
	public async Task TurnedOff_ItAsksNothingByItself_ButForTheUser()
	{
		_IsOn = false;
		_Feed.All = [Package("Acme.Box")];
		using var catalog = New();
		await LookAsync(catalog);
		Assert.Empty(_Feed.Searched);

		Assert.Single(await catalog.AllAsync(TestContext.Current.CancellationToken));
		Assert.Single(await catalog.AllAsync(TestContext.Current.CancellationToken));
		Assert.Single(_Feed.Searched);
	}

	[Fact]
	public async Task WithoutAnAnswer_TheOldListStays_AndItIsTriedLater()
	{
		_Feed.IsDown = true;
		using var catalog = New();
		await LookAsync(catalog);
		await LookAsync(catalog);
		Assert.Single(_Feed.Searched);
		await Assert.ThrowsAsync<ProfileException>(() => catalog.AllAsync(TestContext.Current.CancellationToken));

		(_Feed.IsDown, _Feed.All, _Clock.By) = (false, [Package("Acme.Box")], TimeSpan.FromHours(2));
		await LookAsync(catalog);
		Assert.Single(catalog.Known);

		(_Feed.IsDown, _Clock.By) = (true, TimeSpan.FromDays(3));
		Assert.Single(await catalog.AllAsync(TestContext.Current.CancellationToken));
	}

	/// <summary>The number of downloads is another one each day, and nobody has to hear of that.</summary>
	[Fact]
	public async Task ItTellsOnlyWhatIsNew()
	{
		_Feed.All = [Package("Acme.Box")];
		using var catalog = New();
		var told = 0;
		await LookAsync(catalog);
		catalog.Changed += () => Interlocked.Increment(ref told);

		(_Clock.By, _Feed.All) = (TimeSpan.FromDays(2), [Package("Acme.Box") with { Downloads = 7 }]);
		await LookAsync(catalog);
		Assert.Equal((0, 7), (told, catalog.Known[0].Downloads));

		(_Clock.By, _Feed.All) = (TimeSpan.FromDays(4), [Package("Acme.Box"), Package("Acme.New")]);
		await LookAsync(catalog);
		Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref told) == 1, TimeSpan.FromSeconds(20)));
	}

	[Fact]
	public void ADamagedFile_IsNoFault()
	{
		_Kept = "{ \"packages\": [ null, {";
		using var catalog = New();
		Assert.Empty(catalog.Known);
	}

	private sealed class Later : TimeProvider
	{
		public TimeSpan By { get; set; }
		public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + By;
	}

	/// <summary>A nuget.org with these extensions.</summary>
	private sealed class Feed : IPackageFeed
	{
		public ImmutableArray<FoundPackage> All { get; set; } = [];
		public List<string> Searched { get; } = [];
		public List<string> Read { get; } = [];
		public bool IsDown { get; set; }

		public Task<ImmutableArray<FoundPackage>> SearchAsync(string text, CancellationToken cancellation)
		{
			Searched.Add(text);
			return IsDown ? Task.FromException<ImmutableArray<FoundPackage>>(new ProfileException(new ProfileProblem { Severity = ProblemSeverity.Error, Code = "feed.unavailable", Path = string.Empty, Message = "No answer." }))
				: Task.FromResult(All);
		}

		public Task<PackageAbout?> AboutAsync(string id, string version, CancellationToken cancellation)
		{
			Read.Add($"{id} {version}");
			return Task.FromResult<PackageAbout?>(new() { Needs = "0.1.0" });
		}

		public Task<FoundPackage?> FindAsync(string id, CancellationToken cancellation) => throw new NotSupportedException();
		public Task<FoundPackage?> LookAsync(string id, CancellationToken cancellation) => throw new NotSupportedException();
		public Task<bool> HasVersionAsync(string id, string version, CancellationToken cancellation) => throw new NotSupportedException();
	}
}
