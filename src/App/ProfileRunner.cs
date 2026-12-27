using System.Runtime.InteropServices;

namespace SharpSticks.App;

/// <summary>Runs one profile in this process.</summary>
internal static class ProfileRunner
{
	/// <summary>Set by <see cref="ProfileSupervisor"/>: status on stdout, stops when stdin says so or closes.</summary>
	public const string SupervisedOption = "--supervised";

	public static int Run(string path, IRunnerHost host)
	{
		using var stop = new CancellationTokenSource();
		using var hostStop = host.StopWhenAsked(stop);
		try
		{
			using var profile = ProfileRuntime.Build<PlatformDefaultInputDevice, PlatformDefaultOutputDevice>(
				LoadedProfile.Load(path));
			host.Report(new(RunnerStatus.Running));
			profile.Run(stop.Token);
		}
		// Everything ends up here on purpose: the message is all that the user gets to see.
		catch (Exception exception)
		{
			host.Report(new(RunnerStatus.Failed, exception.Message));
			return 1;
		}

		host.Report(new(RunnerStatus.Stopped));
		return 0;
	}
}

internal interface IRunnerHost
{
	void Report(RunnerMessage message);
	IDisposable StopWhenAsked(CancellationTokenSource stop);
}

/// <summary>For a person at a terminal.</summary>
internal sealed class ConsoleRunnerHost : IRunnerHost
{
	public void Report(RunnerMessage message)
	{
		switch (message.Status)
		{
			case RunnerStatus.Running:
				Console.WriteLine("The profile is running. Press Ctrl+C to stop.");
				break;
			case RunnerStatus.Failed:
				Console.Error.WriteLine(message.Text);
				break;
		}
	}

	public IDisposable StopWhenAsked(CancellationTokenSource stop) => new Signals(stop);

	private sealed class Signals : IDisposable
	{
		private readonly CancellationTokenSource _Stop;
		private readonly PosixSignalRegistration _Interrupt;
		private readonly PosixSignalRegistration _Terminate;

		public Signals(CancellationTokenSource stop)
		{
			_Stop = stop;
			_Interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
			_Terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
		}

		private void Stop(PosixSignalContext context)
		{
			// Not cancelled, the process would end before the outputs are released.
			context.Cancel = true;
			_Stop.Cancel();
		}

		public void Dispose()
		{
			_Interrupt.Dispose();
			_Terminate.Dispose();
		}
	}
}

/// <summary>For <see cref="ProfileSupervisor"/> in the parent process.</summary>
internal sealed class SupervisedRunnerHost : IRunnerHost
{
	private readonly TextWriter _Status = Console.Out;

	// Only status lines may reach stdout. The library writes some messages to the console.
	public SupervisedRunnerHost() => Console.SetOut(Console.Error);

	public void Report(RunnerMessage message)
	{
		try
		{
			_Status.WriteLine(message.ToLine());
			_Status.Flush();
		}
		catch (IOException)
		{
			// The parent is gone. Its closed stdin stops the profile.
		}
	}

	public IDisposable StopWhenAsked(CancellationTokenSource stop)
	{
		// Reading a pipe can't be cancelled, so this thread is left behind when the process ends.
		new Thread(() =>
		{
			// A closed pipe means the parent is gone, even if it crashed.
			while (Console.In.ReadLine() is { } line && line != RunnerMessage.StopCommand)
			{
			}

			try
			{
				stop.Cancel();
			}
			catch (ObjectDisposedException)
			{
				// The profile ended by itself in the meantime.
			}
		}) { IsBackground = true, Name = "Stop command" }.Start();
		return EmptyDisposable.Instance;
	}

	private sealed class EmptyDisposable : IDisposable
	{
		public static readonly EmptyDisposable Instance = new();
		public void Dispose() { }
	}
}
