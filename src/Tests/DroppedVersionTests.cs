using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Versions that were deleted or merged into a newer one, and how they come back. And the settings that say how many stay.</summary>
public sealed class DroppedVersionTests : IDisposable
{
	private const string Main = BranchList.MainId;

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly string _Original = Json(ButtonRoute);
	private readonly ProfileStore _Store;

	public DroppedVersionTests()
	{
		_Store = new(new(_Folder), static () => null);
		_Store.Create("Test", _Original);
	}

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	private static string Named(string name) => Json(ButtonRoute).Replace("Test profile", name);

	private BranchList List => _Store.Branches("test");

	private string[] All => [.._Store.Versions("test").Select(static version => version.Version).Order(StringComparer.Ordinal)];

	private string[] Shown => [..All.Where(version => !List.IsDropped(version))];

	private static StoredVersion V(string version) => StoredVersion.Parse(version)!;

	private string Text(string version) => _Store.ReadVersion("test", V(version))!;

	private string? Common(string one, string other) => List.CommonVersion(one, other, All) is { } version ? Text(version) : null;

	private static string Code(Action action) => Assert.Throws<ProfileException>(action).Problems[0].Code;

	private string[] Keep(params string[] names) => [..names.Select(name => _Store.KeepVersion("test", Main, Named(name), null).Version)];

	[Fact]
	public void Delete_HidesIt_AndRestoreBringsItBack()
	{
		var kept = Keep("A", "B", "C");
		var before = List;

		_Store.DeleteVersion("test", V(kept[1]));

		Assert.Equal([kept[0], kept[2]], Shown);
		Assert.Equal(kept[0], List.Listed(List.Versions[kept[2]].Parent, All));
		Assert.Equal("version.unknown", Code(() => _Store.DeleteVersion("test", V(kept[1]))));
		Assert.Equal("version.unknown", Code(() => _Store.NameVersion("test", V(kept[1]), "Name")));

		_Store.RestoreVersion("test", V(kept[1]));

		Assert.Equal(kept, Shown);
		Assert.Equal(before.Write(), List.Write());
		Assert.Equal("version.gone", Code(() => _Store.RestoreVersion("test", V(kept[1]))));
	}

	[Fact]
	public void Delete_WhatABranchNeeds_IsRefused()
	{
		_Store.Write("test", Named("A"));
		_Store.CreateBranch("test", V(All[0]), "Other");

		Assert.Equal("version.start", Code(() => _Store.DeleteVersion("test", V(All[0]))));
		Assert.Equal("version.applied", Code(() => _Store.DeleteVersion("test", V(All[1]))));
		Assert.Equal(All, Shown);
	}

	[Fact]
	public void Delete_OfAMergeOfBranches_DoesNotBringItsQuestionsBack()
	{
		var branch = _Store.CreateBranch("test", Main, "Other", _Original);
		var from = _Store.KeepVersion("test", branch, Named("B"), null);
		var into = _Store.KeepVersion("test", Main, Named("A"), null);
		_Store.NoteMerge("test", into, from);

		_Store.DeleteVersion("test", from);
		_Store.DeleteVersion("test", into);
		Keep("Later");

		Assert.Equal(Named("B"), Common(Main, branch));

		// Also when the time is over.
		Assert.Empty(List.Superfluous(All, 50, 50, DateTimeOffset.UtcNow.AddDays(31)));
	}

	[Fact]
	public void Delete_TheNewest_TheSameStateCanBeKeptAgain()
	{
		_Store.Write("test", Named("A"));
		_Store.Save("test", Named("B"));
		_Store.NoteStart("test");
		_Store.Save("test", Named("C"));
		var version = Keep("C")[0];

		_Store.DeleteVersion("test", V(version));
		_Store.NoteStart("test");

		var applied = List.Branches[0].Applied!;
		Assert.NotEqual(version, applied);
		Assert.Equal((Named("C"), false), (Text(applied), List.IsDropped(applied)));
	}

	[Fact]
	public void Squash_KeepsTheNewestStateWithTheNewestName_AndCanBeUndone()
	{
		var kept = Keep("A", "B", "C", "D");
		_Store.NameVersion("test", V(kept[0]), "Old");
		_Store.NameVersion("test", V(kept[1]), "Good");
		_Store.NoteVersion("test", V(kept[1]), "One.");
		_Store.NoteVersion("test", V(kept[2]), "Two.");
		var before = List;

		// The order doesn't matter.
		var stays = _Store.SquashVersions("test", V(kept[2]), V(kept[1])).Version;

		Assert.Equal([kept[0], kept[2], kept[3]], Shown);
		var info = List.Versions[stays];
		Assert.Equal((kept[2], "Good", "One. Two.", kept[0], 2), (stays, info.Name, info.Note, info.Parent, info.Merged));
		Assert.Equal(Named("C"), Text(stays));
		Assert.Equal("version.squashed", Code(() => _Store.RestoreVersion("test", V(kept[1]))));

		_Store.RestoreVersion("test", V(stays));

		Assert.Equal(before.Write(), List.Write());
	}

	[Fact]
	public void DescribedVersions_SayWhatIsNewSinceTheOneListedBefore()
	{
		// Two versions from before there was a list, and one that says something about a version that it doesn't follow anymore.
		string[] kept = ["20201220-100000-000", "20201221-110000-000", "20201222-120000-000"];
		Directory.CreateDirectory(Path.Combine(_Folder, "versions", "test"));
		foreach (var (version, text) in kept.Zip([_Original, Json($"{ButtonRoute}, {AxisRoute("roll")}"), Json($"{ButtonRoute}, {AxisRoute("roll")}").Replace("Test profile", "Other")]))
		{
			File.WriteAllText(Path.Combine(_Folder, "versions", "test", $"{version}.json"), text);
		}

		string[] Abouts() => _Store.DescribedBranches("test") is var list ? [..Shown.Select(version => list.Versions.GetValueOrDefault(version)?.About ?? "-")] : [];

		Assert.Equal(["-", "1 route in Main", "name"], Abouts());
		// It is kept, so that the next list has it at once.
		Assert.Equal("name", List.Versions[kept[2]].About);
		var written = File.GetLastWriteTimeUtc(Path.Combine(_Folder, "versions", "test", "branches.json"));
		_Store.DescribedBranches("test");
		Assert.Equal(written, File.GetLastWriteTimeUtc(Path.Combine(_Folder, "versions", "test", "branches.json")));

		_Store.DeleteVersion("test", V(kept[1]));
		Assert.Equal(["-", "1 route in Main and more"], Abouts());
		_Store.RestoreVersion("test", V(kept[1]));
		Assert.Equal(["-", "1 route in Main", "name"], Abouts());

		_Store.SquashVersions("test", V(kept[0]), V(kept[1]));
		Assert.Equal(["-", "name"], Abouts());
	}

	/// <summary>Two windows open the list again and again, while versions are kept.</summary>
	[Fact]
	public async Task DescribedVersions_LoseNoneThatIsJustBeingKept()
	{
		Keep([..Enumerable.Range(0, 10).Select(static number => $"Old {number}")]);
		var file = Path.Combine(_Folder, "versions", "test", "branches.json");
		var cancellation = TestContext.Current.CancellationToken;
		for (var round = 0; round < 10; round++)
		{
			// As an older app leaves it, so that both have something to note.
			File.WriteAllText(file, WithoutNews(File.ReadAllText(file)));
			var before = All;
			using var start = new Barrier(3);
			var windows = Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
			{
				start.SignalAndWait(cancellation);
				return _Store.DescribedBranches("test");
			}, cancellation)).ToArray();
			start.SignalAndWait(cancellation);
			string[] names = [..Enumerable.Range(0, 3).Select(number => $"Name {round} {number}")];
			string[] kept = [..names.Select(name => _Store.KeepVersion("test", Main, Named(name), name).Version)];
			await Task.WhenAll(windows);

			Assert.Equal([..before, ..kept], All);
			Assert.Equal(names, kept.Select(version => List.Versions[version].Name));
			Assert.Equal(kept[1], List.Versions[kept[2]].Parent);
			var described = _Store.DescribedBranches("test");
			Assert.All(Shown.Skip(1), version => Assert.Equal("name", described.Versions[version].About));
		}
	}

	/// <summary>An older app reads the list without what it doesn't know, and writes it without that.</summary>
	[Fact]
	public void AfterAnOlderApp_TheVersionsAreThere_AndSayWhatTheyChanged()
	{
		var kept = Keep("A", "B", "C", "D", "E");
		_Store.NameVersion("test", V(kept[4]), "Mine");
		_Store.DeleteVersion("test", V(kept[1]));
		_Store.SquashVersions("test", V(kept[2]), V(kept[3]));
		var before = _Store.DescribedBranches("test");
		var (all, shown) = (All, Shown);
		var file = Path.Combine(_Folder, "versions", "test", "branches.json");
		File.WriteAllText(file, WithoutNews(File.ReadAllText(file)));
		Assert.All(List.Versions.Values, static info => Assert.Null(info.AboutSince));

		var after = _Store.DescribedBranches("test");
		Assert.Equal(all, All);
		Assert.Equal(shown, Shown);
		Assert.Equal(before.Branches, after.Branches);
		Assert.Equal(shown.Select(version => (before.Versions[version].Name, before.Versions[version].About, before.Versions[version].AboutSince)),
			shown.Select(version => (after.Versions[version].Name, after.Versions[version].About, after.Versions[version].AboutSince)));
		// What was deleted or merged there comes back too.
		_Store.RestoreVersion("test", V(kept[1]));
		_Store.RestoreVersion("test", V(kept[3]));
		Assert.Equal(all, Shown);
	}

	/// <summary>The list as an app up to debug30 writes it. It knows everything else in it.</summary>
	private static string WithoutNews(string list)
	{
		var root = JsonNode.Parse(list)!;
		// They read no other format.
		Assert.Equal(1, (int)root["formatVersion"]!);
		foreach (var (_, info) in root["versions"]!.AsObject())
		{
			info!.AsObject().Remove("aboutSince");
			foreach (var merge in info["merges"]?.AsArray() ?? [])
			{
				merge!.AsObject().Remove("aboutSince");
			}
		}

		return root.ToJsonString();
	}

	[Fact]
	public void DescribedVersions_OfADamagedList_LeaveItAlone()
	{
		Keep("A", "B");
		var file = Path.Combine(_Folder, "versions", "test", "branches.json");
		File.WriteAllText(file, "{");

		Assert.Equal(BranchList.Default.Branches, _Store.DescribedBranches("test").Branches);
		Assert.Equal("{", File.ReadAllText(file));
	}

	[Fact]
	public void Squash_OfSquashedOnes_IsUndoneStepByStep()
	{
		var kept = Keep("A", "B", "C", "D");
		_Store.SquashVersions("test", V(kept[0]), V(kept[1]));
		_Store.SquashVersions("test", V(kept[1]), V(kept[3]));

		Assert.Equal([kept[3]], Shown);
		Assert.Equal(4, List.Versions[kept[3]].Merged);

		// What the user has written since then stays.
		_Store.NameVersion("test", V(kept[3]), "Mine");
		_Store.RestoreVersion("test", V(kept[3]));
		Assert.Equal([kept[1], kept[2], kept[3]], Shown);
		Assert.Equal(("Mine", 2), (List.Versions[kept[3]].Name, List.Versions[kept[1]].Merged));

		_Store.RestoreVersion("test", V(kept[1]));
		Assert.Equal(kept, Shown);
	}

	[Fact]
	public void Squash_OfWhatABranchStartsFrom_IsRefused_UnlessThatOneStays()
	{
		var kept = Keep("A", "B", "C");
		var branch = _Store.CreateBranch("test", V(kept[1]), "Other");

		Assert.Equal("version.start", Code(() => _Store.SquashVersions("test", V(kept[0]), V(kept[2]))));
		Assert.Equal(kept, Shown.Intersect(kept));

		_Store.SquashVersions("test", V(kept[0]), V(kept[1]));
		Assert.Equal(Named("B"), Common(Main, branch));

		var other = _Store.KeepVersion("test", branch, Named("X"), null).Version;
		Assert.Equal("version.neighbors", Code(() => _Store.SquashVersions("test", V(kept[2]), V(other))));
	}

	[Fact]
	public void Squash_OverAMergeAndTheAppliedOne_LosesNeither()
	{
		var branch = _Store.CreateBranch("test", Main, "Other", _Original);
		var from = _Store.KeepVersion("test", branch, Named("B"), null);
		_Store.Write("test", Named("A"));
		var applied = List.Branches[0].Applied!;
		_Store.NoteMerge("test", V(applied), from);
		var newest = Keep("C")[0];

		_Store.SquashVersions("test", V(applied), V(newest));

		Assert.Equal(Named("B"), Common(Main, branch));
		Assert.Equal(newest, List.Listed(List.Branches[0].Applied, All));
		Assert.Equal("version.applied", Code(() => _Store.DeleteVersion("test", V(newest))));

		// Another branch became the one that runs, and this one is still what was applied on it.
		_Store.WriteBranch("test", branch, Named("B2"));
		Assert.Equal(Named("A"), _Store.ReadBranch("test", Main));
	}

	[Fact]
	public void DroppedVersions_AreGoneAfterAMonth()
	{
		var kept = Keep("A", "B", "C", "D");
		_Store.SquashVersions("test", V(kept[0]), V(kept[1]));
		_Store.DeleteVersion("test", V(kept[2]));

		Assert.Empty(List.Superfluous(All, 50, 50, DateTimeOffset.UtcNow.AddDays(29)));
		var gone = List.Superfluous(All, 50, 50, DateTimeOffset.UtcNow.AddDays(31));
		Assert.Equal([kept[0], kept[2]], gone.Order(StringComparer.Ordinal));

		// They don't count for the limits while they are still there.
		Assert.Empty(List.Superfluous(All, 2, 2, DateTimeOffset.UtcNow));
		Assert.Null(List.Without(gone, All).Versions[kept[1]].Merges);
	}

	[Fact]
	public void Settings_KeepWhatTheyDoNotKnow_AndHaveDefaults()
	{
		var path = Path.Combine(_Folder, "versions", "settings.json");
		Assert.Equal((100, 50), (_Store.Settings.Current.KeptApplied, _Store.Settings.Current.KeptAutomatic));

		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, """{ "keptAutomatic": 0, "fromLater": { "a": 1 } }""");
		Assert.Equal((100, 1), (_Store.Settings.Current.KeptApplied, _Store.Settings.Current.KeptAutomatic));

		_Store.Settings.Change(static settings => settings with { KeptApplied = 7 });
		Assert.Equal(7, _Store.Settings.Current.KeptApplied);
		Assert.Contains("fromLater", File.ReadAllText(path));
		Assert.Equal(7, new HostSettingsFile(path).Current.KeptApplied);
	}

	[Fact]
	public void Settings_ThatAreDamaged_AreNotOverwritten()
	{
		var path = Path.Combine(_Folder, "versions", "settings.json");
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path, "{");

		Assert.Equal(100, _Store.Settings.Current.KeptApplied);
		Assert.ThrowsAny<System.Text.Json.JsonException>(() => _Store.Settings.Change(static settings => settings with { KeptApplied = 7 }));
		Assert.Equal("{", File.ReadAllText(path));
	}
}
