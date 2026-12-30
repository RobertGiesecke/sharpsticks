using System.Diagnostics;
using System.Text.Json;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>
/// The app's build with the real SDK and the real NuGet, for profiles whose extension is missing at first. All folders are in a
/// temporary one, the devices are made up, and no profile runs.
/// </summary>
/// <remarks>It takes minutes and downloads packages, so it only runs if SHARPSTICKS_TEST_HOST is 1.</remarks>
[Collection(nameof(RealBuildCollection))]
public sealed class RealExtensionTests(ITestOutputHelper log, RealHostPackages shared) : IDisposable
{
	private const string Version = RealHostPackages.Version;
	private static readonly TimeSpan _Patience = FromMinutes(6);

	// A space and other characters that a user's folder can have.
	private readonly string _Home = Path.Combine(Path.GetTempPath(), $"sharpsticks file ü {Guid.NewGuid():N}"[..30]);

	private string CustomRoot => Path.Combine(_Home, "custom");

	// The extension is packed into these, so no other test may use them.
	private string PackageFolder => Path.Combine(_Home, "packages");
	private string NuGetCache => Path.Combine(_Home, "nuget");
	private PackageFiles Packages => new(PackageFolder, NuGetCache);

	/// <summary>The programs of the test were only just ended.</summary>
	public void Dispose() => TestFolder.Delete(_Home, Patience.Short);

	/// <summary>The program that the app would start with real devices, but with made-up ones. It is only asked about its types here.</summary>
	private const string Program =
		"""
		using System.Collections.Immutable;
		using System.Diagnostics.CodeAnalysis;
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
				throw new InvalidOperationException("Nothing runs here.");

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

	/// <summary>
	/// Two profiles that somebody else has made need an extension that is nowhere. Its files come in through "From a file…":
	/// for one profile in another version than it names, and for the other one in that version. NuGet says itself what is missing.
	/// </summary>
	[Fact]
	public async Task TheFileOfAMissingExtension_IsBuilt()
	{
		Assert.SkipUnless(Environment.GetEnvironmentVariable("SHARPSTICKS_TEST_HOST") == "1", "Set SHARPSTICKS_TEST_HOST to 1 to build real programs.");
		await shared.PackAsync();
		var library = Directory.GetFiles(shared.Folder, "*.nupkg");
		Directory.CreateDirectory(PackageFolder);
		foreach (var file in library)
		{
			File.Copy(file, Path.Combine(PackageFolder, Path.GetFileName(file)));
		}

		Environment.SetEnvironmentVariable("NUGET_PACKAGES", NuGetCache);
		var processes = new ScriptProcessRunner();

		// Nobody can have put this one on nuget.org.
		var id = $"Nowhere.X{Guid.NewGuid():N}"[..20];
		var (half, quarter) = await MakeAsync(processes, id);

		// The user's PC: only the library is in the folder with packages.
		var home = Path.Combine(_Home, "user");
		var files = new PackageFiles(Path.Combine(home, "packages"), NuGetCache);
		files.EnsureFolders();
		foreach (var file in library)
		{
			File.Copy(file, Path.Combine(files.Folder, Path.GetFileName(file)));
		}

		var custom = new CustomCode(Path.Combine(home, "custom"), Version, static () => [], static (_, _) => { });
		var project = new HostProject(Version, files.Folder, files.DebugFolder) { DevicePackages = ["SharpSticks.OutputAbstractions"], Program = Program };
		using var builds = new CustomBuilds(project, Path.Combine(home, "cache"), Path.Combine(home, "custom"), files, custom, processes,
			static program => RunnerProcess.Start(program, [HostRequest.ProxyVerb], static _ => null), Path.Combine(home, "profiles"));
		var store = new ProfileStore(new(Path.Combine(home, "profiles")), static () => null);
		var given = ProfileJson.Write(Uses("nowhere.part", new PackageDto { Id = id, Version = "1.0.2" }).Document);
		store.Create("Other", given.Replace("\"id\": \"test\"", "\"id\": \"other\""));
		store.Create("Same", given.Replace("\"id\": \"test\"", "\"id\": \"same\""));
		using var session = new EditorSession(store, "secret") { Services = new() { Custom = custom, Builds = builds }, Parts = new PartText() };
		session.Handle(EditorHello.Text);
		Assert.False(files.IsCached(id, "1.0.2") || files.IsCached(id, "1.0.3"));

		// NuGet knows no version of it.
		Assert.Equal("agree", Row("other").State);
		Agree("other", "1.0.2");
		await UntilAsync("other", "failed");
		Assert.Equal($"{id} 1.0.2 is neither on this PC nor on nuget.org.", Row("other").Error);

		var check = AskFor("other", "checkFile", quarter);
		Assert.Equal((null, "1.0.3", false), (check.GetProperty("problem").GetString(), check.GetProperty("version").GetString(), check.GetProperty("isListed").GetBoolean()));
		AskFor("other", "addFile", quarter, "1.0.3");
		Assert.Equal(("1.0.3", "agree"), (Row("other").Version, Row("other").State));
		Agree("other", "1.0.3");
		await UntilAsync("other", "ok");
		Assert.Equal(0.05, await AtOneFifthAsync(builds, With("1.0.3")));

		// Now it knows one, but not the one that the profile names.
		Ask($$"""{ "type": "kinds.get", "id": 3, "profile": "same", "retry": true }""");
		await UntilAsync("same", "failed");
		Assert.Equal($"{id} 1.0.2 is neither on this PC nor on nuget.org.", Row("same").Error);
		var before = store.Read("same");
		Assert.True(AskFor("same", "checkFile", half).GetProperty("isListed").GetBoolean());
		AskFor("same", "addFile", half, "1.0.2");
		await UntilAsync("same", "ok");
		Assert.Equal(before, store.Read("same"));
		Assert.Equal(0.1, await AtOneFifthAsync(builds, With("1.0.2")));
		Assert.Equal(0.05, await AtOneFifthAsync(builds, With("1.0.3")));

		// The program with the real devices is only compiled, never started.
		var real = new HostProject(Version, files.Folder, files.DebugFolder);
		foreach (var version in (string[])["1.0.2", "1.0.3"])
		{
			ImmutableArray<PackageDto> listed = [new() { Id = id, Version = version }];
			var result = await new HostBuilder(real, Path.Combine(home, "cache"), Path.Combine(home, "custom"), processes)
				.BuildAsync(listed, real.ContentHash(listed), CancellationToken.None).WaitAsync(_Patience);
			Assert.Empty(result.Errors);
			Assert.Equal($"{id}|{id}|{version}", Assert.Single(await File.ReadAllLinesAsync(Path.Combine(result.Folder!, HostMain.ExtensionList))));
		}

		// An edit that the list has made is only in the session, until the app stores it.
		LoadedProfile With(string version) => Uses("nowhere.part", new PackageDto { Id = id, Version = version });

		JsonElement Ask(string request)
		{
			using var document = JsonDocument.Parse(PartText.Handle(session, request));
			Assert.True(document.RootElement.GetProperty("type").GetString() == "reply", document.RootElement.GetRawText());
			return document.RootElement.Clone();
		}

		JsonElement AskFor(string profile, string type, string path, string? version = null) => Ask(
			$$"""{ "type": "extensions.{{type}}", "id": 1, "profile": "{{profile}}", "package": "{{id}}", "path": {{JsonSerializer.Serialize(path)}}{{(version is null ? null : $", \"version\": \"{version}\"")}} }""");

		void Agree(string profile, string version) => Ask($$"""{ "type": "packages.agree", "id": 2, "profile": "{{profile}}", "packages": [ { "id": "{{id}}", "version": "{{version}}" } ] }""");

		(string? State, string? Version, string? Error) Row(string profile)
		{
			var row = Assert.Single(Ask($$"""{ "type": "extensions.list", "id": 4, "profile": "{{profile}}" }""").GetProperty("extensions").EnumerateArray());
			return (row.GetProperty("state").GetString(), row.GetProperty("version").GetString(),
				row.GetProperty("errors").EnumerateArray().Select(static error => error.GetProperty("message").GetString()).FirstOrDefault());
		}

		// While it builds, the list says "ok" too, so the build itself is asked.
		async Task UntilAsync(string profile, string state)
		{
			var since = Stopwatch.GetTimestamp();
			JsonElement now;
			while ((now = Ask($$"""{ "type": "kinds.get", "id": 3, "profile": "{{profile}}" }""")).GetProperty("state").GetString() == "building" && Stopwatch.GetElapsedTime(since) < _Patience)
			{
				await Task.Delay(200, TestContext.Current.CancellationToken);
			}

			log.WriteLine($"{profile} is {state} after {Stopwatch.GetElapsedTime(since).TotalSeconds:0.0} s: {now.GetProperty("errors").GetRawText()}");
			Assert.Equal((state, state), (now.GetProperty("state").GetString(), Row(profile).State));
		}
	}

	/// <summary>Somebody packs an extension into a folder of their own. The user adds that folder in the settings, and then the extension.</summary>
	[Fact]
	public async Task AnExtensionInAnAddedFolder_IsOfferedAndBuilt()
	{
		Assert.SkipUnless(Environment.GetEnvironmentVariable("SHARPSTICKS_TEST_HOST") == "1", "Set SHARPSTICKS_TEST_HOST to 1 to build real programs.");
		await shared.PackAsync();
		var library = Directory.GetFiles(shared.Folder, "*.nupkg");
		Directory.CreateDirectory(PackageFolder);
		foreach (var file in library)
		{
			File.Copy(file, Path.Combine(PackageFolder, Path.GetFileName(file)));
		}

		Environment.SetEnvironmentVariable("NUGET_PACKAGES", NuGetCache);
		var processes = new ScriptProcessRunner();
		var id = $"Nowhere.X{Guid.NewGuid():N}"[..20];
		var added = Directory.CreateDirectory(Path.Combine(_Home, "a repository", "packages")).FullName;
		File.Copy((await MakeAsync(processes, id)).Half, Path.Combine(added, $"{id}.1.0.2.nupkg"));

		var home = Path.Combine(_Home, "user");
		var store = new ProfileStore(new(Path.Combine(home, "profiles")), static () => null);
		var files = new PackageFiles(Path.Combine(home, "packages"), NuGetCache) { Others = () => store.Settings.Current.PackageFolders };
		files.EnsureFolders();
		foreach (var file in library)
		{
			File.Copy(file, Path.Combine(files.Folder, Path.GetFileName(file)));
		}

		var custom = new CustomCode(Path.Combine(home, "custom"), Version, static () => [], static (_, _) => { });
		var project = new HostProject(Version, files.Folder, files.DebugFolder) { DevicePackages = ["SharpSticks.OutputAbstractions"], Program = Program, MoreFolders = () => files.FoundOthers };
		using var builds = new CustomBuilds(project, Path.Combine(home, "cache"), Path.Combine(home, "custom"), files, custom, processes,
			static program => RunnerProcess.Start(program, [HostRequest.ProxyVerb], static _ => null), Path.Combine(home, "profiles"));
		store.Create("Mine", Json(AxisRoute()));
		using var session = new EditorSession(store, "secret")
		{
			Services = new() { Custom = custom, Builds = builds, Settings = new SettingsForEditor(store.Settings, files.Folder, new(null, static () => [])) }, Parts = new PartText(),
		};
		session.Handle(EditorHello.Text);
		Assert.Empty(Offered());

		Ask($$"""{ "type": "settings.addFolder", "id": 1, "path": {{JsonSerializer.Serialize(added)}} }""");
		Assert.Equal([id], Offered());
		Ask($$"""{ "type": "extensions.add", "id": 2, "profile": "test", "scope": "profile", "package": "{{id}}", "version": "1.0.2" }""");
		Ask($$"""{ "type": "packages.agree", "id": 3, "profile": "test", "packages": [ { "id": "{{id}}", "version": "1.0.2" } ] }""");
		Assert.Equal(0.1, await AtOneFifthAsync(builds, Uses("nowhere.part", new PackageDto { Id = id, Version = "1.0.2" })));

		string[] Offered() => [..Ask("""{ "type": "extensions.list", "id": 4, "profile": "test" }""").GetProperty("available").EnumerateArray().Select(static row => row.GetProperty("package").GetString()!)];

		JsonElement Ask(string request)
		{
			using var document = JsonDocument.Parse(PartText.Handle(session, request));
			Assert.True(document.RootElement.GetProperty("type").GetString() == "reply", document.RootElement.GetRawText());
			return document.RootElement.Clone();
		}
	}

	/// <summary>Packs an extension on the PC of somebody else, in the versions 1.0.2 and 1.0.3.</summary>
	/// <returns>The files, with names that say nothing. The first one has half of an axis, and the second one a quarter.</returns>
	private async Task<(string Half, string Quarter)> MakeAsync(ScriptProcessRunner processes, string id)
	{
		var custom = new CustomCode(CustomRoot, Version, static () => [], static (_, _) => { });
		var folder = custom.Create(id).Folder;
		var code = Path.Combine(folder, "Extensions", "Part.cs");
		await File.WriteAllTextAsync(code,
			"""
			using SharpSticks.InputAbstractions;

			namespace Nowhere;

			/// <summary>A part of the axis.</summary>
			[DeriveConfig("nowhere.part")]
			public sealed record Part : IAxisModifier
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

			""");
		using var builds = new CustomBuilds(new(Version, PackageFolder, Packages.DebugFolder), Path.Combine(_Home, "cache"), CustomRoot, Packages, custom, processes,
			static program => RunnerProcess.Start(program, [HostRequest.ProxyVerb], static _ => null), Path.Combine(_Home, "profiles"));
		var given = Directory.CreateDirectory(Path.Combine(_Home, "given to me")).FullName;
		var half = await PackAsync("1.0.0", "1.0.2");
		await ReplaceAsync(code, "* 0.5", "* 0.25");
		return (half, await PackAsync("1.0.2", "1.0.3"));

		async Task<string> PackAsync(string before, string version)
		{
			await ReplaceAsync(CustomCode.ProjectOf(folder), $"<Version>{before}</Version>", $"<Version>{version}</Version>");
			Assert.Equal(version, await ((IExtensionPackages)builds).PackAsync(id, CancellationToken.None).WaitAsync(_Patience));
			var file = Path.Combine(given, $"for you ({version[^1]}).nupkg");
			File.Move(Packages.PathOf(id, version)!, file);
			return file;
		}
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

	private static async Task ReplaceAsync(string file, string old, string text)
	{
		var all = await File.ReadAllTextAsync(file);
		Assert.Contains(old, all);
		await File.WriteAllTextAsync(file, all.Replace(old, text));
	}
}
