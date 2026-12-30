namespace SharpSticks.Console;

public static class ConsoleExtensions
{
	extension<TInputDevice, TOutputDevice>(IOutputRuntimeContext<TInputDevice, TOutputDevice> runtime)
		where TInputDevice : JoystickDevice, IJoystickDeviceWithFactory<TInputDevice>
		where TOutputDevice : OutputDevice
	{
		public void RunAsConsole(
			DebugLogger? debugLogger = null,
			IReadOnlyCollection<IRuntimeEventInstance>? runtimeEventInstances = null)
		{
			using var cts = new CancellationTokenSource();

			System.Console.CancelKeyPress += (_, e) =>
			{
				e.Cancel = true;
				// ReSharper disable once AccessToDisposedClosure
				cts.Cancel();
			};

			System.Console.WriteLine($"Running {runtime.Name} profile. Press Ctrl+C to stop.");

			using PooledList<IInitializedOnAfterRunEvent>? initializedOnAfterRunEvents = runtimeEventInstances switch
			{
				{ Count: > 0 } => new(runtimeEventInstances.Count, ClearMode.Always),
				_ => null,
			};
			var runStarted = false;
			var runFailed = false;
			try
			{
				if (initializedOnAfterRunEvents is not null)
				{
					var beforeRunArgs = new RuntimeEventInstance.BeforeRunArgs
					{
						Runtime = runtime,
					};

					foreach (var runtimeEventInstance in runtimeEventInstances!)
					{
						if (runtimeEventInstance.BeforeRun(beforeRunArgs, cts.Token) is { } onBeforeRun)
						{
							initializedOnAfterRunEvents.Add(onBeforeRun);
						}
					}
				}

				runStarted = true;
				try
				{
					runtime.Run(cts.Token, debugLogger);
				}
				catch
				{
					runFailed = true;
					throw;
				}
			}
			finally
			{
				cts.Cancel();

				if (initializedOnAfterRunEvents is { Count: > 0 })
				{
					var args = new AfterRunArgs
					{
						RunStarted = runStarted,
						RunFailed = runFailed,
					};

					// when BeforeRun or Run threw, that exception is already unwinding through
					// this finally — after-run failures must not replace it (or stop the loop)
					var primaryExceptionInFlight = !runStarted || runFailed;
					using PooledList<Exception>? afterRunExceptions =
						primaryExceptionInFlight ? null : new(ClearMode.Always);

					for (var index = initializedOnAfterRunEvents.Count - 1; index >= 0; index--)
					{
						var onAfterRunEvent = initializedOnAfterRunEvents[index];
						try
						{
							onAfterRunEvent.OnAfterRun(args, cts.Token);
						}
						catch (Exception exception) when (afterRunExceptions is not null)
						{
							afterRunExceptions.Add(exception);
						}
						catch (Exception exception)
						{
							System.Console.Error.WriteLine($"After-run event failed during shutdown: {exception}");
						}
					}

					if (afterRunExceptions is { Count: > 0 })
					{
						throw new AggregateException(afterRunExceptions);
					}
				}
			}
		}
	}

	internal static RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice>
		EnsureOutputDeviceFactory<TInputDevice, TOutputDevice>(
			RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice> buildOptions)
		where TInputDevice : JoystickDevice, IJoystickDeviceWithFactory<TInputDevice>
		where TOutputDevice : OutputDevice, IOutputDeviceWithFactory<TOutputDevice>
	{
		return buildOptions switch
		{
			{ OutputDeviceFactory: null } => buildOptions with { OutputDeviceFactory = TOutputDevice.Factory },
			_ => buildOptions,
		};
	}
}