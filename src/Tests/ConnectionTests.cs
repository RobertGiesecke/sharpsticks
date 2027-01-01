using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Connections that inputs and outputs of extensions share.</summary>
public sealed class ConnectionTests : IDisposable
{
	private readonly FakeDeviceManager _Fakes = new();
	private readonly FakeOutputDevice _Output;
	private readonly string _Address = Guid.NewGuid().ToString();

	public ConnectionTests()
	{
		_Fakes.AddInputDevice("Stick", deviceId: 0).AddAxis(Axis.X).AddButtons(8).Build();
		_Output = _Fakes.AddOutputDevice().AddAxis(Axis.X).AddButtons(16).Build();
	}

	public void Dispose() => _Fakes.Dispose();

	private FakeServer.Server Server => new() { Address = _Address };
	private string[] Log => FakeServer.Log(_Address);

	private IOutputRuntimeContext<FakeJoystickDevice, FakeOutputDevice> Build(IButtonSource[] sources, OutputRules[]? outputs = null, bool isPreview = false) =>
		Runtime<FakeJoystickDevice, FakeOutputDevice>.Build(new()
		{
			Name = "test", ConnectedDevices = _Fakes.InputDevices, OutputDeviceFactory = _Fakes.OutputDeviceFactory, TimeSource = _Fakes.TimeSource,
			Routes = [..sources.Select((source, index) => source.RouteTo(_Output.BindButton(index + 1)))], Outputs = [..outputs ?? []],
			OpensOutsideSources = !isPreview, OpensExtensionOutputs = !isPreview, DeviceOwnership = DeviceOwnership.Caller,
		});

	// ---- In the runtime ---------------------------------------------------------------------------

	[Fact]
	public void EqualSettings_ShareOneClient_UntilAllHaveEnded()
	{
		var gear = new FakeServer.Button { Connection = Server };
		using (Build([gear, new FakeServer.Button { Connection = Server, Field = "other" }], [new FakeServer.Light { Connection = Server }.ShowWhile(gear, 0.5)]))
		{
			Assert.Equal(["open 80"], Log);
		}

		// The light is closed while the client is still there.
		Assert.Equal(["open 80", "close light", "close 80"], Log.Where(static entry => entry != "release"));
	}

	[Fact]
	public void OtherSettings_GetAnotherClient()
	{
		using var runtime = Build([new FakeServer.Button { Connection = Server }, new FakeServer.Button { Connection = Server with { Port = 81 } }]);
		Assert.Equal(["open 80", "open 81"], Log);
	}

	/// <summary>The next state is built before the old one ends, so nothing is connected anew.</summary>
	[Fact]
	public void TheNextRuntime_KeepsTheClient()
	{
		var first = Build([new FakeServer.Button { Connection = Server }]);
		using (Build([new FakeServer.Button { Connection = Server, Field = "other" }]))
		{
			first.Dispose();
			Assert.Equal(["open 80"], Log);
		}

		Assert.Equal(["open 80", "close 80"], Log);
		using (Build([new FakeServer.Button { Connection = Server }]))
		{
			Assert.Equal(["open 80", "close 80", "open 80"], Log);
		}
	}

	/// <summary>What is shown ends at once. The rest can be closed on another thread, and a new one waits for it.</summary>
	[Fact]
	public async Task WhatTakesLongToClose_IsLeftForLater()
	{
		var close = new TaskCompletionSource();
		FakeServer.HoldClose(_Address, close.Task);
		var gear = new FakeServer.Button { Connection = Server };
		var first = Build([gear], [new FakeServer.Light { Connection = Server }.ShowWhile(gear, 0.5)]);
		first.ProcessFrame();
		Assert.Equal(["open 80", "show 0.5"], Log);
		var rest = first.DisposeAllButExtensions();
		Assert.Equal(["open 80", "show 0.5", "release"], Log);

		var closing = Task.Run(rest.Dispose, TestContext.Current.CancellationToken);
		Assert.True(SpinWait.SpinUntil(() => Log.Contains("close light"), TimeSpan.FromSeconds(10)));
		var next = Task.Run(() => Build([gear]), TestContext.Current.CancellationToken);
		Assert.NotSame(next, await Task.WhenAny(next, Task.Delay(50, TestContext.Current.CancellationToken)));
		close.SetResult();
		await closing;
		(await next).Dispose();
		Assert.Equal(["open 80", "show 0.5", "release", "close light", "close 80", "open 80", "close 80"], Log);
	}

	[Fact]
	public void APreview_OpensNothing()
	{
		using var runtime = Build([new FakeServer.Button { Connection = Server }], [new FakeServer.Light { Connection = Server }.ShowWhile(Layer.Main, 1)], isPreview: true);
		Assert.Empty(Log);
	}

	[Fact]
	public void WhatCantBeBuilt_ClosesTheClient()
	{
		Assert.Throws<InvalidOperationException>(() => Build([new FakeServer.Button { Connection = Server }, new FakeServer.Button { Connection = Server with { Port = -1 } }]));
		Assert.Equal(["open 80", "close 80"], Log);
	}

	[Fact]
	public void ManyAtOnce_NeverHaveTwoClients()
	{
		Parallel.For(0, 200, new ParallelOptions { CancellationToken = TestContext.Current.CancellationToken }, _ =>
		{
			using var runtime = Build([new FakeServer.Button { Connection = Server }]);
		});
		var log = Log;
		Assert.NotEmpty(log);
		Assert.All(log.Select(static (entry, index) => (entry, index)), static step => Assert.Equal(step.index % 2 == 0 ? "open 80" : "close 80", step.entry));
	}

	// ---- After a crash ------------------------------------------------------------------------------

	/// <summary>Two outputs that share one: it is opened once, and closed after both.</summary>
	[Fact]
	public void TheReleaseAfterACrash_OpensTheConnectionOfAnOutput()
	{
		const string output = """{ "id": "ID", "type": "test.serverLight", "values": {}, "rules": [ { "id": "ID-w", "when": { "kind": "input", "source": { "kind": "button", "device": "stick", "button": 1 } }, "value": 1 } ] }""";
		var profile = Load(Json("").Replace("\"routes\":", $"\"valueOutputs\": [ {output.Replace("ID", "one")}, {output.Replace("ID", "two")} ], \"routes\":"));
		var failures = new List<Exception>();
		ExtensionOutputRelease.Run(profile with { Document = ExtensionOutputRelease.NeededFor(profile)!, Connections = new() { Connections = [Stored("a")] } }, CustomTypes.All, null, failures.Add);
		Assert.Empty(failures);
		Assert.Equal(["open 80", "release", "close light", "release", "close light", "close 80"], FakeServer.Log(_Address));
	}

	[Fact]
	public void TheReleaseAfterACrash_LetsGoOfAButtonWithAConnection()
	{
		var profile = Load(Json("""{ "kind": "button", "id": "r", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 1 }, "target": { "kind": "custom", "type": "test.serverShift", "values": {} } }"""));
		var failures = new List<Exception>();
		ExtensionOutputRelease.Run(profile with { Document = ExtensionOutputRelease.NeededFor(profile)!, Connections = new() { Connections = [Stored("a")] } }, CustomTypes.All, null, failures.Add);
		Assert.Empty(failures);
		Assert.Equal(["open 80", "let go", "close shift", "close 80"], FakeServer.Log(_Address));
	}

	// ---- In a profile -----------------------------------------------------------------------------

	private StoredConnection Stored(string id, string? name = null, int port = 80, string? profile = null) => new()
	{
		Id = id, Type = "test.server", Name = name, Profile = profile, Settings = new() { ["address"] = _Address, ["port"] = port },
	};

	private static LoadedProfile Profile(string settings, params StoredConnection[] connections)
	{
		var json = Json(ButtonRoute.Replace("""{ "kind": "button", "device": "stick", "button": 1 }""", """{ "kind": "computed", "source": "gear" }"""))
			.Replace("\"curves\": {", $$"""
				"computed": { "gear": { "type": "test.serverButton", "settings": {{{settings}}} } }, "curves": {
				""");
		return Load(json) with { Connections = new() { Connections = [..connections] } };
	}

	private static FakeServer.Server Used(LoadedProfile profile) =>
		((FakeServer.Button)ProfileCompiler.Compile(profile, new Dictionary<string, int> { ["stick"] = 0 }, CustomTypes.All).ComputedSources.Single().Source).Connection;

	[Fact]
	public void WithoutAName_ItIsTheFirstOne()
	{
		Assert.Equal(80, Used(Profile("", Stored("a", port: 80), Stored("b", "Second", 81))).Port);
		Assert.Equal(81, Used(Profile("\"connection\": \"second\"", Stored("a", port: 80), Stored("b", "Second", 81))).Port);
		Assert.Equal(new(), Used(Profile("")));
	}

	[Fact]
	public void AFormerName_StillFindsIt_ButNotBeforeTheOneThatHasItNow()
	{
		var renamed = Stored("b", "New", 81) with { FormerNames = ["Old"] };
		Assert.Equal(81, Used(Profile("\"connection\": \"Old\"", Stored("a"), renamed)).Port);
		Assert.Equal(82, Used(Profile("\"connection\": \"Old\"", Stored("a"), renamed, Stored("c", "Old", 82))).Port);
	}

	[Fact]
	public void TheOwnOneOfAProfile_CountsOnlyThere()
	{
		var profile = Profile("", Stored("a"), Stored("b", port: 81));
		Assert.Equal(80, Used(profile).Port);
		Assert.Equal(82, Used(profile with { Connections = new() { Connections = [Stored("a"), Stored("c", port: 82, profile: profile.Document.Id)] } }).Port);
		Assert.Equal(80, Used(profile with { Connections = new() { Connections = [Stored("c", port: 82, profile: "somebody-else"), Stored("a")] } }).Port);
	}

	[Fact]
	public void AnUnknownName_IsAnError()
	{
		var problem = Assert.Single(ProfileValidator.Validate(Profile("\"connection\": \"Third\"", Stored("a")), CustomTypes.All));
		Assert.Equal(("connection.missing", "computed.gear.settings.connection", "There is no connection 'Third' on this PC."), (problem.Code, problem.Path, problem.Message));
	}

	[Fact]
	public void ARequiredConnection_DoesntHaveToBeStored() => Assert.Empty(ProfileValidator.Validate(Profile(""), CustomTypes.All));

	/// <summary>It is in the file, but nobody can read it there.</summary>
	[Fact]
	public void ASecret_ReachesTheCode_AndIsntReadableInTheFile()
	{
		var protectedText = SecretProtection.Protect("my own words");
		var json = ConnectionFile.ToJson(new() { Connections = [Stored("a") with { Secrets = System.Collections.Immutable.ImmutableSortedDictionary<string, string>.Empty.Add("passphrase", protectedText) }] });
		if (OperatingSystem.IsWindows())
		{
			Assert.DoesNotContain(Convert.ToBase64String("my own words"u8), json, StringComparison.Ordinal);
		}

		Assert.DoesNotContain("my own words", json, StringComparison.Ordinal);
		Assert.Equal("my own words", Used(Profile("") with { Connections = ConnectionFile.Parse(json) }).Passphrase);
		Assert.Null(SecretProtection.TryOpen("windows:AAAA"));
		Assert.Null(SecretProtection.TryOpen("something else"));
	}

	[Fact]
	public void ASettingThatDoesntFit_IsNamedWithoutItsValue()
	{
		var wrong = Stored("a") with { Settings = new() { ["port"] = "my own words" } };
		var problem = Assert.Throws<ProfileException>(() => Used(Profile("", wrong)));
		Assert.Contains("'Test server' refuses its setting 'port'", problem.Reason, StringComparison.Ordinal);
		Assert.DoesNotContain("my own words", problem.ToString(), StringComparison.Ordinal);
	}

	[Fact]
	public void TheDescription_SaysWhatIsSecret_AndWhichConnectionASettingTakes()
	{
		using var stream = new MemoryStream();
		using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
		{
			CustomTypes.All.WriteSchemas(writer);
		}

		using var json = System.Text.Json.JsonDocument.Parse(stream.ToArray());
		var kinds = CustomKinds.ReadSchemas(json.RootElement);
		var server = kinds.Find("test.server")!.Schema;
		Assert.Equal((CustomCategories.Connection, true, false), (server.Category, server.Find("passphrase")!.Secret, server.Find("port")!.Secret));
		var setting = kinds.Find("test.serverLight")!.Schema.Find("connection")!;
		Assert.Equal((CustomValueKinds.Connection, "test.server"), (setting.Value, setting.Connection));
	}
}
