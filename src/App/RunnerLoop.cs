using SharpSticks.InputAbstractions;
using SharpSticks.OutputAbstractions;
// Also a global using of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>A profile's process from start to end, for any devices.</summary>
internal static class RunnerLoop
{
	/// <summary>
	/// Runs until the host says stop. A profile that is only watched is also replaced by what its file says
	/// now when the host asks for that, without a pause in its live values.
	/// </summary>
	/// <param name="build">Reads the file and builds the profile. For one that is watched, it is called again for each new state.</param>
	/// <param name="host">Whoever started it.</param>
	/// <returns>The exit code.</returns>
	public static int Run<TInputDevice, TOutputDevice>(Func<ProfileRuntime<TInputDevice, TOutputDevice>> build, IRunnerHost host)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		using var stop = new CancellationTokenSource();
		using var hostStop = host.StopWhenAsked(stop);
		try
		{
			// Before reading the file, which then has everything that was asked for until now.
			host.TakeReload();
			var profile = build();
			try
			{
				host.OfferTelemetry(profile.ReportTo);
				host.Report(new(RunnerStatus.Running));
				if (typeof(TOutputDevice) != typeof(WatchOutputDevice))
				{
					// Two of them at the same time would both want the output devices.
					profile.Run(stop.Token);
				}
				else
				{
					while (RunUntilNext(profile, build, host, stop.Token) is { } next)
					{
						host.OfferTelemetry(next.ReportTo);
						var old = profile;
						profile = next;
						old.Dispose();
					}
				}
			}
			finally
			{
				profile.Dispose();
			}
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

	/// <summary>Runs the profile until its next state is ready to take over. Opening the devices takes a moment, in which the old one goes on.</summary>
	/// <returns>Null if the host said stop.</returns>
	private static ProfileRuntime<TInputDevice, TOutputDevice>? RunUntilNext<TInputDevice, TOutputDevice>(
		ProfileRuntime<TInputDevice, TOutputDevice> profile, Func<ProfileRuntime<TInputDevice, TOutputDevice>> build, IRunnerHost host,
		CancellationToken stop)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		// If running fails, the process ends, and with it whatever is still being built. So nothing cleans up for that.
		var end = CancellationTokenSource.CreateLinkedTokenSource(stop);
		var building = Task.Run(async () =>
		{
			try
			{
				return await BuildNextAsync(build, host, stop).ConfigureAwait(false);
			}
			finally
			{
				end.Cancel();
			}
		}, CancellationToken.None);
		profile.Run(end.Token);
		var next = building.GetAwaiter().GetResult();
		end.Dispose();
		return next;
	}

	private static async Task<ProfileRuntime<TInputDevice, TOutputDevice>?> BuildNextAsync<TInputDevice, TOutputDevice>(
		Func<ProfileRuntime<TInputDevice, TOutputDevice>> build, IRunnerHost host, CancellationToken stop)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		try
		{
			do
			{
				await host.ReloadAskedAsync(stop).ConfigureAwait(false);
			} while (!host.TakeReload());
		}
		catch (OperationCanceledException)
		{
			return null;
		}

		var next = build();
		while (host.TakeReload())
		{
			// The file has changed once more in the meantime.
			next.Dispose();
			next = build();
		}

		//TODO: carry over the mode that a toggle or cycle has chosen. The new state starts in Main, and only held modes are read again.
		return next;
	}
}
