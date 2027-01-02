using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What is set for the app on this PC, from the page to its file.</summary>
public sealed class EditorSettingsTests : IDisposable
{
	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks settings").FullName;
	private readonly ProfileStore _Store;
	private readonly EditorSession _Session;
	private readonly FakePrograms _Programs = new();
	private readonly List<string> _Pushed = [];

	public EditorSettingsTests()
	{
		var profiles = Path.Combine(_Home, "profiles");
		Directory.CreateDirectory(profiles);
		Directory.CreateDirectory(OwnFolder);
		_Store = new(new(profiles), static () => null);
		_Session = new(_Store, "secret") { Services = new() { Settings = new SettingsForEditor(_Store.Settings, OwnFolder, new(_Programs, static () => [])) }, Push = _Pushed.Add };
		_Session.Handle(EditorHello.Text);
	}

	private string OwnFolder => Path.Combine(_Home, "packages");

	public void Dispose()
	{
		_Session.Dispose();
		Directory.Delete(_Home, recursive: true);
	}

	private JsonNode Ask(string type, string name = "none", JsonNode? value = null) =>
		JsonNode.Parse(_Session.Handle(new JsonObject { ["type"] = type, ["id"] = 2, [name] = value }.ToJsonString()))!;

	private string Folder(string name, params string[] files)
	{
		var folder = Directory.CreateDirectory(Path.Combine(_Home, name)).FullName;
		foreach (var file in files)
		{
			File.WriteAllText(Path.Combine(folder, file), name);
		}

		return folder;
	}

	[Fact]
	public void LookingForNewerExtensions_CanBeTurnedOff()
	{
		Assert.True(Ask("settings.get")["newer"]!.GetValue<bool>());
		Assert.False(Ask("settings.newer", "on", false)["newer"]!.GetValue<bool>());
		Assert.False(_Store.Settings.Current.LooksForNewer);
		Assert.Equal("request.invalid", Ask("settings.newer", "on", "maybe")["code"]!.GetValue<string>());
	}

	[Fact]
	public void Suggestions_AreOn_AndCanBeTurnedOff()
	{
		Assert.True(Ask("settings.get")["suggests"]!.GetValue<bool>());
		Assert.False(Ask("settings.suggest", "on", false)["suggests"]!.GetValue<bool>());
		Assert.False(_Store.Settings.Current.SuggestsExtensions);
		Assert.Equal("request.invalid", Ask("settings.suggest", "on", "maybe")["code"]!.GetValue<string>());
	}

	[Fact]
	public void WhatIsNotSuggested_StaysSo_UntilTheUserTakesItBack()
	{
		var settings = _Session.Services.Settings!;
		settings.Suggest("Acme.Box", false);
		settings.Suggest("ACME.box", false);
		settings.Suggest("Acme.Other", false);
		Assert.Equal(["ACME.box", "Acme.Other"], Ask("settings.get")["notSuggested"]!.AsArray().Select(static id => id!.GetValue<string>()));

		Assert.Equal(["Acme.Other"], Ask("settings.suggestAgain", "package", "acme.box")["notSuggested"]!.AsArray().Select(static id => id!.GetValue<string>()));
		Assert.Equal(["Acme.Other"], _Store.Settings.Current.NotSuggested);
	}

	[Fact]
	public void HowManyVersionsStay_IsChangedOneByOne()
	{
		var before = Ask("settings.get");
		Assert.Equal((100, 50, OwnFolder), (before["applied"]!.GetValue<int>(), before["automatic"]!.GetValue<int>(), before["ownFolder"]!.GetValue<string>()));
		Ask("settings.versions", "applied", 7);
		var after = Ask("settings.versions", "automatic", 8);
		Assert.Equal((7, 8), (after["applied"]!.GetValue<int>(), after["automatic"]!.GetValue<int>()));
		Assert.Equal("request.invalid", Ask("settings.versions", "applied", 0)["code"]!.GetValue<string>());
		Assert.Equal("request.invalid", Ask("settings.versions", "applied", "many")["code"]!.GetValue<string>());
		Assert.Equal((7, 8), (_Store.Settings.Current.KeptApplied, _Store.Settings.Current.KeptAutomatic));
	}

	[Fact]
	public void TheSound_IsOnUntilItIsTurnedOff()
	{
		Assert.True(Ask("settings.get")["sound"]!.GetValue<bool>());
		Assert.False(Ask("settings.sound", "on", false)["sound"]!.GetValue<bool>());
		Assert.Equal("request.invalid", Ask("settings.sound", "on", "no")["code"]!.GetValue<string>());
		Assert.False(_Store.Settings.Current.PlaysSound);
	}

	[Fact]
	public void StartAtLogin_IsWhatTheSystemSays_AndIsSetThere()
	{
		// As the menu of the icon does it: both read the same place, so neither can say something else.
		var login = new StartAtLoginFile(Path.Combine(_Home, "login"));
		using var session = new EditorSession(_Store, "secret") { Services = new() { Settings = new SettingsForEditor(_Store.Settings, OwnFolder, new(_Programs, static () => []), login) } };
		session.Handle(EditorHello.Text);
		JsonNode Ask(string type, JsonNode? on = null) => JsonNode.Parse(session.Handle(new JsonObject { ["type"] = type, ["id"] = 2, ["on"] = on }.ToJsonString()))!;

		Assert.False(Ask("settings.get")["login"]!.GetValue<bool>());
		Assert.True(Ask("settings.login", true)["login"]!.GetValue<bool>());
		Assert.True(login.IsEnabled);
		Assert.Equal("request.invalid", Ask("settings.login", "yes")["code"]!.GetValue<string>());

		// Changed by the menu meanwhile.
		login.IsEnabled = false;
		Assert.False(Ask("settings.get")["login"]!.GetValue<bool>());
	}

	[Fact]
	public void WhereTheAppDoesNotStartAtLogin_ThePageIsNotToldAndCanNotSetIt()
	{
		Assert.Null(Ask("settings.get")["login"]);
		Assert.Equal("settings.login", Ask("settings.login", "on", true)["code"]!.GetValue<string>());
	}

	[Theory]
	[InlineData(@"C:\Users\me\sharpsticks\packages", @"C:\Users\me\sharpsticks", @"\packages")]
	[InlineData("/home/me/.local/share/sharpsticks/packages", "/home/me/.local/share/sharpsticks", "/packages")]
	[InlineData(@"D:\feed\", @"D:", @"\feed\")]
	[InlineData("packages", "", "packages")]
	[InlineData(@"C:\", "", @"C:\")]
	[InlineData(@"C:\tools\A program with a very long name for its file.exe", @"C:\tools\A program with a ver", "y long name for its file.exe")]
	public void APath_IsCutBeforeItsLastName_SoThatTheMiddleGivesWay(string path, string head, string tail) =>
		Assert.Equal((head, tail), PathParts.Split(path));

	[Fact]
	public void TheCommandForCode_StartsWithAProgramThatIsThere()
	{
		var program = Path.Combine(Folder("an editor", "editor.exe"), "editor.exe");
		var command = $"\"{program}\" {{solution}} --line {{line}} {{file}}";
		Assert.Equal(command, Ask("settings.codeCommand", "command", $" {command} ")["codeCommand"]!.GetValue<string>());
		Assert.Equal(command, _Store.Settings.Current.CodeCommand);
		Assert.All([program, "editor.exe", $"\"{program}.gone\"", @"\\server\share\editor.exe", "\"//server/share/editor.exe\""],
			wrong => Assert.Equal("command.path", Ask("settings.codeCommand", "command", wrong)["code"]!.GetValue<string>()));
		Assert.Equal(string.Empty, Ask("settings.codeCommand", "command", " ")["codeCommand"]!.GetValue<string>());
		Assert.Empty(_Store.Settings.Current.CodeCommand);
	}

	[Fact]
	public void TheProgramForCode_IsSearchedOnlyWhenAsked_AndStored()
	{
		const string rider = @"C:\Rider\bin\rider64.exe";
		_Programs.StartMenu = [rider];
		_Programs.There.Add(rider);
		Assert.Empty(Ask("settings.get")["codePrograms"]!.AsArray());
		Assert.Equal("custom.program", Ask("settings.codeProgram", "program", "rider")["code"]!.GetValue<string>());

		var found = Assert.Single(Ask("settings.findCodePrograms")["codePrograms"]!.AsArray())!;
		Assert.Equal(("rider", "Rider", rider), (found["id"]!.GetValue<string>(), found["name"]!.GetValue<string>(), found["path"]!.GetValue<string>()));
		Assert.Equal("rider", Ask("settings.codeProgram", "program", "rider")["codeProgram"]!["id"]!.GetValue<string>());
		Assert.Equal(new() { Id = "rider", Name = "Rider", Path = rider, OpensSolution = true }, _Store.Settings.Current.CodeProgram);

		// It stays chosen, so that the page can say that it is gone.
		_Programs.There.Clear();
		var gone = Ask("settings.get");
		Assert.Empty(gone["codePrograms"]!.AsArray());
		Assert.Equal("Rider", gone["codeProgram"]!["name"]!.GetValue<string>());
		Assert.Null(Ask("settings.codeProgram", "program", "")["codeProgram"]);
	}

	[Fact]
	public void AnOwnCommand_IsChosenUntilItIsRemoved()
	{
		var program = Path.Combine(Folder("editor", "editor.exe"), "editor.exe");
		Assert.Equal("own", Ask("settings.codeCommand", "command", $"\"{program}\"")["codeProgram"]!["id"]!.GetValue<string>());
		Assert.Null(Ask("settings.codeCommand", "command", "")["codeProgram"]);
	}

	[Fact]
	public void AFolder_IsAddedOnceAndForgotten()
	{
		var folder = Folder("shared", "Contoso.Smooth.1.0.0.nupkg", "readme.txt");
		// As the file manager copies it.
		var added = Assert.Single(Ask("settings.addFolder", "path", $"\"{folder}{Path.DirectorySeparatorChar}\"")["folders"]!.AsArray())!;
		Assert.Equal((folder, 1), (added["path"]!.GetValue<string>(), added["packages"]!.GetValue<int>()));
		// Now there are other extensions to add.
		Assert.Single(_Pushed, static text => text.Contains("\"extensions.changed\"", StringComparison.Ordinal));
		Assert.Equal("folder.known", Ask("settings.addFolder", "path", folder)["code"]!.GetValue<string>());
		Assert.Equal("folder.known", Ask("settings.addFolder", "path", OwnFolder)["code"]!.GetValue<string>());
		Assert.Equal("folder.missing", Ask("settings.addFolder", "path", Path.Combine(_Home, "nowhere"))["code"]!.GetValue<string>());
		Assert.All(["shared", @"\\server\share", "//server/share", string.Empty],
			path => Assert.Equal("folder.path", Ask("settings.addFolder", "path", path)["code"]!.GetValue<string>()));

		// It may be on a drive that is taken out.
		Directory.Delete(folder, recursive: true);
		Assert.Null(Assert.Single(Ask("settings.get")["folders"]!.AsArray())!["packages"]);
		Assert.Empty(Ask("settings.removeFolder", "path", folder)["folders"]!.AsArray());
		Assert.Empty(_Store.Settings.Current.PackageFolders);
	}

	[Fact]
	public void PackagesInOtherFolders_AreFound()
	{
		var folder = Folder("shared", "Contoso.Smooth.1.0.0.nupkg", "Contoso.Smooth.2.0.0.nupkg", "Globals.Extensions.1.0.0-debug.1.nupkg");
		File.WriteAllText(Path.Combine(OwnFolder, "Contoso.Smooth.1.0.0.nupkg"), "own");
		List<string> others = [folder, Path.Combine(_Home, "gone")];
		var files = new PackageFiles(OwnFolder, Path.Combine(_Home, "nuget")) { Others = () => others };

		// A debug version is the app's own, and only its folder has those.
		Assert.Equal(["2.0.0", "1.0.0"], files.All().Select(static package => package.Version));
		Assert.Equal(Path.Combine(OwnFolder, "Contoso.Smooth.1.0.0.nupkg"), files.PathOf("Contoso.Smooth", "1.0.0"));
		Assert.Equal(Path.Combine(folder, "Contoso.Smooth.2.0.0.nupkg"), files.PathOf("Contoso.Smooth", "2.0.0"));
		Assert.Null(files.PathOf("Contoso.Smooth", "3.0.0"));

		var project = new HostProject("1.0.0", OwnFolder) { MoreFolders = () => files.FoundOthers };
		var hash = project.ContentHash([]);
		Assert.Contains(folder, Config());
		Assert.DoesNotContain("gone", Config());
		others.Clear();
		Assert.DoesNotContain(folder, Config());
		// No program is built again because of a folder.
		Assert.Equal(hash, project.ContentHash([]));

		string Config() => project.Files([]).Single(static file => file.Name == "NuGet.Config").Text;
	}

	[Fact]
	public async Task ThePage_KnowsWhatTheAppAnswers()
	{
		var settings = new AppSettings((type, _) => Task.FromResult(JsonDocument.Parse(type switch
		{
			"versionPrograms.list" => """
				{ "keep": 30, "sdk": true, "native": false, "nativeTools": "clang", "profiles": [ { "profile": "test", "making": false, "applied": "20261229-070000-000", "programs": [
					{ "program": "a", "versions": [ "20261229-070000-000" ], "name": "Good one", "builtAt": "2026-12-29T07:00:00Z", "native": true, "asked": false, "running": true, "broken": false, "size": 10200000 },
					{ "program": "b", "versions": [ "20251228-070000-000" ], "builtAt": "2026-12-29T07:00:00Z", "native": false, "asked": true, "running": false, "broken": true, "size": 2600000 } ] } ] }
				""",
			"key.get" => """{ "newAtStart": false }""",
			"key.new" => """{ "newAtStart": false, "key": "new" }""",
			"key.atStart" => """{ "newAtStart": true }""",
			_ => """{ "linux": false, "applied": 1, "automatic": 2, "ownFolder": "own", "sound": true, "newer": true, "suggests": true, "notSuggested": [ "Acme.Box" ], "codeCommand": "", "codeProgram": { "id": "own", "name": "", "path": "" }, "codePrograms": [ { "id": "rider", "name": "Rider", "path": "r" } ], "folders": [ { "path": "a", "packages": 3 }, { "path": "b" } ] }""",
		}).RootElement));
		await settings.NeedProgramsAsync();
		await settings.LoadAsync();

		var made = settings.ProgramsOf("TEST");
		Assert.Equal((2, 12_800_000L, false), (settings.Total, settings.TotalSize, settings.HasNative));
		Assert.Equal("a", made.Of(made.Applied!)?.Key);
		Assert.Equal("Good one", made.Programs[0].Label(DateTime.Now));
		Assert.StartsWith("Applied, 28 Dec 2025", made.Programs[1].Label(new(2026, 12, 29)));
		Assert.Equal([3, null], settings.Current!.Folders.Select(static folder => folder.Packages));
		Assert.Equal("Acme.Box", Assert.Single(settings.Current.NotSuggested));
		Assert.False(settings.NewKeyAtStart);
		Assert.Equal("new", await settings.MakeKeyAsync());
		await settings.RenewKeyAtStartAsync(true);
		Assert.True(settings.NewKeyAtStart);
		Assert.Equal(["10.2 MB", "120 MB", "1.5 GB"], new[] { 10_200_000L, 120_000_000, 1_500_000_000 }.Select(MadeProgram.SizeText));
	}

	[Fact]
	public async Task WithoutTheApp_ThePageSaysWhy()
	{
		var settings = new AppSettings(static (_, _) => Task.FromException<JsonElement>(new HostException("versionPrograms.unavailable", "Not here.")));
		await settings.NeedProgramsAsync();
		await settings.LoadAsync();
		Assert.Equal(("Not here.", "Not here.", false), (settings.NoPrograms, settings.NoSettings, settings.KnowsPrograms));
	}
}
