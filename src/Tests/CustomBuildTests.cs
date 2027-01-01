using System.Collections.Concurrent;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>When the user's code is built, and what its program answers.</summary>
public sealed class CustomBuildTests : CustomBuildTestBase
{
	// ---- The project ------------------------------------------------------------------------------

	/// <summary>Each list of packages has a folder that only makes its next build faster.</summary>
	[Fact]
	public void WhatNothingWasBuiltInForAWhile_IsDeleted()
	{
		var works = Directory.CreateTempSubdirectory("sharpsticks works").FullName;
		try
		{
			var now = DateTime.UtcNow;
			foreach (var (name, days) in ((string, int)[])[("old", 9), ("new", 2), ("busy", 9)])
			{
				Directory.CreateDirectory(Path.Combine(works, name, "obj"));
				File.WriteAllText(Path.Combine(works, name, "obj", "a"), "");
				File.WriteAllText(Path.Combine(works, name, ".lock"), "");
				File.SetLastWriteTimeUtc(Path.Combine(works, name, ".lock"), now.AddDays(-days));
			}

			using (new FileStream(Path.Combine(works, "busy", ".lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
			{
				HostBuilder.DeleteUnused(works, now.AddDays(-7));
				Assert.Equal(["busy", "new"], Directory.GetDirectories(works).Select(Path.GetFileName).Order());
				Assert.True(File.Exists(Path.Combine(works, "busy", "obj", "a")));
			}
		}
		finally
		{
			Directory.Delete(works, recursive: true);
		}
	}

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
		Assert.Single(_Builds.Get(_Profile).Loaded!.Packages);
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
				Assert.True(SpinWait.SpinUntil(() => ((ICustomBuilds)builds).Packages!.Source(first)!.Status == CustomBuildStatus.Failed, _Patience));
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
		var clock = new ManualTimers();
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
		}) { AnswerTimeout = FromSeconds(2), Clock = clock };
		var question = new HostRequest { Type = HostRequest.Kinds };

		var hanging = proxy.AskAsync(question, CancellationToken.None);
		await PassUntilOver(clock, hanging);
		Assert.Equal("custom.timeout", (await Fails(hanging)).Problems[0].Code);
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
		var clock = new ManualTimers();
		var programs = new List<InProcessProxy>();
		using var proxy = new HostProxy(() =>
		{
			programs.Add(new(static () => CustomTypes.All));
			return programs[^1];
		}) { IdleTimeout = FromMinutes(2), Clock = clock };
		var question = new HostRequest { Type = HostRequest.Kinds };

		await proxy.AskAsync(question, CancellationToken.None);
		clock.Pass(FromSeconds(119));
		Assert.False(programs[0].IsKilled.IsSet);
		clock.Pass(FromSeconds(1));
		Assert.True(programs[0].IsKilled.IsSet);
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
}
