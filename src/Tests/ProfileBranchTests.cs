using System.Collections.Immutable;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Branches as the app's own store keeps them in a temporary folder, and the state two of them have in common.</summary>
public sealed class ProfileBranchTests : IDisposable
{
	private const string Main = BranchList.MainId;

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly string _Original = Json(ButtonRoute);
	private readonly ProfileStore _Store;

	public ProfileBranchTests()
	{
		_Store = new(new(_Folder), static () => null);
		_Store.Create("Test", _Original);
	}

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	private string VersionFolder => Path.Combine(_Folder, "versions", "test");
	private string ListFile => Path.Combine(VersionFolder, "branches.json");

	private static string Named(string name) => Json(ButtonRoute).Replace("Test profile", name);

	private List<string> Versions => [.._Store.Versions("test").Select(static version => version.Version).Order(StringComparer.Ordinal)];

	private string? Common(string one, string other) =>
		_Store.Branches("test").CommonVersion(one, other, Versions) is { } version ? _Store.ReadVersion("test", StoredVersion.Parse(version)!) : null;

	[Fact]
	public void SafeWrite_WaitsForAnotherProgramThatReadsTheFile()
	{
		Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows refuses to replace an open file.");
		var file = Directory.GetFiles(_Folder, "*.json").Single();
		using var reader = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
		var refused = 0;

		SafeWrite.Replace(file, Named("Saved"), wait: time =>
		{
			refused++;
			reader.Dispose();
			// Something else can have it open too, such as a virus scanner.
			Thread.Sleep(time);
		});

		Assert.NotEqual(0, refused);
		Assert.Contains("Saved", File.ReadAllText(file));
	}

	[Fact]
	public void WithoutABranch_ThereIsOnlyTheFirstOne()
	{
		_Store.Write("test", Named("A"));

		var list = _Store.Branches("test");

		Assert.True(list.HasOnlyMain);
		Assert.Equal(Versions[^1], list.Branches[0].Applied);
		Assert.Equal("Default", Assert.Single(list.Branches).Name);
	}

	[Fact]
	public void Create_FromWhatIsStored_NeedsNoVersionOfItsOwn()
	{
		_Store.Write("test", Named("A"));
		var before = Versions;

		var branch = _Store.CreateBranch("test", Main, "Other", Named("A"));

		Assert.Equal(before, Versions);
		Assert.Equal(before[^1], _Store.Branches("test").Find(branch)!.From);
		Assert.Equal(Named("A"), _Store.ReadBranch("test", branch));
	}

	[Fact]
	public void Create_FromAnotherState_KeepsItAsTheStart()
	{
		var branch = _Store.CreateBranch("test", Main, "Other", Named("Draft"));

		var list = _Store.Branches("test");
		var start = list.Find(branch)!.From!;
		Assert.Equal(VersionInfo.BranchPoint, list.Versions[start].Kind);
		Assert.Equal(Named("Draft"), _Store.ReadBranch("test", branch));
		Assert.Equal(_Original, _Store.ReadVersion("test", StoredVersion.Parse(list.Versions[start].Parent!)!));
	}

	/// <summary>Its state is a kept version, and the shared devices are beside the profile.</summary>
	[Fact]
	public void BranchThatIsWatched_HasTheDevicesOfTheProfile()
	{
		File.WriteAllText(Path.Combine(_Folder, "devices.json"), """{ "formatVersion": 1, "fileKind": "devices", "devices": { "stick": { "name": "Shared stick" } } }""");
		var document = ProfileJson.Parse(Named("On the branch"));
		var branch = _Store.CreateBranch("test", Main, "Other", ProfileJson.Write(document with { DeviceFile = "devices.json", Devices = null }));

		var found = _Store.FindWatched(WatchKey.Of("test", branch))!;

		var loaded = LoadedProfile.Load(found.Path, found.DeviceFolder);
		Assert.Equal(("On the branch", "Shared stick"), (loaded.Document.Name, loaded.Devices["stick"].Name));
		Assert.Equal(_Store.Find("test"), _Store.FindWatched("test"));
		Assert.Equal(_Store.Find("test"), _Store.FindWatched(WatchKey.Of("test", Main)));
		Assert.Null(_Store.FindWatched(WatchKey.Of("test", "b-gone")));
	}

	[Fact]
	public void Create_FromAVersion_StartsWithThatOneItself()
	{
		_Store.Write("test", Named("A"));
		_Store.Write("test", Named("B"));
		var before = Versions;
		var old = before.Single(version => _Store.ReadVersion("test", StoredVersion.Parse(version)!) == Named("A"));

		var branch = _Store.CreateBranch("test", StoredVersion.Parse(old)!, "Other");

		Assert.Equal(before, Versions);
		Assert.Equal(old, _Store.Branches("test").Find(branch)!.From);
		Assert.Equal((Named("A"), Named("B")), (_Store.ReadBranch("test", branch), _Store.Read("test")));

		// It is another branch's version, so it stays when the new one goes.
		_Store.DeleteBranch("test", branch);
		Assert.Equal(before, Versions);
	}

	[Fact]
	public void Create_FromAVersion_KeepsWhatWasOnlySaved()
	{
		_Store.Write("test", Named("A"));
		var old = StoredVersion.Parse(Versions[^1])!;
		_Store.Save("test", Named("Saved"));

		var branch = _Store.CreateBranch("test", old, "Other");
		_Store.WriteBranch("test", branch, Named("B"));

		Assert.Equal(Named("Saved"), _Store.ReadBranch("test", Main));
	}

	[Fact]
	public void Create_FromAVersionThatIsGone_IsRefused()
	{
		var exception = Assert.Throws<ProfileException>(() => _Store.CreateBranch("test", StoredVersion.Parse("20200101-000000-000")!, "Other"));

		Assert.Equal("version.unknown", exception.Problems[0].Code);
		Assert.True(_Store.Branches("test").HasOnlyMain);
	}

	[Fact]
	public void Create_LeavesWhatRunsAlone()
	{
		var revision = _Store.Revision("test");

		_Store.CreateBranch("test", Main, "Other", Named("Draft"));

		Assert.Equal(_Original, _Store.Read("test"));
		Assert.Equal(Main, _Store.Branches("test").Open);
		Assert.Equal(revision, _Store.Revision("test"));
	}

	[Fact]
	public void Create_NameIsTaken_GetsANumber()
	{
		_Store.CreateBranch("test", Main, "Other", _Original);
		var second = _Store.CreateBranch("test", Main, "other", _Original);

		Assert.Equal("other 2", _Store.Branches("test").Find(second)!.Name);
	}

	[Fact]
	public void Write_OnABranch_MakesItTheOneThatRuns_AndKeepsTheOther()
	{
		var branch = _Store.CreateBranch("test", Main, "Other", _Original);

		_Store.WriteBranch("test", branch, Named("B"));

		Assert.Equal(branch, _Store.Branches("test").Open);
		Assert.Equal(Named("B"), _Store.Read("test"));
		Assert.Equal(_Original, _Store.ReadBranch("test", Main));

		_Store.WriteBranch("test", Main, Named("A"));

		Assert.Equal(Named("A"), _Store.Read("test"));
		Assert.Equal(Named("B"), _Store.ReadBranch("test", branch));
	}

	[Fact]
	public void Drafts_AreOnePerBranch()
	{
		var branch = _Store.CreateBranch("test", Main, "Other", _Original);

		_Store.WriteDraft("test", Main, "one");
		_Store.WriteDraft("test", branch, "two");
		_Store.DeleteDraft("test", Main);

		Assert.Null(_Store.ReadDraft("test", Main));
		Assert.Equal("two", _Store.ReadDraft("test", branch));
	}

	[Fact]
	public void Rename_ChangesOnlyTheName()
	{
		var branch = _Store.CreateBranch("test", Main, "Other", _Original);
		var before = _Store.Branches("test").Find(branch)!;

		_Store.RenameBranch("test", branch, "Mine");

		Assert.Equal(before with { Name = "Mine" }, _Store.Branches("test").Find(branch));
	}

	[Fact]
	public void Delete_TheLastSecondBranch_LeavesEverythingAsBefore()
	{
		_Store.Write("test", Named("A"));
		var before = Versions;
		var branch = _Store.CreateBranch("test", Main, "Other", Named("Draft"));
		_Store.WriteDraft("test", branch, "text");
		var list = File.ReadAllText(ListFile);

		_Store.DeleteBranch("test", branch);

		Assert.Equal(before, Versions);
		Assert.NotEqual(list, File.ReadAllText(ListFile));
		Assert.True(_Store.Branches("test").HasOnlyMain);
		Assert.Equal(before, _Store.Branches("test").Versions.Keys);
		Assert.Null(_Store.ReadDraft("test", branch));
		Assert.Equal(Named("A"), _Store.Read("test"));
	}

	[Fact]
	public void Delete_TheBranchThatRuns_IsRefused()
	{
		var branch = _Store.CreateBranch("test", Main, "Other", _Original);
		_Store.WriteBranch("test", branch, Named("B"));

		var exception = Assert.Throws<ProfileException>(() => _Store.DeleteBranch("test", branch));

		Assert.Equal("branch.open", exception.Problems[0].Code);
		Assert.Equal(Named("B"), _Store.Read("test"));
	}

	[Fact]
	public void Delete_AnotherBranchStartsThere_IsRefused()
	{
		var first = _Store.CreateBranch("test", Main, "First", _Original);
		_Store.WriteBranch("test", first, Named("B"));
		_Store.CreateBranch("test", first, "Second", Named("B"));
		_Store.WriteBranch("test", Main, Named("A"));

		Assert.Equal("branch.start", Assert.Throws<ProfileException>(() => _Store.DeleteBranch("test", first)).Problems[0].Code);
	}

	[Fact]
	public void DamagedList_DoesNotKeepTheProfileFromOpening_AndIsNotOverwritten()
	{
		_Store.CreateBranch("test", Main, "Other", _Original);
		File.WriteAllText(ListFile, "{");

		Assert.Equal(_Original, _Store.Read("test"));
		Assert.True(_Store.Branches("test").HasOnlyMain);
		Assert.Throws<ProfileException>(() => _Store.CreateBranch("test", Main, "Third", _Original));
		Assert.Equal("{", File.ReadAllText(ListFile));
	}

	[Fact]
	public void Common_OfABranchAndItsSource_IsWhereItStarted()
	{
		_Store.Write("test", Named("A"));
		var branch = _Store.CreateBranch("test", Main, "Other", Named("A"));

		_Store.Write("test", Named("A2"));
		_Store.WriteBranch("test", branch, Named("B"));

		Assert.Equal(Named("A"), Common(Main, branch));
		Assert.Equal(Named("A"), Common(branch, Main));
	}

	[Fact]
	public void Common_OfABranchFromASharedDraft_IsThatDraft_NotTheLastAppliedState()
	{
		_Store.Write("test", Named("A"));
		var branch = _Store.CreateBranch("test", Main, "Other", Named("Draft"));
		Assert.Equal(Named("Draft"), Common(Main, branch));

		_Store.Write("test", Named("A2"));

		Assert.Equal(Named("Draft"), Common(Main, branch));
	}

	[Fact]
	public void Common_OfTwoBranches_IsWhereTheLaterOneLeft()
	{
		_Store.Write("test", Named("A"));
		var first = _Store.CreateBranch("test", Main, "First", Named("A"));
		_Store.WriteBranch("test", first, Named("B"));
		var second = _Store.CreateBranch("test", first, "Second", Named("B"));
		_Store.WriteBranch("test", first, Named("B2"));
		_Store.WriteBranch("test", second, Named("C"));

		Assert.Equal(Named("B"), Common(first, second));
		Assert.Equal(Named("A"), Common(Main, second));
	}

	/// <summary>Otherwise an edit would look like a profile that is gone, and end its live values.</summary>
	[Fact]
	public async Task Read_WhileTheFileIsReplaced_Works()
	{
		var file = Directory.GetFiles(_Folder, "*.json").Single();
		using var isOver = new CancellationTokenSource();
		var saving = Task.Run(() =>
		{
			while (!isOver.IsCancellationRequested)
			{
				try
				{
					SafeWrite.Replace(file, _Original);
				}
				catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
				{
					// Nobody reads as often as this test does, so there may be no gap for it.
				}

				Thread.Sleep(1);
			}
		}, TestContext.Current.CancellationToken);

		for (var number = 0; number < 2000; number++)
		{
			Assert.NotNull(_Store.Find("test"));
			LoadedProfile.Load(file);
		}

		isOver.Cancel();
		await saving;
	}

	/// <summary>
	/// Whoever moves a file over another one has it open for deleting at the end of that, on a busy PC for longer than a second. A
	/// reader that allows this isn't refused.
	/// </summary>
	[Fact]
	public void SafeRead_DoesNotWaitForTheOneThatReplacesTheFile()
	{
		var file = Directory.GetFiles(_Folder, "*.json").Single();
		using var replacing = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.DeleteOnClose);

		Assert.Equal(_Original, SafeRead.Text(file));
	}

	/// <summary>A save on a busy PC can take longer than the reading waits.</summary>
	[Fact]
	public void AFileThatIsInUse_IsListedAsItWas()
	{
		var file = Directory.GetFiles(_Folder, "*.json").Single();
		var catalog = new ProfileCatalog(_Folder);
		var before = Assert.Single(catalog.Read());
		using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
		{
			Assert.Equal(before, Assert.Single(catalog.Read()));
			// Nothing is known of it here.
			Assert.False(Assert.Single(new ProfileCatalog(_Folder).Read()).IsReadable);
		}

		File.WriteAllText(file, "{");
		Assert.False(Assert.Single(catalog.Read()).IsReadable);
		File.Delete(file);
		Assert.Empty(catalog.Read());
	}

	private static ImmutableArray<PackageDto> Globals(string version) => [new() { Id = "My.Extension", Version = version, Global = true }];

	private string? GlobalIn(string version) => new ProfileStore(new(_Folder), static () => null).Branches("test").Versions[version].Globals?.Single().Version;

	/// <summary>However it is kept, a version says which packages for all profiles were in use. Its document doesn't have them.</summary>
	[Fact]
	public void Versions_NameThePackagesForAllProfiles()
	{
		_Store.GlobalsOf = static json => json.Contains("Without") ? null : Globals(ProfileJson.Parse(json).Name!);

		_Store.Write("test", Named("1.0.0"));
		var kept = _Store.KeepVersion("test", Main, Named("2.0.0"), "Good one");
		var none = _Store.KeepVersion("test", Main, Named("Without"), null);
		var branch = _Store.CreateBranch("test", Main, "Other", Named("3.0.0"));

		Assert.Equal("1.0.0", GlobalIn(_Store.Branches("test").Find(Main)!.Applied!));
		Assert.Equal("2.0.0", GlobalIn(kept.Version));
		Assert.Null(GlobalIn(none.Version));
		Assert.Equal("3.0.0", GlobalIn(_Store.Branches("test").Find(branch)!.From!));
	}

	/// <summary>Until then, the app can't know which packages a kept version ran with.</summary>
	[Fact]
	public void TheNewestVersion_WithoutARecordOfThePackages_IsFound()
	{
		const string custom = """ "modifier": { "kind": "custom", "type": "a" } """;
		_Store.GlobalsOf = static _ => null;
		var plain = _Store.KeepVersion("test", Main, Named("Plain"), "Plain");
		Assert.Null(_Store.NewestWithoutGlobals());
		var first = _Store.KeepVersion("test", Main, Json(AxisRoute(extra: "," + custom)), "First");
		Assert.Equal(first.SavedAt, _Store.NewestWithoutGlobals());

		// None is an answer too.
		_Store.GlobalsOf = static _ => [];
		var second = _Store.KeepVersion("test", Main, Json(AxisRoute(extra: "," + custom)).Replace("Test profile", "Other"), "Second");
		Assert.True(plain.SavedAt < first.SavedAt && first.SavedAt < second.SavedAt);
		Assert.Equal(first.SavedAt, _Store.NewestWithoutGlobals());
	}

	/// <summary>The same text with newer code is another state.</summary>
	[Fact]
	public void Start_WithOtherPackagesForAllProfiles_IsAnotherVersion()
	{
		_Store.GlobalsOf = static _ => Globals("1.0.0");
		_Store.NoteStart("test");
		var first = _Store.Branches("test").Find(Main)!.Applied!;
		_Store.NoteStart("test");
		Assert.Equal([first], Versions);

		_Store.GlobalsOf = static _ => Globals("1.0.1");
		_Store.NoteStart("test");
		_Store.NoteStart("test");

		var second = _Store.Branches("test").Find(Main)!.Applied!;
		Assert.Equal([first, second], Versions);
		Assert.Equal(("1.0.0", "1.0.1"), (GlobalIn(first), GlobalIn(second)));

		// Without any it is another one again, and versions from before there was a record had none.
		_Store.GlobalsOf = null;
		_Store.NoteStart("test");
		Assert.Equal(3, Versions.Count);
	}

	[Fact]
	public void Delete_LeavesNamedVersions()
	{
		var branch = _Store.CreateBranch("test", Main, "Other", _Original);
		_Store.KeepVersion("test", branch, Named("B"), null);
		var named = _Store.KeepVersion("test", branch, Named("C"), "Good one");

		_Store.DeleteBranch("test", branch);

		Assert.Equal(Named("C"), _Store.ReadVersion("test", named));
		Assert.Equal(2, Versions.Count);
	}

	[Fact]
	public void OldVersions_GoFirst_ButNotThoseThatAreNeeded()
	{
		var store = Limited(2, 2);
		var named = store.KeepVersion("test", Main, Named("Named"), "Good one");
		store.Write("test", Named("Start"));
		var branch = store.CreateBranch("test", Main, "Other", Named("Start"));
		foreach (var number in Enumerable.Range(1, 4))
		{
			store.Write("test", Named($"Applied {number}"));
			store.KeepVersion("test", Main, Named($"Kept {number}"), null);
		}

		Assert.Equal(["Named", "Start", "Applied 2", "Applied 3", "Kept 3", "Applied 4", "Kept 4"],
			Versions.Select(version => ProfileJson.Parse(store.ReadVersion("test", StoredVersion.Parse(version)!)!).Name));
		Assert.NotNull(store.ReadVersion("test", named));

		// Also with versions missing in between.
		Assert.Equal(Named("Start"), Common(Main, branch));
	}

	[Fact]
	public void Versions_FromBeforeThereWasAList_AreStillInOrder()
	{
		Directory.CreateDirectory(VersionFolder);
		foreach (var number in Enumerable.Range(1, 3))
		{
			File.WriteAllText(Path.Combine(VersionFolder, $"2026010{number}-000000-000.json"), Named($"Old {number}"));
		}

		var store = Limited(2, 50);
		store.Write("test", Named("New"));

		var list = store.Branches("test");
		Assert.Equal(["20260102-000000-000", "20260103-000000-000"], Versions.Take(2));
		Assert.Equal("New", ProfileJson.Parse(store.ReadVersion("test", StoredVersion.Parse(list.Branches[0].Applied!)!)!).Name);
	}

	[Fact]
	public void Common_AfterAMerge_IsWhatWasMerged_InBothDirections()
	{
		var branch = _Store.CreateBranch("test", Main, "Other", _Original);
		var from = _Store.KeepVersion("test", branch, Named("B"), null);
		var into = _Store.KeepVersion("test", Main, Named("A"), null);
		Assert.Equal(_Original, Common(Main, branch));

		_Store.NoteMerge("test", into, from);
		_Store.Write("test", Named("A2"));
		_Store.KeepVersion("test", branch, Named("B2"), null);

		Assert.Equal((Named("B"), Named("B")), (Common(Main, branch), Common(branch, Main)));

		// And then back.
		_Store.NoteMerge("test", _Store.KeepVersion("test", branch, Named("B3"), null), StoredVersion.Parse(_Store.Branches("test").Branches[0].Applied!)!);
		Assert.Equal((Named("A2"), Named("A2")), (Common(Main, branch), Common(branch, Main)));
	}

	[Fact]
	public void MergedVersions_StayWhenOldOnesGo_AndAreForgottenWithTheirBranch()
	{
		var store = Limited(1, 1);
		var branch = store.CreateBranch("test", Main, "Other", _Original);
		var from = store.KeepVersion("test", branch, Named("B"), null);
		var into = store.KeepVersion("test", Main, Named("A"), null);
		store.NoteMerge("test", into, from);
		foreach (var number in Enumerable.Range(1, 3))
		{
			store.KeepVersion("test", branch, Named($"B{number}"), null);
			store.KeepVersion("test", Main, Named($"A{number}"), null);
		}

		Assert.Equal(Named("B"), Common(Main, branch));

		store.DeleteBranch("test", branch);
		Assert.Null(store.Branches("test").Versions[into.Version].MergedFrom);
	}

	private ProfileStore Limited(int applied, int automatic)
	{
		var store = new ProfileStore(new(_Folder), static () => null);
		store.Settings.Change(settings => settings with { KeptApplied = applied, KeptAutomatic = automatic });
		return store;
	}

	[Fact]
	public void Parent_OfOneFromBeforeTheList_StaysWhenTheOneBeforeGetsAName()
	{
		var list = BranchList.Default with { Versions = ImmutableSortedDictionary<string, VersionInfo>.Empty.Add("1", new() { Branch = Main, Name = "The first" }) };

		Assert.Equal("1", list.InfoOf("2", ["1", "2", "3"]).Parent);
		Assert.Equal("2", list.InfoOf("3", ["1", "2", "3"]).Parent);
	}

	[Fact]
	public void Thinning_KeepsAVersionWithANote()
	{
		var list = BranchList.Default with { Versions = ImmutableSortedDictionary<string, VersionInfo>.Empty.Add("1", new() { Branch = Main, Note = "Worked well" }) };

		Assert.Equal(["2"], list.Superfluous(["1", "2", "3"], 1, 1, DateTimeOffset.UtcNow));
	}

	[Fact]
	public void Common_FileMadeByHandWithACircle_Ends()
	{
		var list = BranchList.Default with
		{
			Branches = [..BranchList.Default.Branches, new() { Id = "b", Name = "B", From = "2" }],
			Versions = ImmutableSortedDictionary<string, VersionInfo>.Empty
				.Add("2", new() { Branch = "b", Parent = "3" }).Add("3", new() { Branch = "b", Parent = "2" }),
		};

		Assert.Null(list.CommonVersion("b", Main, ["1", "2", "3"]));
	}
}
