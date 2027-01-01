using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>The steps of importing a script. No script and no SDK is run: the processes are fakes.</summary>
public sealed class ScriptImportTests : IDisposable
{
	private const string Dotnet = "/sdk/dotnet";
	private const string Version = "0.1.0-debug30";
	private const string Starting = "SharpSticks.Console";
	private const string Exporting = "SharpSticks.ScriptExport";

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly string _Script;

	public ScriptImportTests()
	{
		_Script = Path.Combine(_Folder, "my setup.cs");
		File.WriteAllText(_Script, "ConsoleExtensions.BuildAndRunAsConsole(new() { });");
	}

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	/// <summary>A program that uses these libraries. Only their names matter.</summary>
	internal static string WriteProgram(string folder, params string[] libraries)
	{
		Directory.CreateDirectory(folder);
		MetadataReference[] system = [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)];
		foreach (var library in libraries)
		{
			Write(library, $"public class {NameOf(library)};", system);
		}

		return Write("my setup", string.Concat(libraries.Select(static library => $"class My{NameOf(library)} : {NameOf(library)};")),
			[..system, ..libraries.Select(library => MetadataReference.CreateFromFile(Path.Combine(folder, library + ".dll")))]);

		static string NameOf(string library) => library.Replace('.', '_');

		string Write(string name, string code, MetadataReference[] references)
		{
			var path = Path.Combine(folder, name + ".dll");
			Assert.True(CSharpCompilation.Create(name, [CSharpSyntaxTree.ParseText(code)], references, new(OutputKind.DynamicallyLinkedLibrary)).Emit(path).Success);
			return path;
		}
	}

	/// <summary>Answers the three commands of an import, and keeps them.</summary>
	private sealed class Processes : IScriptProcessRunner
	{
		public List<ScriptProcessCommand> Commands { get; } = [];
		public string? Dotnet { get; init; } = ScriptImportTests.Dotnet;
		public ScriptProcessResult Version { get; init; } = new() { Output = ["11.0.101"] };
		public ScriptProcessResult Build { get; init; } = new();
		public ScriptProcessResult Export { get; init; } = new() { Output = ["{", "  \"id\": 1", "}"] };

		/// <summary>What the program uses.</summary>
		public string[] Libraries { get; init; } = [Exporting];

		/// <summary>Changes what was built. Gets the path of the program.</summary>
		public Action<string>? Built { get; init; }

		public string? Targets { get; private set; }
		public string? Program { get; private set; }

		public string? FindDotnet() => Dotnet;

		public Task<ScriptProcessResult> RunAsync(ScriptProcessCommand command, CancellationToken cancellation)
		{
			Commands.Add(command);
			switch (command.Arguments[0])
			{
				case "--version":
					return Task.FromResult(Version);
				case "build":
					Targets = File.ReadAllText(Property(command, "CustomAfterMicrosoftCommonTargets"));
					if (Build.ExitCode == 0)
					{
						Program = WriteProgram(Path.Combine(Property(command, "ArtifactsPath"), "bin"), Libraries);
						Built?.Invoke(Program);
						File.WriteAllLines(Property(command, "SharpSticksImportReport"), [Program]);
					}

					return Task.FromResult(Build);
				default:
					return Task.FromResult(Export);
			}
		}
	}

	private static string Property(ScriptProcessCommand command, string name) =>
		command.Arguments.Single(argument => argument.StartsWith($"-p:{name}=", StringComparison.Ordinal)).Split('=', 2)[1];

	private Task<string> Import(Processes processes, List<string>? steps = null) =>
		new ScriptImporter(processes, new(Path.Combine(_Folder, "packages"), Version)).ExportAsync(_Script, null, (step, _) => steps?.Add(step), TestContext.Current.CancellationToken);
	private async Task<ProfileProblem> Refused(Processes processes) =>
		Assert.Single((await Assert.ThrowsAsync<ProfileException>(() => Import(processes))).Problems);

	[Fact]
	public async Task Import_BuildsChecksAndRunsExactlyWhatWasBuilt()
	{
		var processes = new Processes();
		var steps = new List<string>();

		Assert.Equal("{\n  \"id\": 1\n}", await Import(processes, steps));

		Assert.Equal([IScriptImporter.Building, IScriptImporter.Exporting], steps);
		Assert.Equal(["--version", "build", processes.Program!], processes.Commands.Select(static command => command.Arguments[0]));
		Assert.Equal([processes.Program!, "export", "-"], processes.Commands[2].Arguments);
		Assert.All(processes.Commands, command => Assert.Equal((Dotnet, _Folder), (command.File, command.Folder)));
		Assert.NotNull(processes.Commands[2].StopWhen);
		Assert.False(Directory.Exists(Path.GetDirectoryName(Property(processes.Commands[1], "CustomAfterMicrosoftCommonTargets"))));
	}

	/// <summary>Otherwise the next build of the user could take the library that only exports.</summary>
	[Fact]
	public async Task Import_WritesOnlyIntoAFolderOfItsOwn()
	{
		var before = Directory.GetFileSystemEntries(_Folder);
		var processes = new Processes();

		await Import(processes);

		var build = processes.Commands[1];
		var folder = Path.GetDirectoryName(Property(build, "CustomAfterMicrosoftCommonTargets"))!;
		Assert.StartsWith(folder, Property(build, "ArtifactsPath"));
		Assert.Contains((OperatingSystem.IsWindows() ? "TEMP" : "XDG_DATA_HOME", folder), build.Environment);
		Assert.Empty(processes.Commands[2].Environment);
		Assert.Equal(before, Directory.GetFileSystemEntries(_Folder));
	}

	/// <summary>Everything of the library gets the version of the app, and the two that can start a profile are gone.</summary>
	[Fact]
	public async Task Targets_ReplaceTheLibraryOfTheScript()
	{
		foreach (var (id, version) in ((string, string)[])[("sharpsticks.editor", Version), ("sharpsticks.overlay.integration", "0.1.0-preview.4"), ("sharpsticks.testing", Version)])
		{
			Directory.CreateDirectory(Path.Combine(_Folder, "packages", id, version));
		}

		foreach (var project in (string[])["Console", "Editor", "Testing"])
		{
			File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(_Folder, "src", project)).FullName, project + ".csproj"), "<Project/>");
		}

		File.WriteAllText(_Script, "#:package SharpSticks.Overlay.Integration@0.1.0-preview.3\n#:package SharpSticks.Unknown@1\n#:project src/Editor\n#:project src/Testing\nBuildAndRunAsConsole(new());");
		var processes = new Processes();

		await Import(processes);

		var items = System.Xml.Linq.XDocument.Parse(processes.Targets!).Descendants()
			.Where(static item => item.Name.LocalName is "PackageReference" or "ProjectReference")
			.Select(static item => $"{item.Name.LocalName} {item.FirstAttribute!.Name} {item.FirstAttribute.Value}");
		Assert.Equal(
			[
				$"ProjectReference Remove {Path.Combine(_Folder, "src", "Editor", "Editor.csproj")}",
				$"ProjectReference Remove {Path.Combine(_Folder, "src", "Testing", "Testing.csproj")}",
				"PackageReference Remove SharpSticks.Editor;SharpSticks.Console;SharpSticks.ScriptExport",
				"PackageReference Include SharpSticks.ScriptExport",
				"PackageReference Include SharpSticks.Testing",
				// With central versions and without.
				"PackageReference Update SharpSticks.Overlay.Integration",
				"PackageReference Update SharpSticks.Overlay.Integration",
			],
			items.Order(Comparer<string>.Create(static (a, b) => (a.Split(' ')[0] == "ProjectReference" ? 0 : a.Contains("Remove") ? 1 : 2, a) .CompareTo((b.Split(' ')[0] == "ProjectReference" ? 0 : b.Contains("Remove") ? 1 : 2, b)))));
		Assert.Contains($"[{Version}]", processes.Targets);
		Assert.Contains("SharpSticks.Overlay.Integration\" Version=\"[0.1.0-preview.4]\"", processes.Targets);
	}

	[Fact]
	public void Targets_TakePathsAsTheyAre()
	{
		var library = new ScriptLibrary { Version = Version, Packages = [], Projects = [new("SharpSticks.Editor", "/a & b/$(x);50%/Editor.csproj")] };

		var targets = ScriptImporter.Targets(library, static (_, _) => "/it's");

		Assert.Contains("Remove=\"/a &amp; b/%24%28x%29%3B50%25/Editor.csproj\"", targets);
		Assert.Contains("$(RestoreAdditionalProjectSources);/it%27s<", targets);
	}

	[Fact]
	public async Task Import_WithPlaceholders_IsAProfileToo()
	{
		var export = new ScriptProcessResult { ExitCode = 3, Output = ["{", "}"], Errors = ["Not in the profile: x"] };

		Assert.Equal("{\n}", await Import(new() { Export = export }));
	}

	/// <summary>The most important one: a program that could start its profile is never run.</summary>
	[Fact]
	public async Task AProgramThatCouldStart_IsNeverRun()
	{
		Processes[] all =
		[
			new() { Libraries = [Starting] },
			new() { Libraries = [Exporting, Starting] },
			// The program doesn't use it, but something else that it loads may.
			new() { Built = static program => File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(program)!, "sub")).FullName, "sharpsticks.console.DLL"), "") },
			new() { Built = static program => File.WriteAllText(Path.ChangeExtension(program, ".deps.json"), $$"""{ "libraries": { "{{Starting}}/1.0.0": {} } }""") },
			// The library is there, but the script has a BuildAndRunAsConsole of its own.
			new() { Libraries = [], Built = static program => File.Copy(program, Path.Combine(Path.GetDirectoryName(program)!, Exporting + ".dll")) },
			new() { Built = static program => File.Copy(program, Path.Combine(Path.GetDirectoryName(program)!, Exporting + ".dll"), overwrite: true) },
			new() { Built = static program => File.Delete(Path.Combine(Path.GetDirectoryName(program)!, Exporting + ".dll")) },
			new() { Built = static program => File.WriteAllText(program, "no program") },
			new() { Built = File.Delete },
		];
		foreach (var processes in all)
		{
			Assert.Equal("script.library", (await Refused(processes)).Code);
			Assert.Equal(2, processes.Commands.Count);
		}
	}

	[Fact]
	public async Task WithoutThePackageOfTheApp_ItSaysSo()
	{
		const string error = "my setup.cs.csproj : error NU1102: Unable to find package SharpSticks.ScriptExport with version (= 0.1.0-debug30)";

		var problem = await Refused(new() { Build = new() { ExitCode = 1, Output = [error] } });

		Assert.Equal("script.library", problem.Code);
		Assert.StartsWith($"To read a script, this app needs its package {Exporting} {Version}.", problem.Message);
	}

	[Theory]
	[InlineData("class Library;", "script.no-setup")]
	[InlineData("BuildAndRunAsConsole(x); using var r = BuildRuntime(x);", "script.starts-itself")]
	[InlineData("BuildAndRunAsConsole(x); runtime.RunAsConsole();", "script.starts-itself")]
	public async Task ScriptThatWouldNotExport_IsNotEvenBuilt(string text, string code)
	{
		File.WriteAllText(_Script, text);
		var processes = new Processes();

		Assert.Equal(code, (await Refused(processes)).Code);
		Assert.Empty(processes.Commands);
	}

	[Theory]
	[InlineData("my-setup.cs", "script.path")]
	[InlineData("", "script.path")]
	[InlineData("<folder>/other.txt", "script.path")]
	[InlineData("<folder>/missing.cs", "script.missing")]
	public void OtherPaths_AreRefused(string path, string code)
	{
		var exception = Assert.Throws<ProfileException>(() => ScriptImporter.CheckScript(path.Replace("<folder>", _Folder)));

		Assert.Equal(code, exception.Problems[0].Code);
	}

	[Fact]
	public async Task WithoutTheSdk_ItSaysSo()
	{
		Assert.Equal("sdk.missing", (await Refused(new() { Dotnet = null })).Code);
		// Only the runtime is installed.
		Assert.Equal("sdk.missing", (await Refused(new() { Version = new() { ExitCode = 145, Output = ["No SDK"] } })).Code);
		Assert.Equal("sdk.old", (await Refused(new() { Version = new() { Output = ["9.0.314"] } })).Code);
	}

	[Fact]
	public async Task BuildErrors_AreShownOnce()
	{
		const string line = @"C:\s\my setup.cs(3,5): error CS0103: The name 'x' does not exist";
		var build = new ScriptProcessResult
		{
			ExitCode = 1,
			Output = ["Restore complete", line + @" [C:\Temp\my setup.csproj]", "Build FAILED.", line + @" [C:\Temp\my setup.csproj]"],
		};

		var problem = await Refused(new() { Build = build });

		Assert.Equal("script.build", problem.Code);
		Assert.Equal($"The script can’t be built with SharpSticks {Version}, the version of this app.\n{line}", problem.Message);
	}

	[Fact]
	public async Task ExportThatDoesNotEndWell_IsAnError()
	{
		Assert.Equal("script.started", (await Refused(new() { Export = new() { End = ScriptProcessEnd.Stopped } })).Code);
		Assert.Equal("script.export-timeout", (await Refused(new() { Export = new() { End = ScriptProcessEnd.TimedOut } })).Code);
		var failed = await Refused(new() { Export = new() { ExitCode = 1, Errors = ["The export failed: why"] } });
		Assert.Contains("The export failed: why", failed.Message);
		Assert.Equal("script.export", (await Refused(new() { Export = new() { Output = ["Hello"] } })).Code);
	}

	[Fact]
	public void FindProfile_IgnoresWhatTheScriptPrints()
	{
		Assert.Equal("{\n  \"a\": {\n  }\n}", ScriptImporter.FindProfile(["Hello", "{", "old", "{", "  \"a\": {", "  }", "}", "Bye", "}"]));
		Assert.Null(ScriptImporter.FindProfile(["{", "  cut off"]));
	}

	// The real runner, with harmless commands of the system.

	private ScriptProcessCommand Shell(string windows, string other) => OperatingSystem.IsWindows()
		? new() { File = Path.Combine(Environment.SystemDirectory, "cmd.exe"), Arguments = ["/d", "/c", windows], Folder = _Folder, Timeout = Patience.Limit }
		: new() { File = "/bin/sh", Arguments = ["-c", other], Folder = _Folder, Timeout = Patience.Limit };

	private ScriptProcessCommand Endless => Shell("echo first& ping -n 600 127.0.0.1", "echo first; sleep 600");

	[Fact]
	public async Task Runner_GivesOutputErrorsAndCode()
	{
		var result = await new ScriptProcessRunner().RunAsync(Shell("echo out& echo err 1>&2& exit 3", "echo out; echo err >&2; exit 3"),
			TestContext.Current.CancellationToken);

		Assert.Equal((ScriptProcessEnd.Exited, 3), (result.End, result.ExitCode));
		Assert.Equal("out", Assert.Single(result.Output).Trim());
		Assert.Equal("err", Assert.Single(result.Errors).Trim());
	}

	[Fact]
	public async Task Runner_StopsAtALineAndAtTheTimeout()
	{
		var stopped = await new ScriptProcessRunner().RunAsync(Endless with { StopWhen = static line => line.Trim() == "first" },
				TestContext.Current.CancellationToken)
			.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);
		var timedOut = await new ScriptProcessRunner().RunAsync(Endless with { Timeout = FromMilliseconds(500) }, TestContext.Current.CancellationToken)
			.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);

		Assert.Equal(ScriptProcessEnd.Stopped, stopped.End);
		Assert.Equal(ScriptProcessEnd.TimedOut, timedOut.End);
	}

	[Fact]
	public async Task Runner_EndsTheProcessWhenCancelled()
	{
		using var stop = new CancellationTokenSource();
		var isRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var started = new Started();
		var run = new ScriptProcessRunner(() => started).RunAsync(Endless with { OnLine = _ => isRunning.TrySetResult() }, stop.Token);
		await isRunning.Task.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken);

		stop.Cancel();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(Patience.Limit, TestContext.Current.CancellationToken));
		// Gone, not only told to go: whoever cancels may delete the folder next.
		Assert.True(started.Process!.HasExited);
	}

	/// <summary>Remembers the process. The runner closes its own object.</summary>
	private sealed class Started : IScriptJob
	{
		public System.Diagnostics.Process? Process { get; private set; }
		public void Add(System.Diagnostics.Process process) => Process = System.Diagnostics.Process.GetProcessById(process.Id);
		public void Dispose()
		{
		}
	}
}
