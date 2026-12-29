using SharpSticks.App;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>The steps of importing a script. No script and no SDK is run: the processes are fakes.</summary>
public sealed class ScriptImportTests : IDisposable
{
	private const string Assets = """{ "version": 3, "libraries": { "Other/1.0.0": {}, "SharpSticks.Console/0.1.0-preview.4": { "type": "package" } } }""";
	private const string Dotnet = "/sdk/dotnet";

	private readonly string _Folder = Directory.CreateTempSubdirectory("sharpsticks-tests-").FullName;
	private readonly string _Script;

	public ScriptImportTests()
	{
		_Script = Path.Combine(_Folder, "my setup.cs");
		File.WriteAllText(_Script, "ConsoleExtensions.BuildAndRunAsConsole(new() { });");
	}

	public void Dispose() => Directory.Delete(_Folder, recursive: true);

	/// <summary>Answers the three commands of an import, and keeps them.</summary>
	private sealed class Processes(string folder) : IScriptProcessRunner
	{
		public List<ScriptProcessCommand> Commands { get; } = [];
		public string? Dotnet { get; init; } = ScriptImportTests.Dotnet;
		public ScriptProcessResult Version { get; init; } = new() { Output = ["11.0.101"] };
		public ScriptProcessResult Build { get; init; } = new();
		public ScriptProcessResult Export { get; init; } = new() { Output = ["{", "  \"id\": 1", "}"] };
		public string Assets { get; init; } = ScriptImportTests.Assets;

		/// <summary>Copied as the script's library. This test program calls ExportCommand.Run, as the real one does.</summary>
		public string Library { get; init; } = typeof(ScriptImportTests).Assembly.Location;

		public string? FindDotnet() => Dotnet;

		public Task<ScriptProcessResult> RunAsync(ScriptProcessCommand command, CancellationToken cancellation)
		{
			Commands.Add(command);
			switch (command.Arguments[0])
			{
				case "--version":
					return Task.FromResult(Version);
				case "build":
					if (Build.ExitCode == 0)
					{
						var report = command.Arguments.Single(static argument => argument.StartsWith("-p:SharpSticksImportReport=", StringComparison.Ordinal)).Split('=', 2)[1];
						var output = Directory.CreateDirectory(Path.Combine(folder, "bin")).FullName;
						File.WriteAllText(Path.Combine(output, "project.assets.json"), Assets);
						File.Copy(Library, Path.Combine(output, "SharpSticks.Console.dll"));
						File.WriteAllLines(report, [Path.Combine(output, "project.assets.json"), Path.Combine(output, "my setup.dll")]);
					}

					return Task.FromResult(Build);
				default:
					return Task.FromResult(Export);
			}
		}
	}

	private Task<string> Import(Processes processes, List<string>? steps = null) =>
		new ScriptImporter(processes, new(Path.Combine(_Folder, "packages"))).ExportAsync(_Script, null, (step, _) => steps?.Add(step), TestContext.Current.CancellationToken);

	private async Task<ProfileProblem> Refused(Processes processes) =>
		Assert.Single((await Assert.ThrowsAsync<ProfileException>(() => Import(processes))).Problems);

	[Fact]
	public async Task Import_BuildsChecksAndRunsExactlyWhatWasBuilt()
	{
		var processes = new Processes(_Folder);
		var steps = new List<string>();

		Assert.Equal("{\n  \"id\": 1\n}", await Import(processes, steps));

		Assert.Equal([IScriptImporter.Building, IScriptImporter.Exporting], steps);
		Assert.Equal(["--version", "build", Path.Combine(_Folder, "bin", "my setup.dll")], processes.Commands.Select(static command => command.Arguments[0]));
		Assert.Equal([Path.Combine(_Folder, "bin", "my setup.dll"), "export", "-"], processes.Commands[2].Arguments);
		Assert.All(processes.Commands, command => Assert.Equal((Dotnet, _Folder), (command.File, command.Folder)));
		Assert.NotNull(processes.Commands[2].StopWhen);
		var targets = processes.Commands[1].Arguments.Single(static argument => argument.StartsWith("-p:CustomAfter", StringComparison.Ordinal)).Split('=', 2)[1];
		Assert.False(Directory.Exists(Path.GetDirectoryName(targets)));
	}

	[Fact]
	public async Task Import_WithPlaceholders_IsAProfileToo()
	{
		var export = new ScriptProcessResult { ExitCode = 3, Output = ["{", "}"], Errors = ["Not in the profile: x"] };

		Assert.Equal("{\n}", await Import(new(_Folder) { Export = export }));
	}

	[Fact]
	public async Task OldLibrary_IsNeverRun()
	{
		var processes = new Processes(_Folder) { Library = typeof(ProfileDocument).Assembly.Location };

		var problem = await Refused(processes);

		Assert.Equal("script.library-old", problem.Code);
		Assert.Contains("0.1.0-preview.4", problem.Message);
		Assert.Equal(2, processes.Commands.Count);
	}

	[Theory]
	[InlineData("""{ "libraries": { "Other/1.0.0": {} } }""")]
	[InlineData("{}")]
	[InlineData("not json")]
	public async Task WithoutTheLibrary_NothingIsRun(string assets)
	{
		var processes = new Processes(_Folder) { Assets = assets };

		Assert.Equal("script.library", (await Refused(processes)).Code);
		Assert.Equal(2, processes.Commands.Count);
	}

	[Theory]
	[InlineData("class Library;", "script.no-setup")]
	[InlineData("BuildAndRunAsConsole(x); using var r = BuildRuntime(x);", "script.starts-itself")]
	[InlineData("BuildAndRunAsConsole(x); runtime.RunAsConsole();", "script.starts-itself")]
	public async Task ScriptThatWouldNotExport_IsNotEvenBuilt(string text, string code)
	{
		File.WriteAllText(_Script, text);
		var processes = new Processes(_Folder);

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
		Assert.Equal("sdk.missing", (await Refused(new(_Folder) { Dotnet = null })).Code);
		// Only the runtime is installed.
		Assert.Equal("sdk.missing", (await Refused(new(_Folder) { Version = new() { ExitCode = 145, Output = ["No SDK"] } })).Code);
		Assert.Equal("sdk.old", (await Refused(new(_Folder) { Version = new() { Output = ["9.0.314"] } })).Code);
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

		var problem = await Refused(new(_Folder) { Build = build });

		Assert.Equal("script.build", problem.Code);
		Assert.Equal("The script can’t be built.\n" + line, problem.Message);
	}

	[Fact]
	public async Task ExportThatDoesNotEndWell_IsAnError()
	{
		Assert.Equal("script.started", (await Refused(new(_Folder) { Export = new() { End = ScriptProcessEnd.Stopped } })).Code);
		Directory.Delete(Path.Combine(_Folder, "bin"), recursive: true);
		Assert.Equal("script.export-timeout", (await Refused(new(_Folder) { Export = new() { End = ScriptProcessEnd.TimedOut } })).Code);
		Directory.Delete(Path.Combine(_Folder, "bin"), recursive: true);
		var failed = await Refused(new(_Folder) { Export = new() { ExitCode = 1, Errors = ["The export failed: why"] } });
		Assert.Contains("The export failed: why", failed.Message);
		Directory.Delete(Path.Combine(_Folder, "bin"), recursive: true);
		Assert.Equal("script.export", (await Refused(new(_Folder) { Export = new() { Output = ["Hello"] } })).Code);
	}

	[Fact]
	public void FindProfile_IgnoresWhatTheScriptPrints()
	{
		Assert.Equal("{\n  \"a\": {\n  }\n}", ScriptImporter.FindProfile(["Hello", "{", "old", "{", "  \"a\": {", "  }", "}", "Bye", "}"]));
		Assert.Null(ScriptImporter.FindProfile(["{", "  cut off"]));
	}

	[Fact]
	public void KnowsExport_ReadsTheLibrary()
	{
		Assert.True(ScriptImporter.KnowsExport(typeof(ScriptImportTests).Assembly.Location));
		Assert.False(ScriptImporter.KnowsExport(typeof(ProfileDocument).Assembly.Location));
		Assert.False(ScriptImporter.KnowsExport(_Script));
		Assert.False(ScriptImporter.KnowsExport(Path.Combine(_Folder, "missing.dll")));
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
