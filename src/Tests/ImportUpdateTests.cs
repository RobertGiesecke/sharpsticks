using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>A script that is imported again updates its profile on a branch of its own. With the app's own store in a temporary folder.</summary>
public sealed class ImportUpdateTests : IDisposable
{
	private const string Script = "my.cs";

	private static readonly Guid Stick = new("12345678-0000-0000-0000-504944564944");
	private static readonly Guid Throttle = new("22345678-0000-0000-0000-504944564944");

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly ProfileStore _Store;
	private readonly EditorSession _Session;
	private readonly string _Profile;

	public ImportUpdateTests()
	{
		_Store = new(new(_Folder), static () => null);
		var services = new EditorServices();
		services.Sessions.NoticeFiles(_Store);
		_Session = new(_Store, "secret") { Services = services };
		_Session.Handle(EditorHello.Text);
		_Profile = Ask("profile.import", ("file", Script), ("text", Setup(1, 2)))["profile"]!.GetValue<string>();
	}

	public void Dispose()
	{
		_Session.Dispose();
		Directory.Delete(_Folder, recursive: true);
	}

	private JsonObject Ask(string type, params (string Name, JsonNode? Value)[] values)
	{
		var request = new JsonObject { ["type"] = type, ["id"] = 1 };
		foreach (var (name, value) in values)
		{
			request[name] = value;
		}

		var reply = JsonNode.Parse(_Session.Handle(request.ToJsonString())!)!.AsObject();
		Assert.True(reply["type"]!.GetValue<string>() != "error", reply.ToJsonString());
		return reply;
	}

	private JsonObject Update(string text, JsonObject? pairs = null) =>
		Ask("profile.import", ("file", Script), ("text", text), ("update", _Profile), ("pairs", pairs));

	/// <summary>What a script with a macro for each of these buttons gives.</summary>
	private static string Setup(params int[] buttons) => Setup([("stick", "windows", Stick, "Stick")], buttons);

	private static string Setup((string Alias, string System, Guid Product, string Name)[] devices, params int[] buttons)
	{
		var document = ProfileExporter.Export(new()
		{
			Name = "Test", Script = Script,
			Routes = [..buttons.Select(static button => new ButtonMacroRoute { Binding = new ButtonBinding(0, 1), OnPress = [new OutputButtonBinding(1, button).Press()] })],
		}).Document;
		var known = devices.ToImmutableSortedDictionary(static device => device.Alias, static device => new DeviceDto
		{
			Identities = ImmutableSortedDictionary<string, DeviceIdentityDto>.Empty.Add(device.System, new() { ProductName = device.Name, ProductGuid = device.Product, InstanceGuid = device.Product }),
		});

		// The exporter calls the only device of these routes "device0".
		return ProfileJson.Write(document with { Devices = known }).Replace("\"device0\"", $"\"{devices[0].Alias}\"");
	}

	private ImmutableArray<RouteDto> Routes(string branch) => ProfileJson.Parse(_Store.ReadBranch(_Profile, branch)!).Routes!.Value;

	private StoredBranch[] ScriptBranches => [.._Store.Branches(_Profile).Branches.Where(static branch => branch.Import == Script)];

	[Fact]
	public void FirstImport_IsKeptAsAVersion()
	{
		var list = _Store.Branches(_Profile);
		var version = list.LastImport(Script, _Store.Versions(_Profile).Select(static version => version.Version));
		Assert.NotNull(version);
		Assert.Equal("Imported from my.cs", list.Versions[version].Name);
		Assert.Empty(ScriptBranches);
	}

	[Fact]
	public void AFileThatIsNew_IsNotImportedAgain()
	{
		foreach (var (buttons, name) in ((int[], string)[])[([9, 1, 2], "Imported from other.cs"), ([9, 1, 2, 5], "Imported again")])
		{
			var branch = Update(Setup(buttons).Replace(Script, "other.cs", StringComparison.Ordinal))["branch"]!.GetValue<string>();
			var list = _Store.Branches(_Profile);
			var last = _Store.Versions(_Profile).Select(static version => version.Version).Where(version => list.BranchOf(version) == branch).Max(StringComparer.Ordinal)!;
			Assert.Equal(name, list.Versions[last].Name);
		}
	}

	[Fact]
	public void SameSetup_IsNamed_AndNothingIsStored()
	{
		var reply = Ask("profile.import", ("file", Script), ("text", Setup(1, 2, 3)));
		Assert.Equal(_Profile, reply["existing"]!["profile"]!.GetValue<string>());
		Assert.Single(_Store.List());
	}

	[Fact]
	public void Update_GoesToItsOwnBranch_WithTheSameIds()
	{
		var before = Routes(BranchList.MainId);
		var text = _Store.Read(_Profile);
		var branch = Update(Setup(9, 1, 2))["branch"]!.GetValue<string>();

		Assert.Equal(text, _Store.Read(_Profile));
		Assert.Equal(before.Select(static route => route.Id), Routes(branch).Skip(1).Select(static route => route.Id));
		var added = Assert.Single(ScriptBranches);
		Assert.Equal((branch, "From my.cs"), (added.Id, added.Name));
	}

	[Fact]
	public void NextUpdate_GoesToTheSameBranch_AndIsComparedWithTheLast()
	{
		var first = Update(Setup(9, 1, 2))["branch"]!.GetValue<string>();
		var before = Routes(first);
		var second = Update(Setup(9, 1, 2, 5))["branch"]!.GetValue<string>();

		Assert.Equal(first, second);
		Assert.Equal(before.Select(static route => route.Id), Routes(second).Take(3).Select(static route => route.Id));
	}

	[Fact]
	public void SameAgain_ChangesNothing()
	{
		Assert.True(Update(Setup(1, 2))["unchanged"]!.GetValue<bool>());
		Assert.Empty(ScriptBranches);
	}

	[Fact]
	public void EditedBranch_IsLeftAlone()
	{
		var first = Update(Setup(1, 2, 3))["branch"]!.GetValue<string>();
		_Store.WriteDraft(_Profile, first, """{ "savedAt": "2026-01-01T00:00:00Z", "base": "x", "document": {} }""");
		var second = Update(Setup(1, 2, 3, 4))["branch"]!.GetValue<string>();

		Assert.NotEqual(first, second);
		Assert.Equal(3, Routes(first).Length);
		Assert.Equal(4, Routes(second).Length);
	}

	[Fact]
	public void Squash_KeepsTheImports()
	{
		Update(Setup(1, 2, 3));
		Update(Setup(1, 2, 3, 4));
		var list = _Store.Branches(_Profile);
		var versions = _Store.Versions(_Profile).Select(static version => version.Version).ToArray();
		var imports = versions.Where(version => list.Versions.GetValueOrDefault(version)?.Import is not null).ToArray();
		Assert.Equal(3, imports.Length);
		Assert.Equal("version.import", Assert.Throws<ProfileException>(() => _Store.SquashVersions(_Profile, StoredVersion.Parse(imports.Order().ElementAt(1))!, StoredVersion.Parse(imports.Order().Last())!)).Problems[0].Code);
	}

	[Fact]
	public void DeviceWithAnotherId_IsKnownByItsHardware()
	{
		var branch = Update(Setup([("renamed", "windows", Stick, "Stick")], 1, 2, 3))["branch"]!.GetValue<string>();
		var document = ProfileJson.Parse(_Store.ReadBranch(_Profile, branch)!);
		Assert.Equal(["stick"], document.Devices!.Keys);
		Assert.DoesNotContain("renamed", ProfileJson.Write(document));
	}

	[Fact]
	public void DeviceOfTheOtherSystem_IsAskedFor_AndBecomesASecondIdentity()
	{
		var text = Setup([("other", "linux", Throttle, "Other name")], 1, 2, 3);
		var asked = Update(text);
		Assert.Empty(ScriptBranches);
		var device = Assert.Single(asked["devices"]!.AsArray())!;
		Assert.Equal(("other", "Other name", "stick"), (device["device"]!.GetValue<string>(), device["name"]!.GetValue<string>(), device["candidates"]![0]!["device"]!.GetValue<string>()));

		var branch = Update(text, new() { ["other"] = "stick" })["branch"]!.GetValue<string>();
		var stick = Assert.Single(ProfileJson.Parse(_Store.ReadBranch(_Profile, branch)!).Devices!);
		Assert.Equal("stick", stick.Key);
		Assert.Equal(["linux", "windows"], stick.Value.Identities!.Keys);
	}

	[Fact]
	public void DeviceOfTheOtherSystem_CanBeANewOne()
	{
		var branch = Update(Setup([("other", "linux", Throttle, "Other name")], 1, 2), new() { ["other"] = null })["branch"]!.GetValue<string>();
		Assert.Equal(["other", "stick"], ProfileJson.Parse(_Store.ReadBranch(_Profile, branch)!).Devices!.Keys);
	}

	[Fact]
	public void SharedDeviceFile_GetsWhatIsNew_AndStaysTheProfiles()
	{
		var now = ProfileJson.Parse(_Store.Read(_Profile)!);
		var file = _Store.CreateDeviceFile("mine", ProfileJson.Write(new DeviceFileDocument { FileKind = DeviceFileDocument.DevicesFileKind, FormatVersion = ProfileDocument.CurrentFormatVersion, Devices = now.Devices }) + "\n");
		_Store.Save(_Profile, ProfileJson.Write(now with { DeviceFile = file, Devices = null }) + "\n");

		var branch = Update(Setup([("other", "linux", Throttle, "Other name")], 1, 2, 3), new() { ["other"] = "stick" })["branch"]!.GetValue<string>();

		var document = ProfileJson.Parse(_Store.ReadBranch(_Profile, branch)!);
		Assert.Equal(file, document.DeviceFile);
		Assert.Null(document.Devices);
		Assert.Equal(["linux", "windows"], Assert.Single(_Store.ReadDeviceFile(file).Devices!).Value.Identities!.Keys);
	}

	[Fact]
	public void WhatTheProfileHasOtherwise_StaysOutOfTheSharedFile()
	{
		var now = ProfileJson.Parse(_Store.Read(_Profile)!);
		var file = _Store.CreateDeviceFile("mine", ProfileJson.Write(new DeviceFileDocument { FileKind = DeviceFileDocument.DevicesFileKind, FormatVersion = ProfileDocument.CurrentFormatVersion, Devices = now.Devices }) + "\n");
		var own = ImmutableSortedDictionary<string, DeviceDto>.Empty.Add("stick", new() { Name = "Mine" });
		_Store.Save(_Profile, ProfileJson.Write(now with { DeviceFile = file, Devices = own }) + "\n");
		var text = _Store.Read(_Profile);

		var branch = Update(Setup([("other", "linux", Throttle, "Other name")], 1, 2, 3), new() { ["other"] = "stick" })["branch"]!.GetValue<string>();

		var shared = Assert.Single(_Store.ReadDeviceFile(file).Devices!).Value;
		Assert.Equal((null, "linux, windows"), (shared.Name, string.Join(", ", shared.Identities!.Keys)));
		Assert.Equal(text, _Store.Read(_Profile));
		var stick = Assert.Single(ProfileJson.Parse(_Store.ReadBranch(_Profile, branch)!).Devices!).Value;
		Assert.Equal(("Mine", null), (stick.Name, stick.Identities));
	}

	[Fact]
	public void Script_ComesWithAFileNameAndNotes()
	{
		var reply = Ask("profile.script", ("profile", _Profile), ("document", JsonNode.Parse(_Store.Read(_Profile)!)));
		Assert.Equal("Test.cs", reply["file"]!.GetValue<string>());
		Assert.Contains("BuildAndRunAsConsole", reply["text"]!.GetValue<string>());
		Assert.Equal(JsonValueKind.Array, reply["notes"]!.GetValueKind());
	}
}
