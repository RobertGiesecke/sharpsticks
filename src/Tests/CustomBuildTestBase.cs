using System.Collections.Concurrent;
using System.IO.Pipes;
using SharpSticks.App;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>
/// The programs with the user's code, in folders of their own for each test. dotnet is replaced here, and the program that
/// answers is a thread of the test with the test's own custom types. <see cref="RealHostTests"/> has the real ones.
/// </summary>
public abstract class CustomBuildTestBase : IDisposable
{
	private protected const string Version = "1.2.3-test";
	private protected static readonly TimeSpan _Patience = Patience.Limit;

	private protected readonly string _Home = Path.Combine(Path.GetTempPath(), $"sharpsticks-builds-{Guid.NewGuid():N}");
	private protected readonly FakeSdk _Sdk = new();
	private protected readonly BlockingCollection<CustomBuildReport> _Reports = [];
	private protected readonly CustomCode _Custom;
	private protected readonly CustomBuilds _Builds;
	private protected Func<IRunnerProcess> _StartProxy = static () => new InProcessProxy(static () => CustomTypes.All);

	/// <summary>It stands still, so no program is ever too slow, however busy this PC is.</summary>
	private protected readonly ManualTimers _Answers = new();

	private protected int _Proxies;
	private protected bool _HasNativeTools;

	private protected CustomBuildTestBase()
	{
		_Custom = new(CustomRoot, Version, static () => [], static (_, _) => { });
		_Builds = NewBuilds();
		_Builds.Changed += _Reports.Add;
	}

	private protected string CustomRoot => Path.Combine(_Home, "custom");
	private protected string Cache => Path.Combine(_Home, "cache");
	private protected string PackageFolder => Path.Combine(_Home, "packages");
	private protected string DebugFolder => Path.Combine(PackageFolder, "dev");
	private protected string ProfileFolder => Path.Combine(_Home, "profiles");
	private protected PackageFiles Files => new(PackageFolder, Path.Combine(_Home, "nuget"));

	/// <summary>Read when <see cref="NewBuilds"/> makes them.</summary>
	private protected TimeSpan _ProgramDelay;

	private protected CustomBuilds NewBuilds(ICustomCode? custom = null)
	{
		var builds = new CustomBuilds(new(Version, PackageFolder, DebugFolder), Cache, CustomRoot, Files, custom ?? _Custom, _Sdk, _ =>
		{
			_Proxies++;
			return _StartProxy();
		}, ProfileFolder) { ProgramDelay = _ProgramDelay, HasNativeTools = _ => Task.FromResult(_HasNativeTools), Say = _Said.Enqueue, AnswerClock = _Answers };
		_AllBuilds.Add(builds);
		return builds;
	}

	private readonly List<CustomBuilds> _AllBuilds = [];
	private protected readonly System.Collections.Concurrent.ConcurrentQueue<string> _Said = new();

	private protected const string GlobalId = "Globals.Extensions";

	/// <summary>Creates code that every profile gets.</summary>
	/// <returns>Its folder.</returns>
	private protected string CreateGlobal()
	{
		var solution = _Custom.Create(GlobalId);
		_Builds.ChangeGlobal(static all => all.Add(new() { Id = GlobalId, Version = PackageDto.NothingBuilt, Follow = true }));
		return solution.Folder;
	}

	public void Dispose()
	{
		_AllBuilds.ForEach(static builds => builds.Dispose());
		// A build that nobody waited for would write the folder anew after it was deleted.
		Task.WhenAll(_AllBuilds.SelectMany(static builds => builds.RunningBuilds())).WaitAsync(_Patience).GetAwaiter().GetResult();
		// The program of a version can still be written.
		TestFolder.Delete(_Home, _Patience);
	}

	private protected static string CustomRoute(string type = "globals.steps", string values = """ "count": 2 """) =>
		AxisRoute(extra: $$""", "modifier": { "kind": "custom", "type": "{{type}}", "values": { {{values}} } }""");

	private protected static readonly LoadedProfile _Profile = Load(Json(CustomRoute()));

	private protected static LoadedProfile WithPackage(string version = "1.0.0") => Load(Json(AxisRoute()).Replace("\"name\": \"Test profile\",",
		$$"""
		"packages": [ { "id": "Contoso.Smooth", "version": "{{version}}" } ],
		"""));

	/// <summary>Waits for a report about this state. How many come before it depends on how fast this PC is.</summary>
	private protected CustomBuildReport NextReport(Func<CustomBuildState, bool> isIt)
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

	/// <summary>Waits for something that nobody tells.</summary>
	private protected static async Task Until(Func<bool> isDone)
	{
		for (var begin = TimeProvider.System.GetTimestamp(); !isDone() && TimeProvider.System.GetElapsedTime(begin) < _Patience;)
		{
			await Task.Delay(10, TestContext.Current.CancellationToken);
		}

		Assert.True(isDone());
	}

	/// <summary>Lets time pass until the question is over. The first word of a program is progress too, whenever it comes, so once may not be enough.</summary>
	private protected static Task PassUntilOver(ManualTimers clock, Task question) => Until(() =>
	{
		clock.Pass(FromSeconds(2));
		return question.IsCompleted;
	});

	private protected static async Task<ProfileException> Fails(Task task) => await Assert.ThrowsAsync<ProfileException>(() => task.WaitAsync(_Patience));

	private protected const string OwnId = "Hunternet.Extensions";
	private protected static PackageDto Follows(string version = PackageDto.NothingBuilt, string id = OwnId) => new() { Id = id, Version = version, Follow = true };

	private protected static LoadedProfile With(params ImmutableArray<PackageDto> packages) =>
		LoadedProfile.FromDocument(ProfileJson.Parse(Json(CustomRoute())) with { Packages = packages });

	private protected Task<CustomBuildState> Built(LoadedProfile profile) => _Builds.BuildAsync(profile, CancellationToken.None).WaitAsync(_Patience);
	private protected Task<string> Newest(string id = OwnId) => ((IExtensionPackages)_Builds).BuildAsync(id, CancellationToken.None).WaitAsync(_Patience);
	private protected static string Loaded(CustomBuildState state) => string.Join(", ", state.Loaded!.Packages.Select(static package => package.Version));

	/// <summary>Changes the code so that something else comes out of the build.</summary>
	private protected static void Edit(string folder) => File.AppendAllText(Path.Combine(folder, "Extensions", "Chord.cs"), $"// {Guid.NewGuid()}\n");

	private protected ProfileEntry Store(string id, string json)
	{
		var catalog = new ProfileCatalog(Path.Combine(_Home, "profiles"));
		var store = new ProfileStore(catalog, static () => null);
		store.Create(id, json.Replace("\"id\": \"test\"", $"\"id\": \"{id}\""));
		return store.Find(id)!;
	}

	/// <summary>The package files that a page has sent.</summary>
	private protected SentPackages Sent => new(Path.Combine(_Home, "sent"));

	private protected EditorSession Session(BlockingCollection<string>? events = null, Control? control = null, BlockingCollection<string>? answers = null)
	{
		var catalog = new ProfileCatalog(Path.Combine(_Home, "profiles"));
		var store = new ProfileStore(catalog, static () => null);
		store.Create("Test", Json(AxisRoute()));
		var session = new EditorSession(store, "secret", control)
		{
			Services = new() { Custom = _Custom, Builds = _Builds, SentPackages = Sent },
			Push = text => events?.Add(text),
			Answer = answers is null ? null : answers.Add,
			Parts = new PartText(),
		};
		session.Handle(EditorHello.Text);
		_Revision = store.Revision("test");
		return session;
	}

	private protected int _Revision;

	private protected string Apply(string document, int after = 0) =>
		$$"""{ "type": "profile.apply", "id": 7, "profile": "test", "baseRevision": {{_Revision + Math.Max(after - 1, 0)}}, "document": {{document}} }""";

	private protected static JsonElement Ask(EditorSession session, string request) => Parse(PartText.Handle(session, request));

	private protected static JsonElement Parse(string text)
	{
		using var document = JsonDocument.Parse(text);
		return document.RootElement.Clone();
	}

	private protected static JsonElement NextBuild(BlockingCollection<string> events)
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

	private protected const string KindsGet = """{ "type": "kinds.get", "id": 3, "profile": "test" }""";

	private protected static void WaitFor(BlockingCollection<string> events, string state)
	{
		while (NextBuild(events).GetProperty("state").GetString() != state)
		{
		}
	}

	private protected static string? Code(JsonElement reply) => reply.TryGetProperty("code", out var code) ? code.GetString() : null;

	private protected sealed class Control : IProfileControl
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
	private protected sealed class FakeSdk : IScriptProcessRunner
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
			if (command.Arguments is ["--list-sdks"])
			{
				return Task.FromResult(new ScriptProcessResult { Output = ["11.0.100 [sdk]"] });
			}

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
	private protected sealed class InProcessProxy : IRunnerProcess
	{
		private readonly AnonymousPipeServerStream _ToProxy = new(PipeDirection.Out);
		private readonly AnonymousPipeServerStream _FromProxy = new(PipeDirection.In);

		public InProcessProxy(Func<CustomKinds> load)
		{
			var requests = new AnonymousPipeClientStream(PipeDirection.In, _ToProxy.ClientSafePipeHandle);
			var answers = new AnonymousPipeClientStream(PipeDirection.Out, _FromProxy.ClientSafePipeHandle);
			Input = new StreamWriter(_ToProxy);
			Output = new StreamReader(new Asking(_FromProxy, Asked));
			new Thread(() =>
			{
				try
				{
					HostProxyServer.Run(requests, answers, load, static log => Moody.Console = log);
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

		/// <summary>Released each time the app waits for the next message. It has done all about the one before then.</summary>
		public SemaphoreSlim Asked { get; } = new(0);

		private sealed class Asking(Stream answers, SemaphoreSlim asked) : Stream
		{
			public override int Read(byte[] buffer, int offset, int count)
			{
				asked.Release();
				return answers.Read(buffer, offset, count);
			}

			public override bool CanRead => true;
			public override bool CanSeek => false;
			public override bool CanWrite => false;
			public override long Length => throw new NotSupportedException();
			public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
			public override void Flush() => throw new NotSupportedException();
			public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
			public override void SetLength(long value) => throw new NotSupportedException();
			public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
		}

		public void Kill()
		{
			_ToProxy.Dispose();
			IsKilled.Set();
		}

		public void Dispose() => _FromProxy.Dispose();
	}

	/// <summary>Runs until it is told to stop.</summary>
	internal sealed class Runner : IRunnerProcess
	{
		private readonly AnonymousPipeServerStream _ToProfile = new(PipeDirection.Out);
		private readonly AnonymousPipeServerStream _FromProfile = new(PipeDirection.In);

		public Runner()
		{
			var commands = new StreamReader(new AnonymousPipeClientStream(PipeDirection.In, _ToProfile.ClientSafePipeHandle));
			var output = new AnonymousPipeClientStream(PipeDirection.Out, _FromProfile.ClientSafePipeHandle);
			var messages = new RunnerFrameWriter(output);
			Input = new StreamWriter(_ToProfile);
			Output = new StreamReader(_FromProfile);
			new Thread(() =>
			{
				messages.Write(RunnerFrameKind.Status, new RunnerMessage(RunnerStatus.Running).ToContent());
				while (commands.ReadLine() is { } line && line != RunnerMessage.StopCommand)
				{
					Commands.Enqueue(line);
					if (line == RunnerMessage.ReleaseCommand)
					{
						messages.Write(RunnerFrameKind.Status, new RunnerMessage(RunnerStatus.Released, RunnerMessage.ToText(new() { Layers = ["main"] })).ToContent());
					}
				}

				Commands.Enqueue(RunnerMessage.StopCommand);

				messages.Write(RunnerFrameKind.Status, new RunnerMessage(RunnerStatus.Stopped).ToContent());
				output.Dispose();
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
