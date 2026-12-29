using System.Collections.Concurrent;
using System.IO.Pipes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>
/// The programs with the user's code. dotnet is replaced here, and the program that answers is a thread of
/// the test with the test's own custom types. <see cref="RealHostTests"/> has the real ones.
/// </summary>
public sealed partial class CustomBuildTests : IDisposable
{
	private const string Version = "1.2.3-test";
	private static readonly TimeSpan _Patience = Patience.Limit;

	private readonly string _Home = Path.Combine(Path.GetTempPath(), $"sharpsticks-builds-{Guid.NewGuid():N}");
	private readonly FakeSdk _Sdk = new();
	private readonly BlockingCollection<CustomBuildReport> _Reports = [];
	private readonly CustomCode _Custom;
	private readonly CustomBuilds _Builds;
	private Func<IRunnerProcess> _StartProxy = static () => new InProcessProxy(static () => CustomTypes.All);
	private int _Proxies;

	public CustomBuildTests()
	{
		_Custom = new(CustomRoot, Version, static () => [], static (_, _) => { });
		_Builds = NewBuilds();
		_Builds.Changed += _Reports.Add;
	}

	private string CustomRoot => Path.Combine(_Home, "custom");
	private string Cache => Path.Combine(_Home, "cache");
	private string PackageFolder => Path.Combine(_Home, "packages");
	private string DebugFolder => Path.Combine(PackageFolder, "dev");
	private string ProfileFolder => Path.Combine(_Home, "profiles");
	private PackageFiles Files => new(PackageFolder, Path.Combine(_Home, "nuget"));

	private CustomBuilds NewBuilds(ICustomCode? custom = null) => new(new(Version, PackageFolder, DebugFolder), Cache, CustomRoot, Files, custom ?? _Custom, _Sdk, _ =>
	{
		_Proxies++;
		return _StartProxy();
	}, ProfileFolder) { HasNativeTools = _ => Task.FromResult(_HasNativeTools), Say = _Said.Enqueue };
	private readonly System.Collections.Concurrent.ConcurrentQueue<string> _Said = new();

	private const string GlobalId = "Globals.Extensions";

	/// <summary>Creates code that every profile gets.</summary>
	/// <returns>Its folder.</returns>
	private string CreateGlobal()
	{
		var solution = _Custom.Create(GlobalId);
		_Builds.ChangeGlobal(static all => all.Add(new() { Id = GlobalId, Version = PackageDto.NothingBuilt, Follow = true }));
		return solution.Folder;
	}

	public void Dispose()
	{
		_Builds.Dispose();
		// A build that nobody waited for can still be writing.
		for (var tries = 50; Directory.Exists(_Home); tries--)
		{
			try
			{
				Directory.Delete(_Home, recursive: true);
			}
			catch (Exception exception) when (tries > 0 && exception is IOException or UnauthorizedAccessException)
			{
				Thread.Sleep(50);
			}
		}
	}

	private static string CustomRoute(string type = "globals.steps", string values = """ "count": 2 """) =>
		AxisRoute(extra: $$""", "modifier": { "kind": "custom", "type": "{{type}}", "values": { {{values}} } }""");

	private static readonly LoadedProfile _Profile = Load(Json(CustomRoute()));

	private static LoadedProfile WithPackage(string version = "1.0.0") => Load(Json(AxisRoute()).Replace("\"name\": \"Test profile\",",
		$$"""
		"packages": [ { "id": "Contoso.Smooth", "version": "{{version}}" } ],
		"""));

	/// <summary>Waits for a report about this state. How many come before it depends on how fast this PC is.</summary>
	private CustomBuildReport NextReport(Func<CustomBuildState, bool> isIt)
	{
		while (_Reports.TryTake(out var report, _Patience))
		{
			if (isIt(report.State))
			{
				return report;
			}
		}

		throw new TimeoutException("There was no such report.");
	}

	private static async Task<ProfileException> Fails(Task task) => await Assert.ThrowsAsync<ProfileException>(() => task.WaitAsync(_Patience));

	// ---- The project ------------------------------------------------------------------------------

	[Fact]
	public void TheProject_RefersOnlyToExactVersions()
	{
		var files = new HostProject(Version, PackageFolder, DebugFolder).Files([new() { Id = "Contoso.Smooth", Version = "1.0.0" }])
			.ToDictionary(static file => file.Name, static file => file.Text);

		var project = System.Xml.Linq.XDocument.Parse(files[HostProject.ProjectFile]);
		Assert.Equal(
			[$"SharpSticks.PlatformDefaults [{Version}]", $"SharpSticks.Profiles [{Version}]", $"SharpSticks.Generators [{Version}]", "Contoso.Smooth [1.0.0]"],
			project.Descendants("PackageReference").Select(static item => $"{item.Attribute("Include")!.Value} {item.Attribute("Version")!.Value}"));
		Assert.Empty(project.Descendants("ProjectReference"));
		Assert.Equal([PackageFolder, DebugFolder, "https://api.nuget.org/v3/index.json"],
			System.Xml.Linq.XDocument.Parse(files["NuGet.Config"]).Descendants("add").Select(static source => source.Attribute("value")!.Value));
		Assert.Contains("class HostMain", files["HostMain.cs"]);
		Assert.Contains("class RunnerLoop", files["RunnerLoop.cs"]);
	}

	[Fact]
	public void TypesOfAPackage_AreNamedAfterIt()
	{
		var assembly = typeof(CustomBuildTests).Assembly.GetName().Name;
		// As it comes when a project passes on what it references.
		var chained = CustomKinds.Create([], [CustomTypes.All]);

		var own = HostMain.InPackages(chained, [$"{assembly}||", "Other|Contoso.Smooth|1.0.0"]);
		Assert.NotNull(own.Find("globals.steps"));

		var packaged = HostMain.InPackages(chained, [$"{assembly}|Contoso.Smooth|1.0.0"]);
		Assert.Null(packaged.Find("globals.steps"));
		Assert.Equal("1.0.0", packaged.Find("globals.steps", "contoso.smooth")!.PackageVersion);
		Assert.Equal(CustomTypes.All.Count, packaged.Count);
	}

	[Fact]
	public void Errors_HaveTheirPlace()
	{
		var root = Path.GetFullPath(CustomRoot);
		var file = Path.Combine(root, "globals", "Extensions", "MouseAssist.cs");
		var project = Path.Combine(root, "globals", "Extensions", "Extensions.csproj");

		Assert.Equal(
			[
				new() { File = "globals/Extensions/MouseAssist.cs", Line = 12, Column = 9, Code = "CS0103", Message = "The name 'x' [sic] does not exist" },
				new() { File = "globals/Extensions/Extensions.csproj", Code = "NU1101", Message = "Unable to find package Nope." },
				new() { Code = "MSB1009", Message = "Project file does not exist." },
			],
			HostBuilder.ReadErrors(
			[
				$"{file}(12,9): error CS0103: The name 'x' [sic] does not exist [{project}]",
				$"{file}(12,9): error CS0103: The name 'x' [sic] does not exist [{project}]",
				$"{file}(3,1): warning CS0168: Never used [{project}]",
				$"{project} : error NU1101: Unable to find package Nope. [{Path.Combine(_Home, "host.csproj")}]",
				"MSBUILD : error MSB1009: Project file does not exist.",
			], root));
		Assert.Contains("something odd", Assert.Single(HostBuilder.ReadErrors(["something odd"], root)).Message);
	}

	// ---- When it builds ---------------------------------------------------------------------------

	[Fact]
	public async Task AProfileWithoutCustomCode_NeverBuilds()
	{
		CreateGlobal();
		var plain = Load(Json(AxisRoute()));

		Assert.Same(ProfileHost.Own, await ((IProfileHosts)_Builds).GetAsync(plain));
		Assert.Same(ProfileHost.Own, ((IProfileHosts)_Builds).TryGet(plain));

		var control = new Control();
		using var session = Session(control: control);
		Ask(session, """{ "type": "profile.get", "id": 2, "profile": "test" }""");
		var applied = Ask(session, Apply(Json(AxisRoute())));
		Assert.Equal("reply", applied.GetProperty("type").GetString());
		Assert.False(applied.TryGetProperty("custom", out _));
		Assert.Equal(1, control.Restarts);
		Assert.Equal(0, _Sdk.Builds);
		Assert.False(Directory.Exists(Cache));
	}

	[Fact]
	public async Task UnchangedCode_IsBuiltOnce()
	{
		var folder = CreateGlobal();

		var state = await _Builds.BuildAsync(_Profile, CancellationToken.None).WaitAsync(_Patience);

		Assert.Equal(CustomBuildStatus.Ok, state.Status);
		Assert.NotNull(state.Kinds.Find("globals.steps"));
		Assert.Equal("test", NextReport(static state => state.Status == CustomBuildStatus.Ok).ProfileId);
		// The code, its package, and the program with it.
		Assert.Equal(["build", "pack", "build"], _Sdk.Commands.Select(static command => command.Arguments[0]));
		Assert.All(_Sdk.Commands, static command => Assert.Contains("-nodeReuse:false", command.Arguments));

		// Another start of the app. Neither a build nor a program is needed to know the types.
		var proxies = _Proxies;
		using var again = NewBuilds();
		Assert.Equal(CustomBuildStatus.Ok, again.Get(_Profile).Status);
		var host = await ((IProfileHosts)again).GetAsync(_Profile);
		Assert.True(File.Exists(host.Program!.Library));
		Assert.NotNull(host.Kinds.Find("globals.steps"));
		Assert.Equal((1, proxies), (_Sdk.Builds, _Proxies));

		// The user's tests and notes don't go into the program.
		File.AppendAllText(Path.Combine(folder, "Tests", "ChordTests.cs"), "// changed");
		File.AppendAllText(Path.Combine(folder, "README.md"), "changed");
		Directory.CreateDirectory(Path.Combine(folder, "Extensions", "obj"));
		File.WriteAllText(Path.Combine(folder, "Extensions", "obj", "x.cs"), "changed");
		Assert.Equal(CustomBuildStatus.Ok, _Builds.Get(_Profile).Status);

		File.AppendAllText(Path.Combine(folder, "Extensions", "Chord.cs"), "// changed");
		var changed = _Builds.Get(_Profile);
		Assert.Equal((CustomBuildStatus.Ok, CustomBuildStatus.Building), (changed.Status, changed.Newer));
		Assert.Null((await _Builds.ReloadAsync(_Profile, CancellationToken.None).WaitAsync(_Patience)).Newer);
		Assert.Equal(2, _Sdk.Builds);
	}

	[Fact]
	public async Task OtherCode_IsUsedOnlyAfterAReload()
	{
		var file = Path.Combine(CreateGlobal(), "Extensions", "Chord.cs");
		var first = await _Builds.BuildAsync(_Profile, CancellationToken.None).WaitAsync(_Patience);
		var host = await ((IProfileHosts)_Builds).GetAsync(_Profile);
		Assert.False(first.IsStale);
		Assert.Equal(first.Loaded!.Id, first.Built!.Id);

		File.AppendAllText(file, "// changed");
		_Builds.Get(_Profile);
		var stale = NextReport(static state => state.IsStale).State;
		Assert.Equal(first.Loaded, stale.Loaded);
		Assert.NotEqual(stale.Loaded!.Id, stale.Built!.Id);
		// Apply and Start use what the editor shows.
		Assert.Equal(host.Program, (await ((IProfileHosts)_Builds).GetAsync(_Profile)).Program);

		var reloaded = await _Builds.ReloadAsync(_Profile, CancellationToken.None).WaitAsync(_Patience);
		Assert.Equal(stale.Built.Id, reloaded.Loaded!.Id);
		Assert.Equal(1, _Builds.Get(_Profile).Loaded!.Packages.Length);
		Assert.Equal("1.0.0-debug.2", _Builds.Get(_Profile).Loaded!.Packages[0].Version);
		Assert.NotEqual(host.Program, (await ((IProfileHosts)_Builds).GetAsync(_Profile)).Program);

		_Sdk.Error = $"{file}(3,4): error CS1002: ; expected [x.csproj]";
		File.AppendAllText(file, "broken");
		Assert.Equal(CustomBuildReport.FailedCode, (await Fails(_Builds.ReloadAsync(_Profile, CancellationToken.None))).Problems[0].Code);
		var failed = _Builds.Get(_Profile);
		Assert.Equal((CustomBuildStatus.Ok, CustomBuildStatus.Failed), (failed.Status, failed.Newer));
		Assert.Equal(reloaded.Loaded, failed.Loaded);
		Assert.Empty(await _Builds.ValidateAsync(_Profile, CancellationToken.None).WaitAsync(_Patience));
	}

	[Fact]
	public async Task AFileSavedDuringABuild_IsBuiltToo()
	{
		var file = Path.Combine(CreateGlobal(), "Extensions", "Chord.cs");
		_Sdk.OnBuild = () =>
		{
			if (_Sdk.Builds == 1)
			{
				File.AppendAllText(file, "// changed");
			}
		};

		await _Builds.BuildAsync(_Profile, CancellationToken.None).WaitAsync(_Patience);

		Assert.Equal(2, _Sdk.Builds);
		Assert.Equal(CustomBuildStatus.Ok, _Builds.Get(_Profile).Status);
		Assert.Equal(2, _Sdk.Builds);
	}

	[Fact]
	public async Task SavingAFile_BuildsAgainWhileAPageShowsIt()
	{
		var file = Path.Combine(CreateGlobal(), "Extensions", "Chord.cs");
		await _Builds.BuildAsync(_Profile, CancellationToken.None).WaitAsync(_Patience);
		_Builds.Follow(this, _Profile);
		_Sdk.Error = $"{file}(3,4): error CS1002: ; expected [x.csproj]";

		File.AppendAllText(file, "broken");

		var failed = NextReport(static state => state.Newer == CustomBuildStatus.Failed);
		Assert.Equal("test", failed.ProfileId);
		Assert.Equal(CustomBuildStatus.Ok, failed.State.Status);
		Assert.Equal(("globals.extensions/Extensions/Chord.cs", 3), (failed.State.Errors[0].File, failed.State.Errors[0].Line));
		// The forms of the page go on with what they know.
		Assert.NotNull(failed.State.Kinds.Find("globals.steps"));

		_Builds.Unfollow(this);
		var builds = _Sdk.Builds;
		File.AppendAllText(file, "again");
		// Nothing says that nothing happens. If this is too short on a busy PC, the test only misses a mistake.
		await Task.Delay(1000, TestContext.Current.CancellationToken);
		Assert.Equal(builds, _Sdk.Builds);
	}

	/// <summary>Everything as it is, but <see cref="ICustomCode.KeepVersions"/> can be held.</summary>
	private class HeldCode : System.Reflection.DispatchProxy
	{
		public ICustomCode Code { get; set; } = null!;
		public Action<string>? OnKeepVersions { get; set; }

		protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? arguments)
		{
			if (method!.Name == nameof(ICustomCode.KeepVersions))
			{
				OnKeepVersions?.Invoke((string)arguments![0]!);
			}

			return method.Invoke(Code, arguments);
		}
	}

	[Fact]
	public async Task ABuildThatFailsWhileTheRestIsLookedAt_IsNotTriedAgainAtOnce()
	{
		var code = System.Reflection.DispatchProxy.Create<ICustomCode, HeldCode>();
		var held = (HeldCode)(object)code;
		held.Code = _Custom;
		using var builds = NewBuilds(code);
		var folder = CreateGlobal();
		await builds.BuildAsync(_Profile, CancellationToken.None).WaitAsync(_Patience);
		Assert.Equal(1, _Sdk.Builds);

		// Looked at before the other one, by its name.
		const string first = "First.Extensions";
		_Custom.Create(first);
		builds.ChangeGlobal(static all => all.Add(new() { Id = first, Version = PackageDto.NothingBuilt, Follow = true }));
		_Sdk.Error = "x.csproj : error NU1301: Unable to load the service index";
		held.OnKeepVersions = other =>
		{
			if (other == folder)
			{
				Assert.True(SpinWait.SpinUntil(() => ((ICustomBuilds)builds).Packages.Source(first)!.Status == CustomBuildStatus.Failed, _Patience));
			}
		};

		await Fails(builds.BuildAsync(_Profile, CancellationToken.None));
		Assert.Equal(2, _Sdk.Builds);

		await Fails(builds.BuildAsync(_Profile, CancellationToken.None));
		Assert.Equal(3, _Sdk.Builds);
	}

	[Fact]
	public async Task OnlyFailuresThatCanGoAway_AreTriedAgain()
	{
		CreateGlobal();
		_Sdk.Error = "x.csproj : error NU1301: Unable to load the service index";
		await Fails(_Builds.BuildAsync(_Profile, CancellationToken.None));
		Assert.Equal(CustomBuildStatus.Failed, _Builds.Get(_Profile).Status);
		Assert.Equal(1, _Sdk.Builds);

		_Sdk.Error = "x.cs(1,1): error CS1002: ; expected";
		await Fails(_Builds.BuildAsync(_Profile, CancellationToken.None));
		await Fails(_Builds.BuildAsync(_Profile, CancellationToken.None));
		Assert.Equal(2, _Sdk.Builds);
	}

	[Fact]
	public async Task APackage_IsNotBuiltBeforeTheUserAgrees()
	{
		var exception = await Fails(_Builds.BuildAsync(WithPackage(), CancellationToken.None));
		Assert.Contains("Contoso.Smooth 1.0.0", exception.Message);
		Assert.Equal("Contoso.Smooth", Assert.Single(_Builds.Get(WithPackage()).PackagesToAgree).Id);
		Assert.Empty(_Sdk.Commands);

		_Builds.Agree([new() { Id = "contoso.smooth", Version = "1.0.0" }]);
		Assert.Equal(CustomBuildStatus.Ok, (await _Builds.BuildAsync(WithPackage(), CancellationToken.None).WaitAsync(_Patience)).Status);

		// Another version is other code.
		await Fails(_Builds.BuildAsync(WithPackage("1.0.1"), CancellationToken.None));
		Assert.Single(_Sdk.Commands);
		Assert.Throws<ProfileException>(() => _Builds.Agree([new() { Id = "a\nb", Version = "1.0.0" }]));
	}

	[Fact]
	public async Task APackageThatNothingUses_DoesNotStopAnApply()
	{
		const string packages = """ "packages": [ { "id": "Contoso.Smooth", "version": "1.0.0" } ],""";
		var control = new Control();
		using var session = Session(control: control);

		var applied = Ask(session, Apply(Json(AxisRoute()).Replace("\"name\": \"Test profile\",", packages)));
		Assert.Equal("reply", applied.GetProperty("type").GetString());
		Assert.Equal(1, control.Restarts);
		Assert.Same(ProfileHost.Own, await ((IProfileHosts)_Builds).GetAsync(WithPackage()));

		// The page still asks for the user's consent, because its types can't be offered without.
		var kinds = Ask(session, """{ "type": "kinds.get", "id": 3, "profile": "test" }""");
		Assert.Equal("Contoso.Smooth", Assert.Single(kinds.GetProperty("packagesToAgree").EnumerateArray()).GetProperty("id").GetString());

		// As soon as its code would run, there is no way around that.
		var route = AxisRoute(extra: """, "modifier": { "kind": "custom", "type": "smooth", "package": "Contoso.Smooth", "values": {} }""");
		var refused = Ask(session, Apply(Json(route).Replace("\"name\": \"Test profile\",", packages), 2));
		Assert.Equal(CustomBuildReport.FailedCode, refused.GetProperty("code").GetString());
		Assert.Contains("Contoso.Smooth 1.0.0", refused.GetProperty("message").GetString());
		Assert.Equal((1, 0), (control.Restarts, _Sdk.Commands.Count));
	}

	// ---- Questions to the code --------------------------------------------------------------------

	[Fact]
	public async Task TheProgram_ChecksAndCalculates()
	{
		CreateGlobal();

		Assert.Empty(await _Builds.ValidateAsync(_Profile, CancellationToken.None).WaitAsync(_Patience));
		var problems = await _Builds.ValidateAsync(Load(Json(CustomRoute(values: """ "nope": 1 """))), CancellationToken.None).WaitAsync(_Patience);
		Assert.Equal("value.unknown", Assert.Single(problems).Code);

		var prepared = ModifierSimulator.Prepare(_Profile, ((AxisRouteDto)_Profile.Document.Routes!.Value[0]).Modifier!);
		var modifier = await _Builds.OpenAsync(prepared, ModifierListener.None, CancellationToken.None).WaitAsync(_Patience);
		var outputs = await ModifierSimulator.RunAsync(modifier, -1, 1, 9, CancellationToken.None).WaitAsync(_Patience);
		// Two steps to each side; Math.Round takes the even one in the middle.
		Assert.Equal([-1, -1, -0.5, 0, 0, 0, 0.5, 1, 1], outputs);
		// One that loaded the code, and one for all questions.
		Assert.Equal(2, _Proxies);
	}

	[Fact]
	public async Task CodeThatHangsOrCrashes_IsStartedAgain()
	{
		var kind = 0;
		var started = 0;
		using var isOver = new ManualResetEventSlim();
		using var proxy = new HostProxy(() =>
		{
			started++;
			return new InProcessProxy(() => kind switch
			{
				0 => Hang(),
				1 => throw new InvalidOperationException("My mistake"),
				_ => CustomTypes.All,
			});
		}) { AnswerTimeout = FromSeconds(2) };
		var question = new HostRequest { Type = HostRequest.Kinds };

		Assert.Equal("custom.timeout", (await Fails(proxy.AskAsync(question, CancellationToken.None))).Problems[0].Code);
		kind = 1;
		Assert.Contains("My mistake", (await Fails(proxy.AskAsync(question, CancellationToken.None))).Message);
		kind = 2;
		await proxy.AskAsync(question, CancellationToken.None);
		Assert.Equal(2, started);
		isOver.Set();

		CustomKinds Hang()
		{
			isOver.Wait(_Patience);
			return CustomKinds.Empty;
		}
	}

	[Fact]
	public async Task AProgramThatNobodyAsks_Ends()
	{
		var programs = new List<InProcessProxy>();
		using var proxy = new HostProxy(() =>
		{
			programs.Add(new(static () => CustomTypes.All));
			return programs[^1];
		}) { IdleTimeout = FromMilliseconds(100) };
		var question = new HostRequest { Type = HostRequest.Kinds };

		await proxy.AskAsync(question, CancellationToken.None);
		Assert.True(programs[0].IsKilled.Wait(_Patience));
		await proxy.AskAsync(question, CancellationToken.None);
		Assert.Equal(2, programs.Count);
	}

	[Fact]
	public void BuiltInModifiers_AreCalculatedToo()
	{
		var profile = Load(Json(curves: """ "c": { "kind": "curve", "max": 0.5 }, "broken": { "kind": "ref", "curve": "gone" } """));
		var prepared = ModifierSimulator.Prepare(profile, new CurveReferenceDto { Curve = "c" });

		Assert.False(CustomCodeNeed.UsesCustomTypes(prepared));
		var outputs = ModifierSimulator.Run(prepared, -1, 1, 3);
		Assert.Equal([-0.5, 0, 0.5], outputs.Select(static value => Math.Round(value, 6)));
	}

	// ---- The editor -------------------------------------------------------------------------------

	[Fact]
	public void KindsGet_AnswersAtOnceAndTellsTheRest()
	{
		CreateGlobal();
		var events = new BlockingCollection<string>();
		using var session = Session(events);

		var first = Ask(session, """{ "type": "kinds.get", "id": 3, "profile": "test" }""");
		Assert.Equal(("building", 0), (first.GetProperty("state").GetString(), first.GetProperty("kinds").GetArrayLength()));
		WaitFor(events, "ok");

		var kinds = Ask(session, """{ "type": "kinds.get", "id": 4, "profile": "test" }""").GetProperty("kinds").EnumerateArray();
		Assert.Contains("globals.steps", kinds.Select(static kind => kind.GetProperty("type").GetString()));

		var curve = Ask(session, """
			{ "type": "modifier.simulate", "id": 5, "profile": "test", "modifier": { "kind": "custom", "type": "globals.steps", "values": { "count": 1 } },
			  "sweep": { "from": 0, "to": 1, "points": 3 } }
			""");
		Assert.Equal([0, 0, 1], curve.GetProperty("outputs").EnumerateArray().Select(static value => value.GetDouble()));
		Assert.Equal("request.invalid", Ask(session, """
			{ "type": "modifier.simulate", "id": 6, "profile": "test", "modifier": { "kind": "curve" }, "sweep": { "points": 100000 } }
			""").GetProperty("code").GetString());
	}

	[Fact]
	public void TypesAreOffered_ToAProfileThatUsesNoneYet()
	{
		var events = new BlockingCollection<string>();
		using var session = Session(events);
		Assert.False(CustomCodeNeed.UsesCustomTypes(Load(Json(AxisRoute()))));

		// Its own code, as "New custom modifier…" makes it.
		Ask(session, """{ "type": "extensions.create", "id": 2, "profile": "test", "scope": "profile", "package": "Hunternet.Extensions" }""");
		Assert.Equal("building", Ask(session, KindsGet).GetProperty("state").GetString());
		WaitFor(events, "ok");

		var kinds = Ask(session, KindsGet);
		Assert.Equal("ok", kinds.GetProperty("state").GetString());
		Assert.Contains("globals.mouseAssist", kinds.GetProperty("kinds").EnumerateArray().Select(static kind => kind.GetProperty("type").GetString()));
	}

	[Fact]
	public void CodeThatAppearsLater_IsBuilt()
	{
		var events = new BlockingCollection<string>();
		using var session = Session(events);
		var otherEvents = new BlockingCollection<string>();
		using var other = Session(otherEvents);
		Assert.Equal("none", Ask(session, KindsGet).GetProperty("state").GetString());
		Assert.Equal("none", Ask(other, KindsGet).GetProperty("state").GetString());

		// By another process, such as "sharpsticks custom".
		var elsewhere = new CustomCode(CustomRoot, Version, static () => [], static (_, _) => { });
		var record = new ExtensionFile(Path.Combine(_Home, ExtensionFile.Name));
		Assert.Equal(0, CustomCommand.Run(elsewhere, record, GlobalId, null, isGlobal: true, TextWriter.Null, TextWriter.Null));

		WaitFor(events, "ok");
		WaitFor(otherEvents, "ok");
		Assert.NotEqual(0, Ask(session, KindsGet).GetProperty("kinds").GetArrayLength());
		Assert.Equal(1, _Sdk.Builds);

		record.Update(static all => all with { Global = [] });
		WaitFor(events, "none");
		Assert.Equal(0, Ask(session, KindsGet).GetProperty("kinds").GetArrayLength());
	}

	private static void WaitFor(BlockingCollection<string> events, string state)
	{
		while (NextBuild(events).GetProperty("state").GetString() != state)
		{
		}
	}

	private const string KindsGet = """{ "type": "kinds.get", "id": 3, "profile": "test" }""";

	[Fact]
	public void WithoutCode_ThereIsNothingToBuild()
	{
		using var session = Session();
		Assert.Equal("none", Ask(session, """{ "type": "kinds.get", "id": 3, "profile": "test" }""").GetProperty("state").GetString());
		Assert.Equal("profile.invalid", Ask(session, Apply(Json(CustomRoute()))).GetProperty("code").GetString());
		Assert.Equal(0, _Sdk.Builds);
	}

	[Fact]
	public void Apply_WaitsForTheBuildAndRefusesBrokenCode()
	{
		var file = Path.Combine(CreateGlobal(), "Extensions", "MouseAssist.cs");
		var control = new Control();
		var events = new BlockingCollection<string>();
		using var session = Session(events, control);
		_Sdk.Error = $"{file}(12,9): error CS0103: The name 'x' does not exist [x.csproj]";

		var refused = Ask(session, Apply(Json(CustomRoute())));

		Assert.Equal(CustomBuildReport.FailedCode, refused.GetProperty("code").GetString());
		Assert.Contains("MouseAssist.cs, line 12", refused.GetProperty("message").GetString());
		JsonElement failed;
		do
		{
			failed = NextBuild(events);
		} while (failed.GetProperty("state").GetString() != "failed");

		var error = Assert.Single(failed.GetProperty("errors").EnumerateArray());
		Assert.Equal(("globals.extensions/Extensions/MouseAssist.cs", 12, 9, "CS0103"),
			(error.GetProperty("file").GetString(), error.GetProperty("line").GetInt32(), error.GetProperty("column").GetInt32(), error.GetProperty("code").GetString()));
		// What runs is left alone.
		Assert.Equal(0, control.Restarts);

		_Sdk.Error = null;
		File.AppendAllText(file, "// fixed");
		var applied = Ask(session, Apply(Json(CustomRoute())));
		Assert.Equal("reply", applied.GetProperty("type").GetString());
		Assert.Equal("ok", applied.GetProperty("custom").GetString());
		Assert.Equal(1, control.Restarts);

		// Its settings are checked with the code.
		var invalid = Ask(session, Apply(Json(CustomRoute(values: """ "count": "two" """)), 2));
		Assert.Equal("value.type", Assert.Single(invalid.GetProperty("problems").EnumerateArray()).GetProperty("code").GetString());
	}

	[Fact]
	public async Task AnEditWithCustomCode_IsTheProfileOnceTheCodeHasAcceptedIt()
	{
		CreateGlobal();
		using var gate = new ManualResetEventSlim();
		_Sdk.OnBuild = () => gate.Wait(_Patience);
		var store = new ProfileStore(new(Path.Combine(_Home, "profiles")), static () => null);
		store.Create("Test", Json(AxisRoute()));
		var services = new EditorServices { Custom = _Custom, Builds = _Builds };
		using var saver = new ProfileSaver(store, services);
		using var session = new EditorSession(store, "secret") { Services = services };
		session.Handle("""{ "type": "hello", "id": 1, "protocol": 1, "token": "secret" }""");

		Assert.False(Save(Json(CustomRoute())).TryGetProperty("stored", out _));
		Assert.DoesNotContain("custom", store.Read("test"));

		gate.Set();
		await Until(static text => text.Contains("custom"));
		Assert.Null(store.ReadDraft("test", BranchList.MainId));

		// The code is there now, but it refuses this.
		Save(Json(CustomRoute(values: """ "count": "two" """)));
		await Task.Delay(200, TestContext.Current.CancellationToken);
		Assert.DoesNotContain("two", store.Read("test"));

		Save(Json(CustomRoute(values: """ "count": 3 """)));
		await Until(static text => text.Contains("\"count\": 3"));

		JsonElement Save(string document)
		{
			var revision = Ask(session, """{ "type": "profile.get", "id": 2, "profile": "test" }""").GetProperty("revision").GetInt32();
			var reply = Ask(session, $$"""{ "type": "draft.save", "id": 3, "profile": "test", "baseRevision": {{revision}}, "document": {{document}} }""");
			Assert.Equal("reply", reply.GetProperty("type").GetString());
			return reply;
		}

		async Task Until(Func<string, bool> isDone)
		{
			for (var tries = 0; tries < 500 && !isDone(store.Read("test")!); tries++)
			{
				await Task.Delay(10, TestContext.Current.CancellationToken);
			}

			Assert.True(isDone(store.Read("test")!));
		}
	}

	[Fact]
	public async Task AnEditDuringASlowCheck_DoesNotKeepTheOneBeforeFromBeingSaved()
	{
		CreateGlobal();
		await _Builds.BuildAsync(_Profile, CancellationToken.None).WaitAsync(_Patience);
		var store = new ProfileStore(new(Path.Combine(_Home, "profiles")), static () => null);
		store.Create("Test", Json(AxisRoute()));
		using var turns = new SemaphoreSlim(0);
		using var asked = new SemaphoreSlim(0);
		var services = new EditorServices { Custom = _Custom, Builds = new SlowChecks(_Builds, asked, turns) };
		using var saver = new ProfileSaver(store, services);
		using var session = new EditorSession(store, "secret") { Services = services };
		session.Handle("""{ "type": "hello", "id": 1, "protocol": 1, "token": "secret" }""");

		Save(3);
		Assert.True(await asked.WaitAsync(_Patience, TestContext.Current.CancellationToken));
		Save(4);
		turns.Release();
		// The next check has begun, so all of the first one is done.
		Assert.True(await asked.WaitAsync(_Patience, TestContext.Current.CancellationToken));
		Assert.Contains("\"count\": 3", store.Read("test"));

		// The newer edit is still there, and is one of the state that is stored now.
		var state = Ask(session, """{ "type": "profile.get", "id": 2, "profile": "test" }""");
		Assert.Contains("\"count\": 4", state.GetProperty("draft").GetProperty("document").GetRawText());
		Assert.Equal(state.GetProperty("revision").GetInt32(), state.GetProperty("draft").GetProperty("baseRevision").GetInt32());

		turns.Release();
		for (var tries = 0; tries < 500 && store.ReadDraft("test", BranchList.MainId) is not null; tries++)
		{
			await Task.Delay(10, TestContext.Current.CancellationToken);
		}

		Assert.Contains("\"count\": 4", store.Read("test"));

		void Save(int count)
		{
			var revision = Ask(session, """{ "type": "profile.get", "id": 2, "profile": "test" }""").GetProperty("revision").GetInt32();
			var document = Json(CustomRoute(values: $""" "count": {count} """));
			Assert.Equal("reply", Ask(session, $$"""{ "type": "draft.save", "id": 3, "profile": "test", "baseRevision": {{revision}}, "document": {{document}} }""").GetProperty("type").GetString());
		}
	}

	/// <summary>Each check waits for its turn.</summary>
	private sealed class SlowChecks(ICustomBuilds builds, SemaphoreSlim asked, SemaphoreSlim turns) : ICustomBuilds
	{
		public event Action<CustomBuildReport>? Changed
		{
			add => builds.Changed += value;
			remove => builds.Changed -= value;
		}

		public event Action<CustomOutput>? Wrote
		{
			add => builds.Wrote += value;
			remove => builds.Wrote -= value;
		}

		public async Task<ImmutableArray<ProfileProblem>> ValidateAsync(LoadedProfile profile, CancellationToken cancellation)
		{
			asked.Release();
			await turns.WaitAsync(cancellation);
			return await builds.ValidateAsync(profile, cancellation);
		}

		public CustomBuildState Get(LoadedProfile profile, bool retry = false) => builds.Get(profile, retry);
		public Task<CustomBuildState> BuildAsync(LoadedProfile profile, CancellationToken cancellation) => builds.BuildAsync(profile, cancellation);
		public Task<CustomBuildState> ReloadAsync(LoadedProfile profile, CancellationToken cancellation, string? branch = null) => builds.ReloadAsync(profile, cancellation, branch);
		public Task<IOpenModifier> OpenAsync(LoadedProfile prepared, ModifierListener listener, CancellationToken cancellation) => builds.OpenAsync(prepared, listener, cancellation);
		public void Follow(object follower, LoadedProfile profile) => builds.Follow(follower, profile);
		public void Unfollow(object follower) => builds.Unfollow(follower);
		public void Agree(ImmutableArray<PackageDto> packages) => builds.Agree(packages);
	}

	[Fact]
	public void ALateAnswer_DoesNotHoldUpOthers()
	{
		CreateGlobal();
		using var gate = new ManualResetEventSlim();
		_Sdk.OnBuild = () => gate.Wait(_Patience);
		var answers = new BlockingCollection<string>();
		using var session = Session(answers: answers);

		Assert.Empty(session.Handle(Apply(Json(CustomRoute()))));
		Assert.Equal("apply.busy", Ask(session, Apply(Json(CustomRoute()))).GetProperty("code").GetString());
		Assert.Equal("reply", Ask(session, """{ "type": "profiles.get", "id": 8 }""").GetProperty("type").GetString());
		Assert.Equal("building", Ask(session, $$"""{ "type": "profile.validate", "id": 9, "document": {{Json(CustomRoute())}} }""").GetProperty("custom").GetString());

		gate.Set();
		Assert.True(answers.TryTake(out var answer, _Patience));
		Assert.Contains("\"id\":7", answer);
		Assert.Contains("\"type\":\"reply\"", answer);
	}

	// ---- Running ----------------------------------------------------------------------------------

	[Fact]
	public async Task TheSupervisor_KeepsWhatRunsUntilTheNewProgramIsBuilt()
	{
		var file = Path.Combine(CreateGlobal(), "Extensions", "Chord.cs");
		var plain = Store("plain", Json(AxisRoute()));
		var custom = Store("custom", Json(CustomRoute()));
		var started = new BlockingCollection<RunnerCommand>();
		var failures = new ConcurrentQueue<string>();
		await using var supervisor = new ProfileSupervisor(command =>
		{
			started.Add(command);
			return new Runner();
		}, null, _Builds);
		supervisor.Failed += (_, text) => failures.Enqueue(text);

		await supervisor.SwitchToAsync(plain).WaitAsync(_Patience);
		Assert.Null(started.Take().Host);

		_Sdk.Error = $"{file}(1,2): error CS1002: ; expected [x.csproj]";
		await supervisor.SwitchToAsync(custom).WaitAsync(_Patience);
		Assert.Equal(plain, supervisor.Current);
		Assert.Contains("Chord.cs, line 1", Assert.Single(failures));

		// Stopped while it is built: it doesn't start any more.
		using var gate = new ManualResetEventSlim();
		_Sdk.Error = null;
		_Sdk.OnBuild = () => gate.Wait(_Patience);
		File.AppendAllText(file, "// fixed");
		var switching = supervisor.SwitchToAsync(custom);
		Assert.Equal(plain, supervisor.Current);
		await supervisor.StopAsync().WaitAsync(_Patience);
		gate.Set();
		await switching.WaitAsync(_Patience);
		Assert.Null(supervisor.Current);
		Assert.Empty(started);

		await supervisor.SwitchToAsync(custom).WaitAsync(_Patience);
		Assert.Equal(custom, supervisor.Current);
		Assert.EndsWith(HostProject.ProgramFile, started.Take().Host!.Library);
		Assert.Single(failures);

		// As after an Apply: its process takes the new state. The editor would save edits into the file if it saw the profile stop.
		var seen = new ConcurrentQueue<ProfileEntry?>();
		supervisor.Changed += () => seen.Enqueue(supervisor.Running);
		Assert.True(supervisor.CanTakeOver(custom));
		await supervisor.SwitchToAsync(custom).WaitAsync(_Patience);
		Assert.Empty(started);
		Assert.All(seen, running => Assert.Equal(custom, running));
		await supervisor.StopAsync().WaitAsync(_Patience);
		Assert.Null(supervisor.Running);
	}

	/// <summary>The program is a part of the profile's process that can't change while it runs, but the outputs are the same.</summary>
	[Fact]
	public async Task ApplyThatChangesTheProgram_GivesTheOutputsToTheNewProgram()
	{
		CreateGlobal();
		var custom = Store("custom", Json(CustomRoute()));
		var started = new BlockingCollection<(RunnerCommand Command, Runner Runner)>();
		var failures = new ConcurrentQueue<string>();
		await using var supervisor = new ProfileSupervisor(command =>
		{
			var runner = new Runner();
			started.Add((command, runner));
			return runner;
		}, null, _Builds);
		supervisor.Failed += (_, text) => failures.Enqueue(text);
		await supervisor.SwitchToAsync(custom).WaitAsync(_Patience);
		var first = started.Take();
		Assert.NotNull(first.Command.Host);
		Assert.Null(first.Command.Handover);

		// The profile needs no code anymore, so it runs in the app's own program from now on.
		SafeWrite.Replace(custom.Path, Json(AxisRoute()).Replace("\"id\": \"test\"", "\"id\": \"custom\""));
		Assert.False(supervisor.CanTakeOver(custom));
		await supervisor.SwitchToAsync(custom).WaitAsync(_Patience);

		var second = started.Take();
		Assert.Null(second.Command.Host);
		Assert.Equal(["main"], RunnerMessage.ToHandover(second.Command.Handover)!.Layers);
		Assert.Equal([RunnerMessage.ReleaseCommand, RunnerMessage.StopCommand], first.Runner.Commands);
		Assert.Empty(second.Runner.Commands);
		Assert.Equal(custom, supervisor.Current);
		Assert.Empty(failures);
		await supervisor.StopAsync().WaitAsync(_Patience);
	}

	private ProfileEntry Store(string id, string json)
	{
		var catalog = new ProfileCatalog(Path.Combine(_Home, "profiles"));
		var store = new ProfileStore(catalog, static () => null);
		store.Create(id, json.Replace("\"id\": \"test\"", $"\"id\": \"{id}\""));
		return store.Find(id)!;
	}

	// ---- Helpers ----------------------------------------------------------------------------------

	private EditorSession Session(BlockingCollection<string>? events = null, Control? control = null, BlockingCollection<string>? answers = null)
	{
		var catalog = new ProfileCatalog(Path.Combine(_Home, "profiles"));
		var store = new ProfileStore(catalog, static () => null);
		store.Create("Test", Json(AxisRoute()));
		var session = new EditorSession(store, "secret", control)
		{
			Services = new() { Custom = _Custom, Builds = _Builds },
			Push = text => events?.Add(text),
			Answer = answers is null ? null : answers.Add,
		};
		session.Handle("""{ "type": "hello", "id": 1, "protocol": 1, "token": "secret" }""");
		_Revision = store.Revision("test");
		return session;
	}

	private int _Revision;

	private string Apply(string document, int after = 0) =>
		$$"""{ "type": "profile.apply", "id": 7, "profile": "test", "baseRevision": {{_Revision + Math.Max(after - 1, 0)}}, "document": {{document}} }""";

	private static JsonElement Ask(EditorSession session, string request) => Parse(session.Handle(request));

	private static JsonElement Parse(string text)
	{
		using var document = JsonDocument.Parse(text);
		return document.RootElement.Clone();
	}

	private static JsonElement NextBuild(BlockingCollection<string> events)
	{
		while (events.TryTake(out var text, _Patience))
		{
			if (Parse(text) is var message && message.GetProperty("type").GetString() == "custom.build")
			{
				return message;
			}
		}

		throw new TimeoutException("There was no custom.build.");
	}

	private sealed class Control : IProfileControl
	{
		public int Restarts { get; private set; }

		public bool RestartIfRunning(string profileId)
		{
			Restarts++;
			return true;
		}

		public void Run(string profileId)
		{
		}

		public void Stop()
		{
		}
	}

	/// <summary>Leaves files where the real one would leave an assembly, a package or a program, or prints an error.</summary>
	private sealed class FakeSdk : IScriptProcessRunner
	{
		public ConcurrentQueue<ScriptProcessCommand> Commands { get; } = [];

		/// <summary>How often the user's code was compiled to look at it.</summary>
		public int Builds => Commands.Count(static command => command.Arguments[0] == "build" && IsSource(command));

		public int Packs => Commands.Count(static command => command.Arguments[0] == "pack");
		public string? Error { get; set; }

		/// <summary>What the linker says when a program is compiled ahead of time.</summary>
		public string? NativeError { get; set; }

		/// <summary>Runs when the user's code is compiled.</summary>
		public Action? OnBuild { get; set; }

		public string FindDotnet() => "dotnet";

		private static bool IsSource(ScriptProcessCommand command) => command.Arguments[1] != HostProject.ProjectFile;

		public Task<ScriptProcessResult> RunAsync(ScriptProcessCommand command, CancellationToken cancellation)
		{
			Commands.Enqueue(command);
			if (IsSource(command))
			{
				OnBuild?.Invoke();
			}

			if (Error is { } error)
			{
				return Task.FromResult(new ScriptProcessResult { ExitCode = 1, Output = [error] });
			}

			if (command.Arguments[0] == "publish")
			{
				if (NativeError is { } native && File.ReadAllText(Path.Combine(command.Folder, HostProject.ProjectFile)).Contains("PublishAot"))
				{
					return Task.FromResult(new ScriptProcessResult { ExitCode = 1, Output = [native] });
				}

				Write(Path.Combine(command.Arguments[command.Arguments.IndexOf("-o") + 1], HostProject.VersionProgramFile), string.Empty);
				return Task.FromResult(new ScriptProcessResult());
			}

			if (!IsSource(command))
			{
				Write(Path.Combine(command.Folder, HostProject.OutputFolder, HostProject.ProgramFile), string.Empty);
				return Task.FromResult(new ScriptProcessResult());
			}

			var project = command.Arguments[1];
			if (command.Arguments[0] == "build")
			{
				// The compiler doesn't care for these comments either.
				var code = Directory.EnumerateFiles(Path.GetDirectoryName(project)!, "*.cs").Order(StringComparer.Ordinal).SelectMany(File.ReadAllLines)
					.Where(static line => !line.StartsWith("///", StringComparison.Ordinal));
				Write(Path.Combine(command.Folder, "bin", "Extensions-Release", "extensions.dll"), string.Join('\n', code));
				return Task.FromResult(new ScriptProcessResult());
			}

			var id = project.EndsWith(".cs", StringComparison.Ordinal) ? Given("PackageId") : System.Xml.Linq.XDocument.Load(project).Descendants("PackageId").Single().Value;
			var version = Given("PackageVersion");
			Write(Path.Combine(command.Arguments[^1], $"{id}.{version}.nupkg"), string.Empty);
			return Task.FromResult(new ScriptProcessResult());

			string Given(string name) => command.Arguments.Single(argument => argument.StartsWith($"-p:{name}=", StringComparison.Ordinal)).Split('=')[1];
		}

		private static void Write(string path, string text)
		{
			Directory.CreateDirectory(Path.GetDirectoryName(path)!);
			File.WriteAllText(path, text);
		}
	}

	/// <summary>What the built program does with the verb proxy, on a thread of the test.</summary>
	private sealed class InProcessProxy : IRunnerProcess
	{
		private readonly AnonymousPipeServerStream _ToProxy = new(PipeDirection.Out);
		private readonly AnonymousPipeServerStream _FromProxy = new(PipeDirection.In);

		public InProcessProxy(Func<CustomKinds> load)
		{
			var requests = new AnonymousPipeClientStream(PipeDirection.In, _ToProxy.ClientSafePipeHandle);
			var answers = new AnonymousPipeClientStream(PipeDirection.Out, _FromProxy.ClientSafePipeHandle);
			Input = new StreamWriter(_ToProxy);
			Output = new StreamReader(_FromProxy);
			new Thread(() =>
			{
				try
				{
					HostProxyServer.Run(new StreamReader(requests), answers, load, static log => Moody.Console = log);
				}
				catch (Exception exception) when (exception is IOException or ObjectDisposedException)
				{
					// Killed while it calculated.
				}

				answers.Dispose();
			}) { IsBackground = true }.Start();
		}

		public TextWriter Input { get; }
		public TextReader Output { get; }
		public TextReader Errors { get; } = new StringReader(string.Empty);
		public Task WaitForExitAsync() => Task.CompletedTask;
		public ManualResetEventSlim IsKilled { get; } = new();

		public void Kill()
		{
			_ToProxy.Dispose();
			IsKilled.Set();
		}

		public void Dispose() => _FromProxy.Dispose();
	}

	/// <summary>Runs until it is told to stop.</summary>
	private sealed class Runner : IRunnerProcess
	{
		private readonly AnonymousPipeServerStream _ToProfile = new(PipeDirection.Out);
		private readonly AnonymousPipeServerStream _FromProfile = new(PipeDirection.In);

		public Runner()
		{
			var commands = new StreamReader(new AnonymousPipeClientStream(PipeDirection.In, _ToProfile.ClientSafePipeHandle));
			var messages = new StreamWriter(new AnonymousPipeClientStream(PipeDirection.Out, _FromProfile.ClientSafePipeHandle)) { AutoFlush = true };
			Input = new StreamWriter(_ToProfile);
			Output = new StreamReader(_FromProfile);
			new Thread(() =>
			{
				messages.WriteLine(new RunnerMessage(RunnerStatus.Running).ToLine());
				while (commands.ReadLine() is { } line && line != RunnerMessage.StopCommand)
				{
					Commands.Enqueue(line);
					if (line == RunnerMessage.ReleaseCommand)
					{
						messages.WriteLine(new RunnerMessage(RunnerStatus.Released, RunnerMessage.ToText(new() { Layers = ["main"] })).ToLine());
					}
				}

				Commands.Enqueue(RunnerMessage.StopCommand);

				messages.WriteLine(new RunnerMessage(RunnerStatus.Stopped).ToLine());
				messages.Dispose();
			}) { IsBackground = true }.Start();
		}

		/// <summary>What it was told.</summary>
		public ConcurrentQueue<string> Commands { get; } = [];

		public TextWriter Input { get; }
		public TextReader Output { get; }
		public TextReader Errors { get; } = new StringReader(string.Empty);
		public Task WaitForExitAsync() => Task.CompletedTask;
		public void Kill() => _ToProfile.Dispose();
		public void Dispose() => _FromProfile.Dispose();
	}
}
