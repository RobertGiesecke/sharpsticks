using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Importing a script that has types of its own. No script and no build is run: both are made up.</summary>
public sealed class ScriptCodeTests : IDisposable
{
	private const string Own = "my.smooth";
	private const string Package = "Mine.Extensions";

	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly BlockingCollection<JsonObject> _Events = [];
	private readonly Importer _Importer = new();
	private readonly SimulatedBuilds _Builds;
	private readonly ProfileStore _Store;
	private readonly EditorSession _Session;
	private string _Text;

	public ScriptCodeTests()
	{
		var kinds = Path.Combine(_Home, "kinds.json");
		File.WriteAllText(kinds, """{ "state": "ok", "errors": [], "packagesToAgree": [], "kinds": [], "extensions": {} }""");
		_Builds = new(kinds, new CustomCode(Path.Combine(_Home, "custom"), "1.0.0", static () => [], static (_, _) => { }));
		_Store = new(new(Path.Combine(_Home, "profiles")), static () => null);
		_Session = new(_Store, "secret")
		{
			Services = new() { Custom = _Builds.Code, Builds = _Builds, Scripts = _Importer },
			Push = text => _Events.Add(JsonNode.Parse(text)!.AsObject()),
		};
		_Session.Handle("""{ "type": "hello", "id": 1, "protocol": 1, "token": "secret" }""");
		_Text = Run();
	}

	public void Dispose()
	{
		_Session.Dispose();
		_Builds.Dispose();
		Directory.Delete(_Home, recursive: true);
	}

	private sealed class Importer : IScriptImporter
	{
		public string Script { get; set; } = $"Run();\n[DeriveConfig(\"{Own}\")]\nrecord Smooth;\n";

		public Task<string> ExportAsync(string path, string? update, Action<string, string?> progress, CancellationToken cancellation) =>
			Task.FromResult(Json(AxisRoute(extra: $$""", "modifier": { "kind": "custom", "type": "{{Own}}", "values": {} }""")
			                     + ", " + AxisRoute("other", source: "y", target: "y", extra: """, "modifier": { "kind": "custom", "type": "else.type", "values": {} }""")).Replace("\"name\": \"Test profile\",", "\"name\": \"Test profile\", \"origin\": { \"script\": \"my.cs\" },"));

		public string? ReadScript(string path) => Script;
	}

	/// <summary>What the script gives.</summary>
	private string Run()
	{
		Ask("script.import", ("path", @"C:\my.cs"));
		while (_Events.TryTake(out var message, TimeSpan.FromSeconds(20)))
		{
			if (message["type"]!.GetValue<string>() == "script.exported")
			{
				return message["text"]!.GetValue<string>();
			}
		}

		throw new InvalidOperationException("The script gave nothing.");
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

	private JsonObject Import(params (string Name, JsonNode? Value)[] more) => Ask("profile.import", [("file", "my.cs"), ("text", _Text), ..more]);

	private static JsonObject Choice(string scope = "profile", bool copy = false) => new() { ["package"] = Package, ["scope"] = scope, ["copy"] = copy };

	private ProfileDocument Stored(JsonObject reply) => ProfileJson.Parse(_Store.Read(reply["profile"]!.GetValue<string>())!);

	private static IEnumerable<string?> PackagesOfTypes(ProfileDocument document) =>
		[..document.Routes!.Value.Select(static route => ((CustomModifierDto)((AxisRouteDto)route).Modifier!).Package)];

	[Fact]
	public void TheUserIsAsked_BeforeAnythingIsStored()
	{
		var question = Import()["classes"]!;
		Assert.Equal([Own], question["types"]!.AsArray().Select(static type => type!.GetValue<string>()));
		Assert.Equal("TestProfile.Extensions", question["suggested"]!.GetValue<string>());
		Assert.Empty(_Store.List());
		Assert.Empty(_Builds.Code.Solutions());
	}

	[Fact]
	public void Packed_TheTypesNameTheirExtension()
	{
		var document = Stored(Import(("code", Choice())));
		Assert.Equal([Package, null], PackagesOfTypes(document));
		var package = Assert.Single(document.Packages!.Value);
		Assert.Equal((Package, true), (package.Id, package.Follow));
		Assert.False(Assert.Single(_Builds.Code.Solutions()).Script!.IsCopy);
	}

	[Fact]
	public void ForAllProfiles_TheProfileHasNoEntryOfItsOwn()
	{
		var document = Stored(Import(("code", Choice("global", copy: true))));
		Assert.Equal([Package, null], PackagesOfTypes(document));
		Assert.Null(document.Packages);
		Assert.Equal(Package, Assert.Single(((IExtensionPackages)_Builds).Global).Id);
		Assert.True(Assert.Single(_Builds.Code.Solutions()).Script!.IsCopy);
	}

	[Fact]
	public void WithoutThem_TheTypesStayUnknown()
	{
		Assert.Equal([null, null], PackagesOfTypes(Stored(Import(("code", null)))));
		Assert.Empty(_Builds.Code.Solutions());
	}

	[Fact]
	public void AnUpdate_UsesTheSameExtension_WithoutAQuestion()
	{
		var first = Import(("code", Choice()));
		var profile = first["profile"]!.GetValue<string>();
		_Text = Run();
		Assert.Equal(profile, Import()["existing"]!["profile"]!.GetValue<string>());
		Assert.True(Import(("update", profile))["unchanged"]!.GetValue<bool>());
		Assert.Single(_Builds.Code.Solutions());
	}

	[Fact]
	public void AnExportedFile_IsNotAskedAbout()
	{
		// The same script, but not what it gave just now.
		_Text = _Text.Replace("Test profile", "Another");
		Assert.NotNull(Import()["profile"]);
	}

	[Fact]
	public void AScriptWithoutTypes_IsNotAskedAbout()
	{
		_Importer.Script = "Run();\n";
		_Text = Run();
		Assert.NotNull(Import()["profile"]);
	}
}
