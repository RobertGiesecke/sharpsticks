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
	/// now when the host asks for that, without a pause in its live values. So is one that runs for real and keeps
	/// its outputs: the new state takes them over, and what both hold down is never let go.
	/// </summary>
	/// <param name="build">Reads the file and builds the profile. It is called again for each new state.</param>
	/// <param name="host">Whoever started it.</param>
	/// <param name="keptOutputs">
	/// Gives the outputs that <paramref name="build"/> builds every state on, for a profile that runs for real, or null
	/// if it hasn't got that far. They are closed when the profile ends. Without it, such a profile runs as it was started
	/// until it ends.
	/// </param>
	/// <returns>The exit code.</returns>
	public static int Run<TInputDevice, TOutputDevice>(Func<ProfileRuntime<TInputDevice, TOutputDevice>> build, IRunnerHost host,
		Func<IDisposable?>? keptOutputs = null)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		var isWatch = typeof(TOutputDevice) == typeof(WatchOutputDevice);
		using var stop = new CancellationTokenSource();
		using var hostStop = host.StopWhenAsked(stop);
		try
		{
			// Before reading the file, which then has everything that was asked for until now.
			host.TakeReload();
			var profile = build();
			try
			{
				host.OfferHoldBack(holdsBack => profile.HoldsInputBack = holdsBack);
				if (host.Handover is { } handover && !isWatch)
				{
					profile.TakeOver(handover);
				}

				host.OfferTelemetry(profile.ReportTo);
				host.OfferTuning(profile.IsTunable ? profile.TryTune : null);
				host.Report(new(RunnerStatus.Running));
				if (!isWatch && keptOutputs is null)
				{
					// Only a profile that runs says what happens to its devices. For one that is watched, the app looks itself.
					profile.DeviceChanged += host.ReportDevice;
					host.AssignDevicesWith(profile.AssignDevice);
					// Two of them at the same time would both want the output devices.
					profile.Run(stop.Token);
				}
				else
				{
					// A watched profile that can't be built ends, and its watcher starts it again when the file is right.
					// One that runs for real goes on as it is: its outputs must not let go because of a mistake in a file.
					while (true)
					{
						var (next, isRelease) = RunUntilNext(profile, build, host, keepsRunning: !isWatch, stop.Token);
						if (isRelease)
						{
							// Another process of this profile takes the outputs as they are. Keys and mouse buttons are released
							// and not handed over.
							var handedOver = profile.CaptureHandover();
							profile.ReleaseOutputs();
							host.Report(new(RunnerStatus.Released, RunnerMessage.ToText(handedOver)));
							if (!host.WaitForReclaim(stop.Token))
							{
								break;
							}

							// The other one didn't get to run.
							profile.ReclaimOutputs();
							host.Report(new(RunnerStatus.Running));
							continue;
						}

						if (next is null)
						{
							break;
						}

						if (isWatch)
						{
							next.ContinueFrom(profile);
						}
						else
						{
							next.TakeOverFrom(profile);
						}

						host.OfferTelemetry(next.ReportTo);
						host.OfferTuning(next.IsTunable ? next.TryTune : null);
						var old = profile;
						profile = next;
						old.Dispose();
					}
				}
			}
			finally
			{
				profile.Dispose();
				// Releases what is still held down, before the host hears that everything is released.
				keptOutputs?.Invoke()?.Dispose();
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
	/// <returns>Without a next one, the host said stop, or wants the outputs for another process.</returns>
	private static (ProfileRuntime<TInputDevice, TOutputDevice>? Next, bool IsRelease) RunUntilNext<TInputDevice, TOutputDevice>(
		ProfileRuntime<TInputDevice, TOutputDevice> profile, Func<ProfileRuntime<TInputDevice, TOutputDevice>> build, IRunnerHost host,
		bool keepsRunning, CancellationToken stop)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		// If running fails, the process ends, and with it whatever is still being built. So nothing cleans up for that.
		var end = CancellationTokenSource.CreateLinkedTokenSource(stop);
		var building = Task.Run(async () =>
		{
			try
			{
				return await BuildNextAsync(build, host, keepsRunning, stop).ConfigureAwait(false);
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

	private static async Task<(ProfileRuntime<TInputDevice, TOutputDevice>? Next, bool IsRelease)> BuildNextAsync<TInputDevice, TOutputDevice>(
		Func<ProfileRuntime<TInputDevice, TOutputDevice>> build, IRunnerHost host, bool keepsRunning, CancellationToken stop)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		while (true)
		{
			try
			{
				do
				{
					await host.ReloadAskedAsync(stop).ConfigureAwait(false);
					if (keepsRunning && host.TakeRelease())
					{
						return (null, true);
					}
				} while (!host.TakeReload());
			}
			catch (OperationCanceledException)
			{
				return (null, false);
			}

			try
			{
				var next = build();
				while (host.TakeReload())
				{
					// The file has changed once more in the meantime.
					next.Dispose();
					next = build();
				}

				return (next, false);
			}
			// Like the first build: the message is all that the user gets to see.
			catch (Exception exception) when (keepsRunning)
			{
				host.Report(new(RunnerStatus.ReloadFailed, exception.Message));
			}
		}
	}
}
