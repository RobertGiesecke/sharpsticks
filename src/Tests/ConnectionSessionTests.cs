using SharpSticks.App;
using SharpSticks.Profiles;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>What a page can do with the connections of the PC, and who hears of it.</summary>
public sealed class ConnectionSessionTests : IDisposable
{
	public const string Kinds =
		"""
		{ "type": "game.server", "category": "connection", "package": "Demo.Game", "label": "Demo Game", "description": "The way to the game.", "properties": [
			{ "name": "passphrase", "value": "text", "required": true, "secret": true, "label": "Passphrase" },
			{ "name": "port", "value": "integer", "required": false, "default": 4000, "label": "Port" },
			{ "name": "folder", "value": "text", "required": false, "nullable": true, "default": null, "label": "Game folder", "advanced": true } ] },
		{ "type": "game.state", "category": "source", "output": "button", "package": "Demo.Game", "label": "Game state", "properties": [
			{ "name": "field", "value": "text", "required": true, "label": "State" },
			{ "name": "connection", "value": "connection", "connection": "game.server", "required": false, "label": "Connection" } ] }
		""";

	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks connections").FullName;
	private readonly ProfileStore _Store;
	private readonly ConnectionStore _Connections;
	private readonly SimulatedBuilds _Builds;
	private readonly EditorSession _Session;
	private readonly List<string> _Told = [];
	private readonly Restarts _Control = new();
	private readonly EditorServices _Services;

	public ConnectionSessionTests()
	{
		var file = Path.Combine(_Home, "kinds.json");
		File.WriteAllText(file, $$"""{ "state": "ok", "errors": [], "packagesToAgree": [], "kinds": [{{Kinds}}], "extensions": {} }""");
		_Builds = new(file, new CustomCode(Path.Combine(_Home, "custom"), "1.0.0", static () => [], static (_, _) => { }));
		Directory.CreateDirectory(Path.Combine(_Home, "profiles"));
		_Store = new(new(Path.Combine(_Home, "profiles")), static () => null);
		_Connections = new(Path.Combine(_Home, "connections.json"));
		_Services = new() { Builds = _Builds, Connections = _Connections };
		Create("Uses default", State(""));
		Create("Uses second", State(""", "connection": "Second" """));
		Create("Uses none", "");
		_Session = Open(_Told);
		Ask("kinds.get", """, "profile": "uses default" """);
	}

	public void Dispose()
	{
		_Session.Dispose();
		_Builds.Dispose();
		Directory.Delete(_Home, recursive: true);
	}

	public static string State(string connection) =>
		$$""" "packages": [{ "id": "Demo.Game", "version": "1.0.0" }], "computed": { "gear": { "type": "game.state", "package": "Demo.Game", "name": "Gear down", "settings": { "field": "gear"{{connection}} } } } """;

	private void Create(string name, string parts) => _Store.Create(name, ProfileJson.Write(EditorProfiles.Change(name, parts)));

	private EditorSession Open(List<string> told)
	{
		var session = new EditorSession(_Store, "secret", _Control) { Services = _Services, Push = told.Add };
		session.Handle(EditorHello.Text);
		return session;
	}

	private sealed class Restarts : IProfileControl
	{
		public List<string> Of { get; } = [];

		public bool RestartIfRunning(string profileId)
		{
			Of.Add(profileId);
			return true;
		}

		public bool Test(string profileId, OutputTest? test) => false;

		public void Run(string profileId)
		{
		}

		public void Stop()
		{
		}
	}

	private JsonElement Ask(string type, string more = "")
	{
		using var document = JsonDocument.Parse(_Session.Handle($$"""{ "type": "{{type}}", "id": 5{{more}} }"""));
		return document.RootElement.Clone();
	}

	private static string? Code(JsonElement reply) => reply.TryGetProperty("code", out var code) ? code.GetString() : null;
	private const string Type = """, "of": "game.server", "package": "Demo.Game" """;
	private ImmutableArray<StoredConnection> All => _Connections.Read().Connections;
	private string Add(string name) => Ask("connections.add", $"""{Type}, "name": "{name}" """).GetProperty("connection").GetString()!;

	private string[] RestartsOf(Action change)
	{
		_Control.Of.Clear();
		change();
		return [.._Control.Of.Order(StringComparer.Ordinal)];
	}

	[Fact]
	public void ASecret_IsOnlySentWhenAskedFor()
	{
		Ask("connections.set", $"""{Type}, "setting": "passphrase", "secret": "open sesame" """);

		var stored = Assert.Single(All);
		var list = _Session.Handle("""{ "type": "connections.get", "id": 6 }""");
		Assert.DoesNotContain("sesame", list + string.Concat(_Told));
		Assert.Contains("\"passphrase\":true", list.Replace(" ", ""));
		Assert.Equal("open sesame", Ask("connections.show", $""", "connection": "{stored.Id}", "setting": "passphrase" """).GetProperty("text").GetString());
		if (OperatingSystem.IsWindows())
		{
			Assert.DoesNotContain("sesame", File.ReadAllText(Path.Combine(_Home, "connections.json")));
		}

		// Sent as a usual setting, it would stand readable in the file.
		Assert.Equal("request.invalid", Code(Ask("connections.set", $"""{Type}, "setting": "passphrase", "value": "open sesame" """)));

		Ask("connections.set", $"""{Type}, "setting": "passphrase", "secret": "" """);
		Assert.Null(Assert.Single(All).Secrets);
	}

	[Fact]
	public void AChange_IsToldToAll_AndRestartsOnlyWhoUsesIt()
	{
		var other = new List<string>();
		using var second = Open(other);

		Assert.Equal(["uses default"], RestartsOf(() => Ask("connections.set", $"""{Type}, "setting": "port", "value": 4001 """)));
		Assert.Contains(_Told, static text => text.Contains("connections.changed"));
		Assert.Contains(other, static text => text.Contains("connections.changed") && text.Contains("4001"));

		// The one that asks for it by name gets it as soon as it is there. The default stays the default.
		Assert.Equal(["uses second"], RestartsOf(() => Add("Second")));
		Assert.Equal([null, "Second"], All.Select(static connection => connection.Name));

		Assert.Empty(RestartsOf(() => Ask("connections.rename", $""", "connection": "{All[1].Id}", "name": "Other PC" """)));
		Assert.Equal(["Second"], All[1].FormerNames);
	}

	[Fact]
	public void ASecondOne_NeverBecomesTheDefaultByItself()
	{
		var id = Add("Second");

		Assert.Equal(id, All[1].Id);
		Assert.Equal("connection.name", Code(Ask("connections.add", $"""{Type}, "name": "second" """)));
		Assert.Equal("connection.name", Code(Ask("connections.rename", $""", "connection": "{id}", "name": " " """)));

		Assert.Equal(["uses default"], RestartsOf(() => Ask("connections.default", $""", "connection": "{id}", "before": "First" """)));
		Assert.Equal(["Second", "First"], All.Select(static connection => connection.Name));
	}

	[Fact]
	public void ANameThatAnotherOneHadBefore_IsRefused()
	{
		var id = Add("Second");
		Ask("connections.rename", $""", "connection": "{id}", "name": "Other PC" """);

		// Profiles that ask for "Second" would silently get another one.
		Assert.Equal("connection.name", Code(Ask("connections.add", $"""{Type}, "name": "Second" """)));
		// It can have it back itself.
		Assert.Null(Code(Ask("connections.rename", $""", "connection": "{id}", "name": "Second" """)));
		Assert.Equal(["Other PC"], All[1].FormerNames);
	}

	[Fact]
	public void WhatIsUsed_IsOnlyRemovedForSure()
	{
		var id = Add("Second");
		var unused = Add("Third");

		var refused = Ask("connections.remove", $""", "connection": "{id}" """);
		Assert.Equal(("connection.used", "Used by Uses second."), (Code(refused), refused.GetProperty("message").GetString()));
		Assert.Null(Code(Ask("connections.remove", $""", "connection": "{unused}" """)));
		Assert.Equal(["uses second"], RestartsOf(() => Ask("connections.remove", $""", "connection": "{id}", "force": true """)));
		Assert.Single(All);

		var problem = Assert.Single(ProfileValidator.Validate(LoadedProfile.FromDocument(ProfileJson.Parse(_Store.Read("uses second")!)) with { Connections = _Connections.Read() }, _Kinds), static problem => problem.Code == "connection.missing");
		Assert.Contains("'Second'", problem.Message);
	}

	private static readonly CustomKinds _Kinds = ReadKinds();

	private static CustomKinds ReadKinds()
	{
		using var document = JsonDocument.Parse($"[{Kinds}]");
		return CustomKinds.ReadSchemas(document.RootElement);
	}

	[Fact]
	public void AProfilesOwnOne_StartsWithWhatItUsed_AndGoesWithACopy()
	{
		Ask("connections.set", $"""{Type}, "setting": "passphrase", "secret": "one" """);

		Assert.Empty(RestartsOf(() => { }));
		Ask("connections.own", $"""{Type}, "profile": "uses default" """);
		Assert.Equal(("uses default", "one"), (All[1].Profile, SecretProtection.TryOpen(All[1].Secrets!["passphrase"])));

		// From now on, the others can have another one.
		Assert.Empty(RestartsOf(() => Ask("connections.set", $"""{Type}, "connection": "{All[0].Id}", "setting": "passphrase", "secret": "two" """)));
		Assert.Equal(["uses default"], RestartsOf(() => Ask("connections.set", $"""{Type}, "connection": "{All[1].Id}", "setting": "port", "value": 5 """)));

		var copy = Ask("profile.create", $$""", "name": "Copy", "copyOf": "uses default", "document": {{_Store.Read("uses default")}} """).GetProperty("profile").GetString();
		Assert.Equal((copy, 5), (All[2].Profile, All[2].Settings!["port"]!.GetValue<int>()));
		Assert.NotEqual(All[1].Id, All[2].Id);
	}

	[Theory]
	[InlineData("", "connection.value")]
	[InlineData("passphrase", null)]
	public void ANeededValueThatIsMissing_IsAProblemOfTheProfile(string secret, string? code)
	{
		if (secret.Length > 0)
		{
			Ask("connections.set", $"""{Type}, "setting": "{secret}", "secret": "x" """);
		}

		var problems = ProfileValidator.Validate(LoadedProfile.FromDocument(ProfileJson.Parse(_Store.Read("uses default")!)) with { Connections = _Connections.Read() }, _Kinds);
		Assert.Equal(code, problems.SingleOrDefault(static problem => problem.Code.StartsWith("connection", StringComparison.Ordinal))?.Code);
	}

	[Fact]
	public void AFileThatCantBeRead_IsNotOverwritten()
	{
		var file = Path.Combine(_Home, "connections.json");
		File.WriteAllText(file, "{ broken");

		Assert.NotNull(Code(Ask("connections.set", $"""{Type}, "setting": "port", "value": 1 """)));

		Assert.Equal("{ broken", File.ReadAllText(file));
	}

	[Fact]
	public void AScript_GetsTheConnectionWithoutItsSecret()
	{
		Ask("connections.set", $"""{Type}, "setting": "port", "value": 4001 """);
		Ask("connections.set", $"""{Type}, "setting": "passphrase", "secret": "open sesame" """);

		var profile = EditorProfiles.Change("Script", State(""), """{ "kind": "button", "id": "gear", "layer": "main", "source": { "kind": "computed", "source": "gear" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }""");
		var script = ProfileScript.Export(LoadedProfile.FromDocument(profile) with { Connections = _Connections.Read() }, _Kinds, "1.2.3").Text;

		Assert.Contains("Port = 4001", script);
		Assert.DoesNotContain("sesame", script);
		Assert.Contains("because it is secret", script);
	}
}
