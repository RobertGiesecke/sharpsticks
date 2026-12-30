using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>While a file is replaced, Windows can say for a moment that it isn't there, and on a busy disk for longer.</summary>
public sealed class FileReplacementTests : IDisposable
{
	private const string Picture = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef.webp";

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly string _File;
	private readonly string _Text = Json(ButtonRoute);

	public FileReplacementTests()
	{
		_File = Path.Combine(_Folder, "test.sharpsticks.json");
		File.WriteAllText(_File, _Text);
	}

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	/// <summary>Otherwise a save could stop the profile, or delete a picture that only this file names.</summary>
	[Fact]
	public async Task AFileThatTheAppReplaces_IsThereAllTheTime()
	{
		var cancellation = TestContext.Current.CancellationToken;
		var pictures = Directory.CreateDirectory(Path.Combine(_Folder, "pictures")).FullName;
		File.WriteAllText(Path.Combine(pictures, Picture), "old");
		File.SetLastWriteTimeUtc(Path.Combine(pictures, Picture), DateTime.UtcNow - PictureFiles.KeptFor - FromHours(1));
		var saved = Path.Combine(_Folder, "saved");
		File.WriteAllText(saved, _Text.Replace("Test profile", $"Saved {Picture}"));
		var known = new ProfileCatalog(_Folder);
		Assert.Equal("Test profile", Assert.Single(known.Read()).Name);

		using var isGone = new ManualResetEventSlim();
		using var goesOn = new ManualResetEventSlim();
		var replacing = Task.Factory.StartNew(() => FileReplacements.Move(saved, _File, (from, to) =>
		{
			File.Delete(to);
			isGone.Set();
			goesOn.Wait(Patience.Limit);
			File.Move(from, to);
		}), cancellation, TaskCreationOptions.LongRunning, TaskScheduler.Default);
		try
		{
			Assert.True(isGone.Wait(Patience.Limit, cancellation));
			var before = Task.Run(() => known.Read(), cancellation);
			// Nothing was read here yet, as when the app has just started.
			var first = Task.Run(() => new ProfileStore(new(_Folder), static () => null).Find("test"), cancellation);
			var loaded = Task.Run(() => LoadedProfile.Load(_File), cancellation);
			var deleted = Task.Run(() => new PictureFiles(_Folder).CleanUp(DateTime.UtcNow), cancellation);

			// Longer than a file may be missing that nobody replaces.
			await Task.WhenAny(Task.WhenAny(before, first, loaded, deleted), Task.Delay(500, cancellation));
			// Nobody has to wait for that.
			var exists = SafeRead.Exists(_File, static _ => Assert.Fail("It waits."));
			goesOn.Set();
			await replacing;

			Assert.NotNull(await first);
			Assert.Equal($"Saved {Picture}", (await first)!.Name);
			Assert.Equal($"Saved {Picture}", Assert.Single(await before).Name);
			Assert.True(exists);
			Assert.Equal($"Saved {Picture}", (await loaded).Document.Name);
			Assert.Empty(await deleted);
		}
		finally
		{
			goesOn.Set();
			await replacing;
		}

		Assert.False(FileReplacements.IsUnderway(_File));
		File.Delete(_File);
		Assert.Empty(known.Read());
	}

	/// <summary>Another program replaces it, so nobody says so.</summary>
	[Fact]
	public void AFileThatIsMissingForAMoment_IsStillThere()
	{
		File.Delete(_File);
		Assert.True(SafeRead.Exists(_File, _ => File.WriteAllText(_File, _Text)));
		File.Delete(_File);
		Assert.Equal(_Text, SafeRead.Text(_File, _ => File.WriteAllText(_File, _Text)));

		File.Delete(_File);
		Assert.False(SafeRead.Exists(_File));
		Assert.Throws<FileNotFoundException>(() => SafeRead.Text(_File));
	}

	private ProfileStore Open() => new(new(_Folder), static () => null);

	/// <summary>As another process of the app has it while Windows moves the new state over the old one.</summary>
	/// <param name="isNew">False: it has taken so long that nobody waits for more than another second.</param>
	private static void Hold(string path, bool isNew = false)
	{
		File.Move(path, path + ".new");
		File.SetLastWriteTimeUtc(path + ".new", DateTime.UtcNow - (isNew ? TimeSpan.Zero : FromSeconds(9)));
	}

	private static void LetGo(string path) => File.Move(path + ".new", path);

	/// <summary>A profile that starts reads its file in a process of its own. It must not fail because the app saves an edit just then.</summary>
	[Fact]
	public async Task AFileThatAnotherProcessReplacesSlowly_IsWaitedFor()
	{
		var cancellation = TestContext.Current.CancellationToken;
		Hold(_File, isNew: true);
		var loaded = Task.Run(() => LoadedProfile.Load(_File), cancellation);
		var text = Task.Run(() => SafeRead.TextOrNull(_File), cancellation);
		await Task.Delay(1500, cancellation);
		LetGo(_File);
		Assert.Equal("Test profile", (await loaded).Document.Name);
		Assert.Equal(_Text, await text);
	}

	/// <summary>The command "editor" runs beside the app, with a store of its own. An empty state that it saves would replace the real one.</summary>
	[Fact]
	public async Task WhatAnotherProcessReplaces_IsNotTakenForEmpty()
	{
		var app = Open();
		var branch = app.CreateBranch("test", BranchList.MainId, "Other", _Text);
		app.Settings.Change(static settings => settings with { KeptApplied = 7 });
		app.KeepPlace(new("test", "here"));
		var settings = new AppSettingsFile(Path.Combine(_Folder, "app", "settings.json"));
		settings.Change(static document => document with { Order = [new() { First = "one", Second = "two" }] });
		app.WriteDeviceFile(DeviceLibrary.FileName, """{ "formatVersion": 1, "fileKind": "devices", "devices": { "stick": { "name": "Stick" } } }""");
		string[] files =
		[
			Path.Combine(_Folder, "versions", "test", "branches.json"), Path.Combine(_Folder, "versions", "settings.json"), Path.Combine(_Folder, "versions", "last-places.json"),
			Path.Combine(_Folder, "app", "settings.json"), Path.Combine(_Folder, DeviceLibrary.FileName),
		];
		var texts = files.Select(File.ReadAllText).ToArray();
		var command = Open();
		Array.ForEach(files, static path => Hold(path));

		// Each of them waits for a second.
		await Task.WhenAll(
			Refused<ProfileException>(() => command.CreateBranch("test", BranchList.MainId, "Third", _Text)),
			Refused<IOException>(() => command.Settings.Change(static settings => settings with { KeptAutomatic = 9 })),
			Refused<ProfileException>(() => new AppSettingsFile(files[3]).Change(static document => document with { Order = [] })),
			Refused<ProfileException>(() => Open().RenewLibrary("""{ "formatVersion": 1, "fileKind": "devices", "devices": {} }""", out _)),
			Task.Run(() => Open().KeepPlace(new("other", "there"))));

		Array.ForEach(files, LetGo);
		Assert.Equal(texts, files.Select(File.ReadAllText));
		command.CreateBranch("test", BranchList.MainId, "Third", _Text);
		command.Settings.Change(static settings => settings with { KeptAutomatic = 9 });
		Assert.Equal("Other", app.Branches("test").Find(branch)?.Name);
		Assert.Equal((7, 9), (app.Settings.Current.KeptApplied, app.Settings.Current.KeptAutomatic));

		static Task Refused<T>(Action action) where T : Exception => Task.Run(() => Assert.Throws<T>(action));
	}

	/// <summary>With the defaults or without the names, versions would be deleted that the user keeps. The profile is applied all the same.</summary>
	[Fact]
	public void WithoutReadableSettings_NothingIsThinnedOut()
	{
		var settings = Path.Combine(_Folder, "versions", "settings.json");
		Open().Settings.Change(static settings => settings with { KeptApplied = 1000 });
		// More than the default keeps.
		var folder = Directory.CreateDirectory(Path.Combine(_Folder, "versions", "test")).FullName;
		for (var number = 0; number < HostSettings.Default.KeptApplied + 5; number++)
		{
			File.WriteAllText(Path.Combine(folder, StoredVersion.NameFor(DateTimeOffset.UtcNow.AddDays(-400).AddMinutes(number)) + ".json"), _Text);
		}

		var before = Directory.GetFiles(folder).Length;
		Hold(settings);
		Open().Write("test", _Text.Replace("Test profile", "New"));
		LetGo(settings);

		Assert.InRange(Directory.GetFiles(folder).Length, before + 1, before + 3);
	}

	/// <summary>The only file that names it can't be read just now.</summary>
	[Fact]
	public void APicture_StaysWhileAnotherProcessReplacesAFile()
	{
		var pictures = Directory.CreateDirectory(Path.Combine(_Folder, "pictures")).FullName;
		File.WriteAllText(Path.Combine(pictures, Picture), "old");
		File.SetLastWriteTimeUtc(Path.Combine(pictures, Picture), DateTime.UtcNow - PictureFiles.KeptFor - FromHours(1));
		File.WriteAllText(_File, _Text.Replace("Test profile", Picture));
		Hold(_File);
		Assert.Empty(new PictureFiles(_Folder).CleanUp(DateTime.UtcNow));
		LetGo(_File);
		Assert.Empty(new PictureFiles(_Folder).CleanUp(DateTime.UtcNow));
		File.Delete(_File);
		Assert.Equal([Picture], new PictureFiles(_Folder).CleanUp(DateTime.UtcNow));
	}

	/// <summary>Another thread changes it. Without its lock, somebody builds or cleans up as if there were no extensions.</summary>
	[Fact]
	public async Task TheExtensions_AreNotTakenForNone()
	{
		var cancellation = TestContext.Current.CancellationToken;
		var path = Path.Combine(_Folder, ExtensionFile.Name);
		var file = new ExtensionFile(path);
		Assert.Empty(file.Read().Global);
		file.Update(static record => record with { Global = [new() { Id = "My.Extension", Version = "1.0.0" }] });
		File.Copy(path, path + ".copy");
		using var isGone = new ManualResetEventSlim();
		using var goesOn = new ManualResetEventSlim();
		var replacing = Task.Factory.StartNew(() => FileReplacements.Move(path + ".copy", path, (from, to) =>
		{
			File.Delete(to);
			isGone.Set();
			goesOn.Wait(Patience.Limit);
			File.Move(from, to);
		}), cancellation, TaskCreationOptions.LongRunning, TaskScheduler.Default);
		Assert.True(isGone.Wait(Patience.Limit, cancellation));
		var reading = Task.Run(file.Read, cancellation);
		await Task.WhenAny(reading, Task.Delay(300, cancellation));
		goesOn.Set();
		await replacing;
		Assert.Single((await reading).Global);
	}

	[Fact]
	public void TextOrNull_WaitsOnlyForAReplacement()
	{
		static void Never(TimeSpan _) => Assert.Fail("It waits.");
		Assert.Equal(_Text, SafeRead.TextOrNull(_File, Never));
		Assert.Null(SafeRead.TextOrNull(Path.Combine(_Folder, "never.json"), Never));
		Assert.Null(SafeRead.TextOrNull(Path.Combine(_Folder, "no folder", "never.json"), Never));

		Hold(_File, isNew: true);
		Assert.Equal(_Text, SafeRead.TextOrNull(_File, _ => LetGo(_File)));
		// The rest of an old one beside the file is nothing to wait for.
		File.WriteAllText(_File + ".new", "rest");
		Assert.Equal(_Text, SafeRead.TextOrNull(_File, Never));
	}

	/// <summary>A process ended before it could move the file, a while ago. Nobody waits, and what it holds is kept.</summary>
	[Fact]
	public void WhatAnEndedProcessHasLeft_IsKeptAside()
	{
		var path = Path.Combine(_Folder, "versions", "settings.json");
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		File.WriteAllText(path + ".new", "rest");
		File.SetLastWriteTimeUtc(path + ".new", DateTime.UtcNow - FromMinutes(5));
		Assert.Null(SafeRead.TextOrNull(path, static _ => Assert.Fail("It waits.")));

		var settings = new HostSettingsFile(path);
		Assert.Equal(HostSettings.Default.KeptApplied, settings.Current.KeptApplied);
		settings.Change(static settings => settings with { KeptApplied = 7 });

		Assert.Equal(7, settings.Current.KeptApplied);
		var left = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!), file => file != path);
		Assert.StartsWith(path + ".left-", left);
		Assert.Equal("rest", File.ReadAllText(left));
	}
	[Theory]
	[InlineData(SearchOption.TopDirectoryOnly, "one.json")]
	[InlineData(SearchOption.AllDirectories, "one.json,versions/two.json")]
	public void AList_HasWhatIsReplacedWhileItIsRead(SearchOption depth, string expected)
	{
		string[] replaced = [Path.Combine(_Folder, "one.json"), Path.Combine(_Folder, "versions", "two.json"), Path.Combine(_Folder, "three.txt"), _Folder + "-other.json"];

		var files = FileReplacements.List(_Folder, ".json", depth, _ =>
		{
			foreach (var path in replaced)
			{
				FileReplacements.Move(path + ".new", path, static (_, _) => { });
			}

			return [];
		});

		Assert.Equal(expected.Split(','), files.Select(path => Path.GetRelativePath(_Folder, path).Replace('\\', '/')).Order(StringComparer.Ordinal));
		Assert.Empty(FileReplacements.List(_Folder, ".json", depth, static _ => []));
	}
}