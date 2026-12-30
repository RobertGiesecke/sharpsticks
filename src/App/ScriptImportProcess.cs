using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>A program to run to its end.</summary>
internal sealed record ScriptProcessCommand
{
	public required string File { get; init; }
	public ImmutableArray<string> Arguments { get; init; } = [];
	public required string Folder { get; init; }
	public required TimeSpan Timeout { get; init; }

	/// <summary>In addition to this program's own.</summary>
	public ImmutableArray<(string Name, string Value)> Environment { get; init; } = [];

	/// <summary>Nobody waits for it, so it leaves the PC to everything else, such as a game.</summary>
	public bool IsBackground { get; init; }

	/// <summary>Kills the program as soon as it prints such a line.</summary>
	public Func<string, bool>? StopWhen { get; init; }

	/// <summary>Called with each line of the standard output as it comes, on any thread.</summary>
	public Action<string>? OnLine { get; init; }
}

internal enum ScriptProcessEnd
{
	Exited,
	TimedOut,

	/// <summary>By <see cref="ScriptProcessCommand.StopWhen"/>.</summary>
	Stopped,
}

internal sealed record ScriptProcessResult
{
	public ScriptProcessEnd End { get; init; }
	public int ExitCode { get; init; }

	/// <summary>The lines of the standard output.</summary>
	public ImmutableArray<string> Output { get; init; } = [];

	/// <summary>The lines of the standard error output.</summary>
	public ImmutableArray<string> Errors { get; init; } = [];
}

/// <summary>What <see cref="ScriptImporter"/> needs of the system, so that tests can replace it.</summary>
internal interface IScriptProcessRunner
{
	/// <summary>The path of the dotnet program, or null if there is none.</summary>
	string? FindDotnet();

	/// <summary>Nothing that the program started is left when this ends, also if it was cancelled.</summary>
	Task<ScriptProcessResult> RunAsync(ScriptProcessCommand command, CancellationToken cancellation);
}

/// <param name="createJob">Makes something that ends all processes added to it when it is disposed. Null if the system has none.</param>
internal sealed class ScriptProcessRunner(Func<IScriptJob?>? createJob = null) : IScriptProcessRunner
{
	public string? FindDotnet()
	{
		var name = OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";
		string?[] folders =
		[
			Environment.GetEnvironmentVariable("DOTNET_ROOT"),
			..(Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator),
			Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"),
			"/usr/share/dotnet",
			"/usr/lib/dotnet",
		];

		// A relative entry would mean another program in every folder.
		return folders.OfType<string>().Select(static folder => folder.Trim('"')).Where(Path.IsPathFullyQualified)
			.Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);
	}

	public async Task<ScriptProcessResult> RunAsync(ScriptProcessCommand command, CancellationToken cancellation)
	{
		cancellation.ThrowIfCancellationRequested();
		var start = new ProcessStartInfo(command.File, command.Arguments)
		{
			WorkingDirectory = command.Folder,
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			StandardOutputEncoding = Encoding.UTF8,
			StandardErrorEncoding = Encoding.UTF8,
			CreateNoWindow = true,
			Environment =
			{
				["DOTNET_NOLOGO"] = "1",
				// Error lines are searched for the word "error".
				["DOTNET_CLI_UI_LANGUAGE"] = "en",
				["DOTNET_CLI_USE_MSBUILD_SERVER"] = "0",
				["MSBUILDDISABLENODEREUSE"] = "1",
			},
		};

		foreach (var (name, value) in command.Environment)
		{
			start.Environment[name] = value;
		}

		// Disposed last: on Windows it also takes what the process itself has started.
		using var job = createJob?.Invoke();
		using var process = Start(start);
		job?.Add(process);
		if (command.IsBackground)
		{
			LowerPriority(process);
		}

		var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var timeout = new CancellationTokenSource(command.Timeout);
		using var either = CancellationTokenSource.CreateLinkedTokenSource(cancellation, timeout.Token);
		var end = ScriptProcessEnd.Exited;
		Task<ImmutableArray<string>>? output = null;
		Task<ImmutableArray<string>>? errors = null;
		try
		{
			// Nobody can answer a question of the script.
			process.StandardInput.Close();
			output = ReadAsync(process.StandardOutput, line =>
			{
				command.OnLine?.Invoke(line);
				if (command.StopWhen?.Invoke(line) == true)
				{
					Kill(process);
					stopped.TrySetResult();
				}
			});
			errors = ReadAsync(process.StandardError, null);
			var ended = process.WaitForExitAsync(either.Token);
			await await Task.WhenAny(ended, stopped.Task).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			// Or cancelled, which is said once the process is gone: until then it keeps its folder and its files.
			end = ScriptProcessEnd.TimedOut;
		}
		finally
		{
			Kill(process);

			// A process that was left behind would keep the pipes open, and reading would never end.
			job?.Dispose();
		}

		await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
		var result = new ScriptProcessResult
		{
			ExitCode = process.ExitCode,
			Output = await output!.ConfigureAwait(false),
			Errors = await errors!.ConfigureAwait(false),
		};
		if (end == ScriptProcessEnd.TimedOut)
		{
			cancellation.ThrowIfCancellationRequested();
		}

		// Checked at the very end: a line may have been read just before the process ended by itself.
		return result with { End = stopped.Task.IsCompleted ? ScriptProcessEnd.Stopped : end };
	}

	// What it starts itself gets the same.
	private static void LowerPriority(Process process)
	{
		try
		{
			process.PriorityClass = ProcessPriorityClass.BelowNormal;
		}
		catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
		{
			// It has ended already, or the system doesn't allow it. Then it is only faster.
		}
	}

	private static Process Start(ProcessStartInfo start)
	{
		try
		{
			return Process.Start(start)!;
		}
		catch (Win32Exception exception)
		{
			throw new ProfileException(new ProfileProblem
			{
				Severity = ProblemSeverity.Error,
				Code = "script.start",
				Path = string.Empty,
				Message = $"{start.FileName} can’t be started: {exception.Message}",
			});
		}
	}

	private static async Task<ImmutableArray<string>> ReadAsync(StreamReader reader, Action<string>? onLine)
	{
		var lines = ImmutableArray.CreateBuilder<string>();
		while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
		{
			lines.Add(line);
			onLine?.Invoke(line);
		}

		return lines.ToImmutable();
	}

	private static void Kill(Process process)
	{
		try
		{
			process.Kill(entireProcessTree: true);
		}
		catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or AggregateException)
		{
			// It has ended already, or is just ending.
		}
	}
}

/// <summary>Ends all its processes and what they started when it is disposed, also if this program crashes.</summary>
internal interface IScriptJob : IDisposable
{
	void Add(Process process);
}
