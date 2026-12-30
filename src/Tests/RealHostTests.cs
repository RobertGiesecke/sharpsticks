using System.Diagnostics;
using System.Text.Json;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>
/// Packs this repository into a temporary folder, builds the user's example code against it with the
/// real SDK, and runs a profile in the result. The devices are made up, so nothing of this PC is opened.
/// </summary>
/// <remarks>
/// It takes minutes and downloads packages, so it only runs if SHARPSTICKS_TEST_HOST is 1.
/// </remarks>
[Collection(nameof(RealBuildCollection))]
public sealed class RealHostTests(ITestOutputHelper log, RealHostPackages shared) : IDisposable
{
	private const string Version = RealHostPackages.Version;
	private const string OutputVariable = "SHARPSTICKS_TEST_OUTPUT";
	private static readonly TimeSpan _Patience = FromMinutes(6);

	// A space and other characters that a user's folder can have.
	private readonly string _Home = Path.Combine(Path.GetTempPath(), $"sharpsticks host ü {Guid.NewGuid():N}"[..30]);

	private string CustomRoot => Path.Combine(_Home, "custom");

	// For the user's packages. Their next version comes from what these folders have, so no other test may use them.
	private string PackageFolder => Path.Combine(_Home, "packages");
	private string NuGetCache => Path.Combine(_Home, "nuget");
	private PackageFiles Packages => new(PackageFolder, NuGetCache);

	private const string GlobalId = "Globals.Extensions";
	private const string SecondId = "Second.Extensions";

	/// <summary>The programs of the test were only just ended.</summary>
	public void Dispose() => TestFolder.Delete(_Home, Patience.Short);

	/// <summary>The program that the app would start with real devices, but with an axis that stands at 0.7 and an output that is a file.</summary>
	private const string Program =
		$$"""
		using System.Collections.Immutable;
		using System.Diagnostics.CodeAnalysis;
		using System.Globalization;
		using Collections.Pooled;
		using SharpSticks.InputAbstractions;
		using SharpSticks.InputSynthesis;
		using SharpSticks.OutputAbstractions;

		return SharpSticks.App.HostMain.Run<TestInput, TestOutput>(args, static () => CustomTypes.All);

		internal sealed class TestInput : JoystickDevice, IJoystickDeviceWithFactory<TestInput>
		{
			public static IJoystickDeviceFactory<TestInput> Factory { get; } = new Inputs();

			[SetsRequiredMembers]
			public TestInput()
			{
				Name = InstanceName = "Stick";
				PhysicalAxes = [Axis.X];
				Capabilities = new(1, 8, 0);
				DataAvailable = new AutoResetEvent(true);
			}

			public override bool TryReadState(out JoystickState state, out string? error)
			{
				(state, error) = (default, null);
				return true;
			}

			public override double ReadNormalizedAxisValue(in JoystickState state, AxisBinding binding) => 0.7;
			public override AxisDebugSample ReadAxisDebugSample(in JoystickState state, AxisBinding binding) => new(0, 0, 0, 0.7, AxisDecoderKind.Unknown);

			private sealed class Inputs : IJoystickDeviceFactory<TestInput>
			{
				public PooledList<TestInput> EnumerateConnectedInputDevices() => new() { new TestInput() };
			}
		}

		internal sealed class TestOutput(uint id) : OutputDevice(id), IOutputDeviceWithFactory<TestOutput>
		{
			public static IOutputDeviceFactory<TestOutput> Factory { get; } = new Outputs();
			public static uint MaxButtonCount => 128;

			public override void SetAxisValue(Axis axis, double normalizedValue) =>
				File.AppendAllText(Environment.GetEnvironmentVariable("{{OutputVariable}}")!, string.Create(CultureInfo.InvariantCulture, $"{axis} {normalizedValue:0.###}\n"));

			public override void SetButtonState(int buttonNumber, bool pressed)
			{
			}

			protected override void OnDispose()
			{
			}

			private sealed class Outputs : IOutputDeviceFactory<TestOutput>
			{
				public IInputSynthesizer? InputSynthesizer => null;

				public PooledList<TestOutput> EnumerateConnectedOutputDevices(IReadOnlyCollection<OutputDeviceRequest> requests, IReadOnlyList<JoystickDevice> availableInputs)
				{
					var devices = new PooledList<TestOutput>();
					foreach (var request in requests)
					{
						devices.Add(new(request.DeviceId));
					}

					return devices;
				}
			}
		}

		""";

	[Fact]
	public async Task TheExampleCode_IsBuiltAndRuns()
	{
		Assert.SkipUnless(Environment.GetEnvironmentVariable("SHARPSTICKS_TEST_HOST") == "1", "Set SHARPSTICKS_TEST_HOST to 1 to build real programs.");
		var output = Path.Combine(_Home, "output.txt");
		await shared.PackAsync();
		Directory.CreateDirectory(PackageFolder);
		foreach (var package in Directory.EnumerateFiles(shared.Folder, "*.nupkg"))
		{
			File.Copy(package, Path.Combine(PackageFolder, Path.GetFileName(package)));
		}

		Environment.SetEnvironmentVariable("NUGET_PACKAGES", NuGetCache);
		Environment.SetEnvironmentVariable(OutputVariable, output);
		var processes = new ScriptProcessRunner();

		var custom = new CustomCode(CustomRoot, Version, static () => [], static (_, _) => { });
		var folder = custom.Create(GlobalId).Folder;
		var file = Path.Combine(folder, "Extensions", "Steps.cs");
		await File.WriteAllTextAsync(file, await File.ReadAllTextAsync(Path.Combine(RepositoryFolder.Path, "src", "App", "CustomCodeFiles", "Steps.cs")));
		var before = Files(folder);

		var project = new HostProject(Version, PackageFolder, Packages.DebugFolder) { DevicePackages = ["SharpSticks.OutputAbstractions"], Program = Program };
		using var builds = NewBuilds();
		builds.ChangeGlobal(static all => all.Add(new() { Id = GlobalId, Version = PackageDto.NothingBuilt, Follow = true }));
		var profile = Path.Combine(_Home, "test.sharpsticks.json");
		await File.WriteAllTextAsync(profile, Json(AxisRoute(extra: """, "modifier": { "kind": "custom", "type": "globals.steps", "package": "Globals.Extensions", "values": { "count": 2 } }"""))
			.Replace("\"deviceId\": 1,", """ "deviceId": 1, "whilePaused": { "x": { "output": "value", "value": -1 } }, """));
		var loaded = LoadedProfile.Load(profile);

		var since = Stopwatch.GetTimestamp();
		var host = await ((IProfileHosts)builds).GetAsync(loaded).WaitAsync(_Patience);
		log.WriteLine($"First build, our packages not yet in the NuGet cache: {Stopwatch.GetElapsedTime(since).TotalSeconds:0.0} s");
		Assert.NotNull(host.Kinds.Find("globals.mouseAssist", GlobalId));
		Assert.NotNull(host.Kinds.Find("globals.chord", GlobalId));
		Assert.Equal("1.0.0-debug.1", builds.Get(loaded).Loaded!.Packages.Single().Version);
		// The package itself says the same, without running.
		var reading = Stopwatch.GetTimestamp();
		var offered = ((IExtensionPackages)builds).OffersOf(GlobalId, "1.0.0-debug.1");
		log.WriteLine($"What the package offers, read for the first time: {Stopwatch.GetElapsedTime(reading).TotalMilliseconds:0.0} ms");
		Assert.Equal(host.Kinds.Select(static kind => kind.Schema.Type).Order(StringComparer.Ordinal), offered!.Value.Select(static type => type.Type).Order(StringComparer.Ordinal));
		// Nothing is written into the user's folder.
		Assert.Equal(before, Files(folder));

		// The program answers without a device.
		Assert.Empty(await builds.ValidateAsync(loaded, CancellationToken.None));
		var prepared = ModifierSimulator.Prepare(loaded, ((AxisRouteDto)loaded.Document.Routes!.Value[0]).Modifier!);
		var modifier = await builds.OpenAsync(prepared, ModifierListener.None, CancellationToken.None);
		Assert.Equal([-1, 0, 1], await ModifierSimulator.RunAsync(modifier, -1, 1, 3, CancellationToken.None));

		// A profile runs in it.
		since = Stopwatch.GetTimestamp();
		using (var again = NewBuilds())
		{
			host = await ((IProfileHosts)again).GetAsync(loaded);
			log.WriteLine($"Cached, until the program is known: {Stopwatch.GetElapsedTime(since).TotalMilliseconds:0} ms");
		}

		await using (var supervisor = new ProfileSupervisor(static command => RunnerProcess.Start("not the app", command), null, builds))
		{
			string? failure = null;
			supervisor.Failed += (_, text) => failure = text;
			supervisor.ApplyFailed += (_, text) => failure = text;
			since = Stopwatch.GetTimestamp();
			await supervisor.SwitchToAsync(new(profile, "Test", IsReadable: true)).WaitAsync(_Patience);
			log.WriteLine($"Cached, until the profile runs: {Stopwatch.GetElapsedTime(since).TotalMilliseconds:0} ms");
			Assert.Null(failure);
			Assert.True(SpinWait.SpinUntil(() => File.Exists(output) && Lines(output).Contains("X 0.5"), FromSeconds(10)), "The output never got the value of the modifier.");

			// Paused and back, over the input of its process: the axis goes where the profile says and comes back.
			supervisor.Steer(new(IsPaused: true, HoldsInputBack: false));
			Assert.True(SpinWait.SpinUntil(() => Lines(output).Contains("X -1"), FromSeconds(10)), "The paused profile didn't put its axis where it says.");
			var written = Lines(output).Length;
			Assert.NotNull(supervisor.Current);
			supervisor.Steer(default);
			Assert.True(SpinWait.SpinUntil(() => Lines(output).Skip(written - 1).Contains("X 0.5"), FromSeconds(10)), "The profile didn't go on after its pause.");
			Assert.Null(failure);

			// Broken code. The profile still starts, with the code that is loaded.
			await File.AppendAllTextAsync(file, "\ninternal class Broken { int X => nope; }\n");
			var broken = await Assert.ThrowsAsync<ProfileException>(() => builds.ReloadAsync(loaded, CancellationToken.None).WaitAsync(_Patience));
			Assert.Contains("Steps.cs", broken.Message);
			await supervisor.SwitchToAsync(new(profile, "Test", IsReadable: true)).WaitAsync(_Patience);
			Assert.Null(failure);
			Assert.NotNull(supervisor.Current);
			var error = builds.Get(loaded).Errors[0];
			Assert.Equal(("globals.extensions/Extensions/Steps.cs", "CS0103"), (error.File, error.Code));
			Assert.Equal((await File.ReadAllLinesAsync(file)).Index().Single(static line => line.Item.Contains("nope")).Index + 1, error.Line);
		}

		await File.WriteAllTextAsync(file, (await File.ReadAllTextAsync(file)).Replace("nope", "1"));
		since = Stopwatch.GetTimestamp();
		await builds.ReloadAsync(loaded, CancellationToken.None).WaitAsync(_Patience);
		log.WriteLine($"Build and reload after a change: {Stopwatch.GetElapsedTime(since).TotalSeconds:0.0} s");
		await KeepsModifiersAsync(builds, loaded, Path.Combine(folder, "Extensions"));

		// Other text, the same assembly: nothing new to pack.
		var packages = (IExtensionPackages)builds;
		var newest = await packages.BuildAsync(GlobalId, CancellationToken.None).WaitAsync(_Patience);
		await File.AppendAllTextAsync(file, "\n// Only a comment.\n");
		since = Stopwatch.GetTimestamp();
		Assert.Equal(newest, await packages.BuildAsync(GlobalId, CancellationToken.None).WaitAsync(_Patience));
		log.WriteLine($"A build with the same result: {Stopwatch.GetElapsedTime(since).TotalSeconds:0.0} s");

		// The release, for somebody without the solution.
		Assert.Equal("1.0.0", await packages.PackAsync(GlobalId, CancellationToken.None).WaitAsync(_Patience));
		var elsewhere = Path.Combine(_Home, "elsewhere", "custom");
		using var packaged = new CustomBuilds(project, Path.Combine(_Home, "elsewhere", "cache"), elsewhere, Packages,
			new CustomCode(elsewhere, Version, static () => [], static (_, _) => { }), processes,
			static program => RunnerProcess.Start(program, [HostRequest.ProxyVerb], static _ => null), Path.Combine(_Home, "elsewhere", "profiles"));
		var withPackage = Uses("globals.steps", new PackageDto { Id = GlobalId, Version = "1.0.0" });
		var asked = Assert.Single(packaged.Get(withPackage).PackagesToAgree);
		packaged.Agree([asked]);
		Assert.Empty(await packaged.ValidateAsync(withPackage, CancellationToken.None).WaitAsync(_Patience));

		await FollowsAsync(builds, custom);
		await ConvertsAsync(builds, custom);
		await PacksAScriptAsync(builds);
		await TakesAScriptsTypesAsync(builds, custom);
		await MakesProgramsAsync(NewBuilds, output);

		// The program with the real devices is only compiled, never started.
		var real = new HostProject(Version, PackageFolder, Packages.DebugFolder);
		ImmutableArray<PackageDto> listed = [new() { Id = GlobalId, Version = newest }];
		since = Stopwatch.GetTimestamp();
		var result = await new HostBuilder(real, Path.Combine(_Home, "cache"), CustomRoot, processes)
			.BuildAsync(listed, real.ContentHash(listed), CancellationToken.None).WaitAsync(_Patience);
		log.WriteLine($"First build of the program with the real device packages: {Stopwatch.GetElapsedTime(since).TotalSeconds:0.0} s");
		Assert.Empty(result.Errors);
		Assert.Equal($"{GlobalId}|{GlobalId}|{newest}", Assert.Single(await File.ReadAllLinesAsync(Path.Combine(result.Folder!, HostMain.ExtensionList))));

		CustomBuilds NewBuilds(Func<CancellationToken, Task<bool>>? hasNativeTools = null) => new(project, Path.Combine(_Home, "cache"), CustomRoot, Packages, custom, processes,
			static program => RunnerProcess.Start(program, [HostRequest.ProxyVerb], static _ => null), Path.Combine(_Home, "profiles"))
		{
			HasNativeTools = hasNativeTools ?? (static _ => Task.FromResult(false)),
		};

		static string[] Lines(string path)
		{
			using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
			return reader.ReadToEnd().Split('\n');
		}

		static string[] Files(string folder) => [..Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)];
	}

	/// <summary>
	/// The app imports a script by building it with SharpSticks.ScriptExport in place of SharpSticks.Editor. The script itself
	/// never has the export: it says so instead of starting its profile, also after an import.
	/// </summary>
	[Fact]
	public async Task AScript_IsImportedWithTheOtherLibrary_AndKeepsItsOwn()
	{
		Assert.SkipUnless(Environment.GetEnvironmentVariable("SHARPSTICKS_TEST_HOST") == "1", "Set SHARPSTICKS_TEST_HOST to 1 to build real programs.");
		await shared.PackAsync();
		Environment.SetEnvironmentVariable("NUGET_PACKAGES", shared.NuGetCache);
		var processes = new ScriptProcessRunner();
		var dotnet = processes.FindDotnet()!;

		var folder = Directory.CreateDirectory(Path.Combine(_Home, "published")).FullName;
		var name = $"fake-{Guid.NewGuid():N}"[..12];
		var script = Path.Combine(folder, name + ".cs");
		var code = Program.Replace("return SharpSticks.App.HostMain.Run<TestInput, TestOutput>(args, static () => CustomTypes.All);",
			"""
			SharpSticks.Console.ConsoleExtensions<TestInput, TestOutput>.BuildAndRunAsConsole(new()
			{
				Name = "Fake devices",
				Routes = [new AxisBinding(0, Axis.X).RouteTo(new OutputAxisBinding(1, Axis.X), modifier: new Half())],
				CustomTypes = CustomTypes.All,
			});
			""") +
			"""

			[DeriveConfig("script.half")]
			internal sealed record Half : IAxisModifier
			{
				public void FillDevices(ICollection<int> deviceIds)
				{
				}

				public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
					where TInputDevice : JoystickDevice => new Runtime();

				private sealed class Runtime : IRuntimeAxisModifier
				{
					public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update) => input * 0.5;
				}
			}

			""";
		await File.WriteAllTextAsync(script, $"#:property RestoreAdditionalProjectSources=\"{shared.Folder.Replace(@"\", @"\\")}\"\n{ScriptPackages.Line("SharpSticks.Editor", Version)}\n{code}");

		// The user has built it, and everything of that build is the same after an import.
		await RefusesAsync(dotnet, "run", script, "--", "export");
		var own = OperatingSystem.IsWindows() ? Path.GetTempPath() : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
		var built = Assert.Single(Directory.GetDirectories(Path.Combine(own, "dotnet", "runfile"), name + "-*"));
		var before = Files(built, folder);
		await ImportAsync();
		Assert.Equal(before, Files(built, folder));
		await RefusesAsync(dotnet, "run", script, "--", "export");
		await RefusesAsync(dotnet, "run", "--no-build", script, "--", "export");

		var program = await PublishAsync();
		await RefusesAsync(program, "export", "-");
		log.WriteLine($"A published script: {new FileInfo(program).Length:N0} bytes");

		// Old versions, and the library as a project. Neither is ever restored or built.
		foreach (var old in (string[])
		         [
			         "#:package SharpSticks.Editor@0.1.0-preview.3\n#:package SharpSticks.OutputAbstractions@0.1.0-preview.3\n",
			         $"#:project {Path.Combine(RepositoryFolder.Path, "src", "Editor", "Editor.csproj")}\n",
		         ])
		{
			await File.WriteAllTextAsync(script, old + code);
			await ImportAsync();
			Assert.Equal(old + code, await File.ReadAllTextAsync(script));
		}

		// Something brings the library back that could start the profile.
		await File.WriteAllTextAsync(Path.Combine(folder, "Directory.Build.targets"),
			$"""<Project><ItemGroup><PackageReference Include="SharpSticks.Console" Version="{Version}" ExcludeAssets="compile;build;buildTransitive"/></ItemGroup></Project>""");
		var refused = await Assert.ThrowsAsync<ProfileException>(ImportAsync);
		log.WriteLine(refused.Message);
		Assert.Equal("script.library", refused.Problems[0].Code);

		async Task ImportAsync()
		{
			var since = Stopwatch.GetTimestamp();
			var text = await new ScriptImporter(processes, new(shared.NuGetCache, Version) { FolderOf = new PackageFiles(shared.Folder, shared.NuGetCache).FolderOf })
				.ExportAsync(script, null, static (_, _) => { }, CancellationToken.None).WaitAsync(_Patience);
			log.WriteLine($"An import: {Stopwatch.GetElapsedTime(since).TotalSeconds:0.0} s");
			var document = ProfileJson.Parse(text);
			Assert.Equal("Fake devices", document.Name);
			Assert.Equal("script.half", Assert.IsType<CustomModifierDto>(Assert.IsType<AxisRouteDto>(Assert.Single(document.Routes!.Value)).Modifier).Type);
		}

		// Stopped if it starts its profile all the same.
		async Task RefusesAsync(string file, params ImmutableArray<string> arguments)
		{
			var result = await processes.RunAsync(new() { File = file, Arguments = arguments, Folder = folder, Timeout = _Patience, StopWhen = ScriptImporter.IsRunningMessage }, CancellationToken.None);
			Assert.Equal((ScriptProcessEnd.Exited, 1), (result.End, result.ExitCode));
			Assert.Contains("This program can't export its setup. Import the script in the SharpSticks editor.", result.Errors);
			Assert.False(File.Exists(Path.Combine(_Home, "output.txt")));
		}

		async Task<string> PublishAsync()
		{
			var target = Path.Combine(_Home, "program");
			var result = await processes.RunAsync(new()
			{
				File = dotnet, Folder = folder, Timeout = _Patience, Arguments = ["publish", script, "--nologo", "-tl:off", "-p:UseSharedCompilation=false", "-o", target],
			}, CancellationToken.None);
			Assert.True(result.ExitCode == 0, string.Join(Environment.NewLine, result.Output.TakeLast(15)));
			return Path.Combine(target, name + (OperatingSystem.IsWindows() ? ".exe" : string.Empty));
		}

		static string[] Files(params string[] folders) =>
		[
			..folders.SelectMany(static folder => new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
				.Select(static file => $"{file.FullName} {file.Length} {file.LastWriteTimeUtc:O}").Order(StringComparer.Ordinal),
		];
	}

	private static LoadedProfile Uses(string type, params ImmutableArray<PackageDto> packages) => LoadedProfile.FromDocument(
		ProfileJson.Parse(Json(AxisRoute(extra: $$""", "modifier": { "kind": "custom", "type": "{{type}}", "package": "{{packages[0].Id}}", "values": {} }"""))) with { Packages = packages });

	private static async Task<double> AtOneFifthAsync(CustomBuilds builds, LoadedProfile profile)
	{
		var prepared = ModifierSimulator.Prepare(profile, ((AxisRouteDto)profile.Document.Routes!.Value[0]).Modifier!);
		var modifier = await builds.OpenAsync(prepared, ModifierListener.None, CancellationToken.None).WaitAsync(_Patience);
		try
		{
			return Math.Round((await modifier.StepAsync(new() { Value = 0.2 }, 4, CancellationToken.None).WaitAsync(_Patience)).Output, 6);
		}
		finally
		{
			modifier.Close();
		}
	}

	/// <summary>A second package, whose code uses the release of the first, and versions of it side by side.</summary>
	private async Task FollowsAsync(CustomBuilds builds, CustomCode custom)
	{
		var folder = custom.Create(SecondId).Folder;
		await ReplaceAsync(Path.Combine(folder, CustomCodeTemplate.CentralVersionsFile), "    <PackageVersion Include=\"xunit.v3\"",
			$"    <PackageVersion Include=\"{GlobalId}\" Version=\"1.0.0\" />\n    <PackageVersion Include=\"xunit.v3\"");
		await ReplaceAsync(CustomCode.ProjectOf(folder), "    <PackageReference Include=\"SharpSticks.Profiles\" />",
			$"    <PackageReference Include=\"SharpSticks.Profiles\" />\n    <PackageReference Include=\"{GlobalId}\" />");
		var file = Path.Combine(folder, "Extensions", "Halves.cs");
		await File.WriteAllTextAsync(file,
			"""
			namespace Second.Extensions;

			/// <summary>Steps of the other package, and then a part of that.</summary>
			[DeriveConfig("second.halves")]
			public sealed record Halves : IAxisModifier
			{
				public void FillDevices(ICollection<int> deviceIds)
				{
				}

				public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
					where TInputDevice : JoystickDevice =>
					new Runtime(new Globals.Extensions.Steps { Count = 5 }.CreateModifierRuntimeContext(context));

				private sealed class Runtime(IRuntimeAxisModifier steps) : IRuntimeAxisModifier
				{
					public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update) =>
						steps.Apply(input, frame, applyMode) * 0.5;
				}
			}

			""");

		// It goes with a debug version of the first, which counts as older than the release it asks for.
		var follows = new PackageDto { Id = SecondId, Version = PackageDto.NothingBuilt, Follow = true };
		var since = Stopwatch.GetTimestamp();
		var state = await builds.BuildAsync(Uses("second.halves", follows), CancellationToken.None).WaitAsync(_Patience);
		log.WriteLine($"The first build of another package: {Stopwatch.GetElapsedTime(since).TotalSeconds:0.0} s");
		Assert.Equal([GlobalId, SecondId], state.Loaded!.Packages.Select(static package => package.Id));
		var first = Uses("second.halves", Assert.Single(state.Moved));
		Assert.Equal("1.0.0-debug.1", first.Document.Packages!.Value[0].Version);
		Assert.Equal(0.1, await AtOneFifthAsync(builds, first));

		// Other code is only used after a reload, and the old version is still there for who names it.
		await ReplaceAsync(file, "* 0.5", "* 0.25");
		builds.Get(first);
		Assert.True(SpinWait.SpinUntil(() => builds.Get(first).IsStale, _Patience));
		Assert.Equal(0.1, await AtOneFifthAsync(builds, first));
		var second = Uses("second.halves", Assert.Single((await builds.ReloadAsync(first, CancellationToken.None).WaitAsync(_Patience)).Moved));
		Assert.Equal("1.0.0-debug.2", second.Document.Packages!.Value[0].Version);
		Assert.Equal(0.05, await AtOneFifthAsync(builds, second));
		var pinned = Uses("second.halves", new PackageDto { Id = SecondId, Version = "1.0.0-debug.1" });
		Assert.Empty(await builds.ValidateAsync(pinned, CancellationToken.None).WaitAsync(_Patience));
		Assert.Equal(0.1, await AtOneFifthAsync(builds, pinned));

		// NuGet keeps what it has seen. An emptied folder must not bring the old code back under a new number.
		Directory.Delete(Packages.DebugFolder, recursive: true);
		await ReplaceAsync(file, "* 0.25", "* 0.75");
		var third = Uses("second.halves", Assert.Single((await builds.ReloadAsync(second, CancellationToken.None).WaitAsync(_Patience)).Moved));
		Assert.Equal("1.0.0-debug.3", third.Document.Packages!.Value[0].Version);
		Assert.Equal(0.15, await AtOneFifthAsync(builds, third));
	}

	/// <summary>A folder from before the user's code was a package.</summary>
	private static async Task ConvertsAsync(CustomBuilds builds, CustomCode custom)
	{
		var created = custom.Create("Old.Extensions");
		var folder = Path.Combine(Path.GetDirectoryName(created.Folder)!, "old-2");
		Directory.Move(created.Folder, folder);
		await ReplaceAsync(CustomCode.ProjectOf(folder), "<PackageId>Old.Extensions</PackageId>", string.Empty);
		await ReplaceAsync(CustomCode.ProjectOf(folder), "<Version>1.0.0</Version>", string.Empty);
		Assert.True(custom.Solutions().Single(static solution => solution.Id == "Old.Extensions").IsOld);

		var before = custom.ReadProject(folder);
		var solution = custom.Convert(folder, "Old.Extensions");
		var version = await ((IExtensionPackages)builds).BuildAsync("Old.Extensions", CancellationToken.None).WaitAsync(_Patience);
		custom.FinishConversion(solution, null);
		Assert.NotEqual(before, custom.ReadProject(folder));

		var profile = Uses("old.chord", new PackageDto { Id = "Old.Extensions", Version = version, Follow = true });
		var state = await builds.BuildAsync(profile, CancellationToken.None).WaitAsync(_Patience);
		Assert.NotNull(state.Kinds.Find("old.chord", "Old.Extensions"));
	}

	/// <summary>A package of a single file, whose classes nobody has made public.</summary>
	private async Task PacksAScriptAsync(CustomBuilds builds)
	{
		var folder = Directory.CreateDirectory(Path.Combine(_Home, "my scripts")).FullName;
		var path = Path.Combine(folder, "half-way.cs");
		await File.WriteAllTextAsync(Path.Combine(folder, "NuGet.Config"),
			$"""<configuration><packageSources><clear /><add key="local" value="{PackageFolder}" /><add key="nuget.org" value="https://api.nuget.org/v3/index.json" /></packageSources></configuration>""");
		const string Code =
			$$"""
			#:package SharpSticks.Generators@{{Version}}
			#:package SharpSticks.Profiles@{{Version}}
			#:property LangVersion=preview

			using SharpSticks.InputAbstractions;

			/// <summary>A part of the axis.</summary>
			[DeriveConfig("script.half")]
			sealed record Half : IAxisModifier
			{
				public void FillDevices(ICollection<int> deviceIds)
				{
				}

				public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
					where TInputDevice : JoystickDevice => new Runtime();

				private sealed class Runtime : IRuntimeAxisModifier
				{
					public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update) => input * 0.5;
				}
			}

			""";
		await File.WriteAllTextAsync(path, Code);
		var before = Directory.GetFileSystemEntries(folder);
		var packages = (IExtensionPackages)builds;
		var since = Stopwatch.GetTimestamp();
		Assert.Equal("1.0.1", await packages.PackScriptAsync("HalfWay", path, CancellationToken.None).WaitAsync(_Patience));
		log.WriteLine($"A package of a script: {Stopwatch.GetElapsedTime(since).TotalSeconds:0.0} s");
		Assert.Equal(before, Directory.GetFileSystemEntries(folder));
		Assert.Equal("Packed from half-way.cs.", packages.AboutOf("HalfWay", "1.0.1")!.About);
		Assert.Equal("script.half", Assert.Single(packages.OffersOf("HalfWay", "1.0.1")!.Value).Type);
		Assert.Equal(0.1, await AtOneFifthAsync(builds, Uses("script.half", new PackageDto { Id = "HalfWay", Version = "1.0.1" })));

		await ReplaceAsync(path, "* 0.5", "* 0.25");
		Assert.Equal("1.0.2", await packages.PackScriptAsync("HalfWay", null, CancellationToken.None).WaitAsync(_Patience));
		Assert.Equal(0.05, await AtOneFifthAsync(builds, Uses("script.half", new PackageDto { Id = "HalfWay", Version = "1.0.2" })));

		await File.AppendAllTextAsync(path, "\ninternal class Broken { int X => nope; }\n");
		Assert.Contains("half-way.cs", (await Assert.ThrowsAsync<ProfileException>(() => packages.PackScriptAsync("HalfWay", null, CancellationToken.None).WaitAsync(_Patience))).Message);
		await File.WriteAllTextAsync(path, Code.Replace("/// <summary>", "Console.WriteLine();\n/// <summary>"));
		Assert.Contains("main program", (await Assert.ThrowsAsync<ProfileException>(() => packages.PackScriptAsync("HalfWay", null, CancellationToken.None).WaitAsync(_Patience))).Message);
	}

	/// <summary>The types that a script declares, with names that only a script can use without a using directive.</summary>
	private async Task TakesAScriptsTypesAsync(CustomBuilds builds, CustomCode custom)
	{
		var example = await File.ReadAllTextAsync(Path.Combine(RepositoryFolder.Path, "src", "App", "CustomCodeFiles", "Smooth.cs"));
		var path = Path.Combine(_Home, "with types.cs");
		await File.WriteAllTextAsync(path,
			"#!/usr/bin/env dotnet\n#:package SharpSticks.Editor@1.0.0\nusing System.Numerics;\nBuildAndRunAsConsole(new() { Name = \"class A {\" });\n"
			+ example.Replace("namespace Globals.Extensions;", string.Empty).Replace("globals.smooth", "script.smooth").Replace("public sealed record Smooth", "sealed record Smooth")
			+ "static class Unused { static OutputAxisBinding Target => new(1, Axis.X); static AxisCurve Curve => new() { Exponent = 2 }; }\n");
		var solution = custom.CreateFrom("Script.Extensions", ScriptClasses.Read(path, await File.ReadAllTextAsync(path))!, isCopy: false);
		var version = await ((IExtensionPackages)builds).BuildAsync(solution.Id, CancellationToken.None).WaitAsync(_Patience);
		var state = await builds.BuildAsync(Uses("script.smooth", new PackageDto { Id = solution.Id, Version = version, Follow = true }), CancellationToken.None).WaitAsync(_Patience);
		Assert.NotNull(state.Kinds.Find("script.smooth", solution.Id));
	}

	/// <summary>A program with a profile in it, first a normal one, and then a native one if this PC can make it.</summary>
	private async Task MakesProgramsAsync(Func<Func<CancellationToken, Task<bool>>?, CustomBuilds> newBuilds, string output)
	{
		var isNativePossible = await new BuildTools(new ScriptProcessRunner()).HasNativeAsync(CancellationToken.None);
		log.WriteLine($"This PC can compile ahead of time: {isNativePossible}");
		foreach (var isNative in (bool[])(isNativePossible ? [false, true] : [false]))
		{
			using var builds = newBuilds(_ => Task.FromResult(isNative));
			var path = Path.Combine(_Home, $"version-{isNative}.sharpsticks.json");
			await File.WriteAllTextAsync(path, Json(AxisRoute(extra: """, "modifier": { "kind": "custom", "type": "script.half", "package": "HalfWay", "values": {} }"""))
				.Replace("Test profile", $"Native {isNative}"));
			var profile = LoadedProfile.FromDocument(LoadedProfile.Load(path).Document with { Packages = [new() { Id = "HalfWay", Version = "1.0.2" }] });
			await File.WriteAllTextAsync(path, ProfileJson.Write(profile.Document));

			var since = Stopwatch.GetTimestamp();
			var program = await builds.MakeProgramAsync(profile, "1", false, CancellationToken.None).WaitAsync(_Patience);
			log.WriteLine($"A program of a version, native {program.About.IsNative}: {Stopwatch.GetElapsedTime(since).TotalSeconds:0.0} s, {program.Size() / 1e6:0.0} MB");
			Assert.Equal(isNative, program.About.IsNative);
			// The one for all profiles is in it too.
			Assert.Equal(program.About.Packages.Select(static package => $"{package.Id}.{package.Version}.zip".ToLowerInvariant()).Order(StringComparer.Ordinal),
				Directory.GetFiles(Path.Combine(program.Folder, ProgramShelf.SourceFolder)).Select(Path.GetFileName).Order(StringComparer.Ordinal));
			Assert.Contains(program.About.Packages, static package => package.Id == "HalfWay");

			File.Delete(output);
			string? failure = null;
			HostProgram? started = null;
			await using var supervisor = new ProfileSupervisor(command =>
			{
				started = command.Host;
				return RunnerProcess.Start("not the app", command);
			}, null, builds);
			supervisor.Failed += (_, text) => failure = text;
			supervisor.ApplyFailed += (_, text) => failure = text;
			since = Stopwatch.GetTimestamp();
			await supervisor.SwitchToAsync(new(path, "Version", IsReadable: true)).WaitAsync(_Patience);
			log.WriteLine($"Until the profile runs in it: {Stopwatch.GetElapsedTime(since).TotalMilliseconds:0} ms");
			Assert.Null(failure);
			Assert.Equal(program.Path, started!.File);
			// The axis stands at 0.7, and the script takes a quarter of that.
			Assert.True(SpinWait.SpinUntil(() => File.Exists(output) && Text().Contains("X 0.175"), FromSeconds(10)), $"The output got: {(File.Exists(output) ? Text() : "nothing")}");

			// The next state is only in the file, and the same process takes it.
			started = null;
			await File.WriteAllTextAsync(path, ProfileJson.Write(profile.Document with
			{
				Routes = [..profile.Document.Routes!.Value, ..ProfileJson.Parse(Json(AxisRoute("second", target: "y"))).Routes!.Value],
			}));
			await supervisor.SwitchToAsync(new(path, "Version", IsReadable: true)).WaitAsync(_Patience);
			Assert.True(SpinWait.SpinUntil(() => Text().Contains("Y 0.7"), FromSeconds(20)), $"The output got: {Text()}");
			Assert.Null(started);
			Assert.Null(failure);
			await supervisor.StopAsync().WaitAsync(_Patience);
			Assert.NotNull(Assert.Single(builds.Programs(profile.Document.Id), found => found.Key == program.Key).About.WorkedAt);
		}

		if (isNativePossible)
		{
			// A profile without any code, in a program that somebody starts by hand.
			using var builds = newBuilds(static _ => Task.FromResult(true));
			var program = await builds.MakeProgramAsync(Load(Json(AxisRoute())), "1", true, CancellationToken.None).WaitAsync(_Patience);
			log.WriteLine($"A program without code: {program.Size() / 1e6:0.0} MB");
			File.Delete(output);
			using var process = RunnerProcess.Start(new HostProgram(program.Path), [], static _ => null);
			try
			{
				Assert.Equal("The profile is running. Press Ctrl+C to stop.", await process.Output.ReadLineAsync().WaitAsync(FromSeconds(20)));
				Assert.True(SpinWait.SpinUntil(() => File.Exists(output) && Text().Contains("X 0.7"), FromSeconds(10)), $"The output got: {(File.Exists(output) ? Text() : "nothing")}");
			}
			finally
			{
				process.Kill();
				await process.WaitForExitAsync();
			}
		}

		string Text()
		{
			using var reader = new StreamReader(new FileStream(output, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
			return reader.ReadToEnd();
		}
	}

	private static async Task ReplaceAsync(string file, string old, string text)
	{
		var all = await File.ReadAllTextAsync(file);
		Assert.Contains(old, all);
		await File.WriteAllTextAsync(file, all.Replace(old, text));
	}

	/// <summary>A modifier of the example code lives in the program, until the changed code is loaded.</summary>
	private async Task KeepsModifiersAsync(CustomBuilds builds, LoadedProfile loaded, string folder)
	{
		var failures = new System.Collections.Concurrent.BlockingCollection<ModifierFailure>();
		var lines = new System.Collections.Concurrent.BlockingCollection<string>();
		var listener = new ModifierListener { Failed = failures.Add, Wrote = lines.Add };
		var modifier = await builds.OpenAsync(Prepare(""), listener, CancellationToken.None).WaitAsync(_Patience);
		var empty = Load(Json());
		var axis = await builds.OpenAsync(ModifierSimulator.PrepareSource(empty, JsonSerializer.Deserialize($$"""
			{ "type": "globals.buttonAxis", "package": "{{GlobalId}}", "settings": { "left": { "kind": "button", "device": "stick", "button": 1 }, "right": { "kind": "button", "device": "stick", "button": 2 }, "rampMs": 100 } }
			""", ProfileJsonContext.Default.ComputedSourceDto)!), listener, CancellationToken.None).WaitAsync(_Patience);
		var chord = await builds.OpenAsync(ModifierSimulator.PrepareAction(empty, JsonSerializer.Deserialize($$"""
			{ "kind": "custom", "type": "globals.chord", "package": "{{GlobalId}}", "values": { "buttons": [ { "kind": "outputButton", "output": "vjoy", "button": 1 }, { "kind": "outputButton", "output": "vjoy", "button": 2 } ] } }
			""", ProfileJsonContext.Default.MacroActionDto)!), listener, CancellationToken.None).WaitAsync(_Patience);
		Assert.True(axis.IsContinuous);
		Assert.Equal(0.25, await MoveAsync(1));
		Assert.Equal(0.5, await MoveAsync(1));
		var pressed = await chord.StepAsync(new() { Run = true }, 4, CancellationToken.None).WaitAsync(_Patience);
		Assert.Equal([1, 2], pressed.Sent.Cast<PressDto>().Select(static sent => sent.Button).Order());
		Assert.False(pressed.IsRunning);

		var at = Stopwatch.GetTimestamp();
		Assert.Equal([-1, 0, 1], await SweepAsync());
		Assert.Equal(0.25, (await StepAsync(0, 0.25)).Output, 6);
		log.WriteLine($"A sweep and a step: {Stopwatch.GetElapsedTime(at).TotalMilliseconds:0.0} ms");
		Assert.Equal([-0.75, 0.25, 1], await SweepAsync());
		at = Stopwatch.GetTimestamp();
		for (var step = 0; step < 100; step++)
		{
			await StepAsync(0, 0);
		}

		log.WriteLine($"100 more steps: {Stopwatch.GetElapsedTime(at).TotalMilliseconds:0} ms");
		Assert.Equal(SimulatedState.Kept, await modifier.SetAsync(Prepare(""", "stickCurve": { "kind": "curve", "max": 0.5 } """), CancellationToken.None));
		Assert.Equal([-0.25, 0.25, 0.75], await SweepAsync());

		// Saved and built, but not loaded.
		var file = Path.Combine(folder, "MouseAssist.cs");
		var text = await File.ReadAllTextAsync(file);
		const string start = "var stick = Math.Clamp(";
		Assert.Contains(start, text);
		text = text.Replace(start, "Console.WriteLine($\"at {input}\");\n\t\t\tif (input == 0.5)\n\t\t\t{\n\t\t\t\tthrow new InvalidOperationException(\"Not a half\");\n\t\t\t}\n\n\t\t\t" + start);
		await File.WriteAllTextAsync(file, text);
		builds.Get(loaded);
		Assert.True(SpinWait.SpinUntil(() => builds.Get(loaded).IsStale, _Patience));
		Assert.Equal(0.25, (await StepAsync(0.5, -0.25)).Output, 6);
		Assert.Empty(lines);

		await builds.ReloadAsync(loaded, CancellationToken.None).WaitAsync(_Patience);
		Assert.Equal((1, 1, 1), (modifier.Reloads, axis.Reloads, chord.Reloads));
		Assert.Equal(-0.25, await MoveAsync(0));
		axis.Close();
		chord.Close();
		Assert.Equal(0.05, (await StepAsync(0.1, 0)).Output, 6);
		Assert.True(lines.TryTake(out var line, _Patience));
		Assert.Equal("at 0.1", line);
		await Assert.ThrowsAsync<ProfileException>(() => StepAsync(0.5, 0));
		Assert.True(failures.TryTake(out var failure, _Patience));
		Assert.Equal((ModifierFailure.ThrownCode, "System.InvalidOperationException", "Not a half", "globals.extensions/Extensions/MouseAssist.cs"),
			(failure.Code, failure.Exception, failure.Message, failure.File));
		Assert.Equal((await File.ReadAllLinesAsync(file)).Index().Single(static entry => entry.Item.Contains("Not a half")).Index + 1, failure.Line);
		Assert.Equal(SimulatedState.Lost, await modifier.SetAsync(Prepare(""), CancellationToken.None));
		Assert.Null(modifier.Failure);
		modifier.Close();

		// Button 1 is left, and 2 is right.
		async Task<double> MoveAsync(int right) => Math.Round((await axis.StepAsync(new()
		{
			Settings = ImmutableSortedDictionary<string, double>.Empty.Add("right", right).Add("left", 1 - right),
		}, 25, CancellationToken.None).WaitAsync(_Patience)).Output, 6);

		LoadedProfile Prepare(string values)
		{
			var profile = Load(Json(AxisRoute(extra: $$"""
				, "modifier": { "kind": "custom", "type": "globals.mouseAssist", "package": "{{GlobalId}}", "values": { "mouseDelta": { "kind": "mouseAxis", "axis": "x", "mode": "delta" }{{values}} } }
				""")));
			return ModifierSimulator.Prepare(profile, ((AxisRouteDto)profile.Document.Routes!.Value[0]).Modifier!);
		}

		Task<SimulatedStep> StepAsync(double value, double mouse) => modifier.StepAsync(new()
		{
			Value = value, Settings = ImmutableSortedDictionary<string, double>.Empty.Add("mouseDelta", mouse),
		}, 4, CancellationToken.None).WaitAsync(_Patience);

		async Task<ImmutableArray<double>> SweepAsync() => [..(await modifier.SweepAsync(-1, 1, 3, CancellationToken.None).WaitAsync(_Patience)).Select(static value => Math.Round(value, 6))];
	}

	/// <summary>
	/// The scripts among the examples, against the library as it is now, or an update would break the scripts that people have.
	/// They are only built. A script is taken as it was committed: somebody can be at work on one.
	/// </summary>
	/// <remarks>Their generated names come from the devices of this PC. A script for a device that isn't connected can't be built, so the log only names it.</remarks>
	[Fact]
	public async Task TheExampleScripts_AreBuiltWithoutAWarning()
	{
		Assert.SkipUnless(Environment.GetEnvironmentVariable("SHARPSTICKS_TEST_HOST") == "1", "Set SHARPSTICKS_TEST_HOST to 1 to build real programs.");
		await shared.PackAsync();
		Environment.SetEnvironmentVariable("NUGET_PACKAGES", shared.NuGetCache);
		var processes = new ScriptProcessRunner();
		var dotnet = processes.FindDotnet()!;

		var scripts = await GitAsync("ls-files", "examples/*.cs");
		Assert.NotEmpty(scripts);
		var complaints = new string?[scripts.Length];
		var isChecked = new bool[scripts.Length];
		// The first one alone: it fills NuGet's folder, and the others don't all unpack the same.
		await BuildAsync(0);
		await Parallel.ForEachAsync(Enumerable.Range(1, scripts.Length - 1), new ParallelOptions { MaxDegreeOfParallelism = 3 }, async (index, _) => await BuildAsync(index));
		Assert.True(complaints.All(static complaint => complaint is null), string.Join("\n\n", complaints.OfType<string>()));
		Assert.Contains(true, isChecked);

		async Task BuildAsync(int index)
		{
			var script = scripts[index];
			var lines = (await GitAsync("show", $"HEAD:{script}")).Select(static line =>
				line.StartsWith("#:package SharpSticks.", StringComparison.Ordinal) ? $"{line[..line.IndexOf('@')]}@{Version}"
				: line.StartsWith("#:project ", StringComparison.Ordinal) ? $"#:package SharpSticks.{Path.GetFileNameWithoutExtension(line)}@{Version}"
				: line).ToList();
			// Behind a first line for the shell, which has to stay the first one. A value in quotes has escapes, as in C#.
			lines.Insert(lines[0].StartsWith("#!", StringComparison.Ordinal) ? 1 : 0, $"#:property RestoreAdditionalProjectSources=\"{shared.Folder.Replace(@"\", @"\\")}\"");
			var folder = Directory.CreateDirectory(Path.Combine(_Home, Path.GetFileNameWithoutExtension(script))).FullName;
			var file = Path.Combine(folder, Path.GetFileName(script));
			await File.WriteAllLinesAsync(file, lines);

			var since = Stopwatch.GetTimestamp();
			// Without -nodeReuse, which makes the SDK take the script for a project file. The runner's environment says the same.
			var result = await processes.RunAsync(new() { File = dotnet, Folder = folder, Timeout = _Patience, Arguments = ["build", file, "-v:q", "-tl:off"] }, CancellationToken.None);
			log.WriteLine($"{script}: {Stopwatch.GetElapsedTime(since).TotalSeconds:0.0} s, exit code {result.ExitCode}");
			var said = result.Output.Concat(result.Errors).Where(static line => line.Contains("warning ") || line.Contains("error")).Distinct().ToArray();
			if (said.FirstOrDefault(static line => line.Contains("error CS0117: 'Devices.DeviceNames'")) is { } missing)
			{
				log.WriteLine($"{script} was not checked, because its device is not connected: {missing}");
			}
			else if (said.Length > 0 || result.ExitCode != 0)
			{
				complaints[index] = $"{script}:\n{string.Join("\n", said.Length > 0 ? said : [..result.Output.TakeLast(15), ..result.Errors.TakeLast(15)])}";
			}
			else
			{
				isChecked[index] = true;
			}
		}

		async Task<ImmutableArray<string>> GitAsync(params ImmutableArray<string> arguments)
		{
			var result = await processes.RunAsync(new() { File = "git", Folder = RepositoryFolder.Path, Timeout = _Patience, Arguments = arguments }, CancellationToken.None);
			Assert.True(result.ExitCode == 0, string.Join(Environment.NewLine, result.Errors));
			return result.Output;
		}
	}
}
