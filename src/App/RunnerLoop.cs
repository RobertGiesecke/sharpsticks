using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis;
using SharpSticks.OutputAbstractions;
// Also a global using of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>Ends a profile's process from one of its own steps.</summary>
internal static class RunnerStop
{
	public static void Cancel(CancellationTokenSource? stop)
	{
		try
		{
			stop?.Cancel();
		}
		catch (ObjectDisposedException)
		{
			// It has ended in the meantime.
		}
	}
}

/// <summary>A profile's process from start to end, for any devices.</summary>
internal static class RunnerLoop
{
	/// <summary>
	/// Runs until the host says stop. A profile that is only watched is also replaced by what its file says
	/// now when the host asks for that, without a pause in its live values. So is one that runs for real and keeps
	/// its outputs: the new state takes them over, and what both hold down is never let go. If only names have changed, it goes on as it is.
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
		var closing = Task.CompletedTask;
		var pauses = new PauseNews(host);
		try
		{
			// Before reading the file, which then has everything that was asked for until now.
			host.TakeReload();
			var profile = build();
			try
			{
				host.OfferHoldBack(holdsBack => profile.HoldsInputBack = holdsBack);
				if (host.Handover is { } handover)
				{
					if (isWatch)
					{
						profile.ShowPaused(handover);
					}
					else
					{
						profile.TakeOver(handover);
					}
				}

				OfferMode(profile, host);
				host.OfferTelemetry(profile.ReportTo);
				host.OfferTuning(profile.IsTunable ? profile.TryTune : null);
				host.OfferOutputTest(isWatch ? null : profile.TestOutput);
				host.OfferSend(isWatch ? null : profile.Send);
				FollowDevices(profile, host);
				if (!isWatch)
				{
					profile.PauseButtonChanged += pauses.Set;
				}

				host.Report(new(RunnerStatus.Running));
				if (!isWatch && !profile.MissingDevices.IsEmpty)
				{
					host.WaitsFor([..profile.MissingDevices.Select(profile.NameOf)]);
				}

				if (!isWatch && profile.FindCompanionProblems() is { IsEmpty: false } problems)
				{
					host.ReportProblems(problems);
				}

				if (!isWatch && keptOutputs is null)
				{
					// Two of them at the same time would both want the output devices.
					profile.Run(stop.Token);
				}
				else
				{
					// A watched profile that can't be built ends, and its watcher starts it again when the file is right.
					// One that runs for real goes on as it is: its outputs must not let go because of a mistake in a file.
					while (true)
					{
						var (next, isRelease, outputs, isWhere) = RunUntilNext(profile, build, host, keepsRunning: !isWatch, stop.Token);
						if (outputs is not null)
						{
							MoveOutputs(profile, outputs, host);
							continue;
						}

						if (isWhere)
						{
							host.Report(new(RunnerStatus.Where, RunnerMessage.ToText(profile.CaptureHandover())));
							continue;
						}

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

						OfferMode(next, host);
						host.OfferTelemetry(next.ReportTo);
						host.OfferTuning(next.IsTunable ? next.TryTune : null);
						host.OfferOutputTest(isWatch ? null : next.TestOutput);
						host.OfferSend(isWatch ? null : next.Send);
						FollowDevices(next, host);
						if (!isWatch)
						{
							next.PauseButtonChanged += pauses.Set;
						}

						var old = profile;
						profile = next;
						// What an extension has open can take long to close. Here, the new state would stand still for that.
						closing = CloseAsync(closing, old.DisposeAllButExtensions());
						if (!isWatch && profile.IsPaused)
						{
							// Its mode may be gone, and it goes on somewhere else then, also if the mode is back later.
							host.Report(new(RunnerStatus.Where, RunnerMessage.ToText(profile.CaptureHandover())));
						}
					}
				}
			}
			finally
			{
				profile.Dispose();
				// Releases what is still held down, before the host hears that everything is released.
				keptOutputs?.Invoke()?.Dispose();
				closing.Wait();
			}
		}
		catch (OutputDeviceInUseException exception)
		{
			host.Report(new(RunnerStatus.OutputsTaken, exception.Message) { TakenDevice = exception.DeviceId });
			return 1;
		}
		// Everything ends up here on purpose: the message is all that the user gets to see.
		catch (Exception exception)
		{
			host.Report(new(RunnerStatus.Failed, exception.Message) { Obstacle = (exception as RunObstacleException)?.Obstacle });
			return 1;
		}

		host.Report(new(RunnerStatus.Stopped));
		return 0;
	}

	/// <summary>Never fails: the state that they belong to doesn't run anymore, and the new one works without them.</summary>
	private static Task CloseAsync(Task before, IDisposable extensions) => Task.Run(async () =>
	{
		await before.ConfigureAwait(false);
		try
		{
			extensions.Dispose();
		}
		catch (Exception exception)
		{
			Console.Error.WriteLine($"An extension could not be closed: {exception.Message}");
		}
	});

	private static void OfferMode<TInputDevice, TOutputDevice>(ProfileRuntime<TInputDevice, TOutputDevice> profile, IRunnerHost host)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice => host.OfferMode(() => profile.ChosenMode);

	/// <summary>Only a profile that runs says what happens to its devices. For one that is watched, the app looks itself.</summary>
	private static void FollowDevices<TInputDevice, TOutputDevice>(ProfileRuntime<TInputDevice, TOutputDevice> profile, IRunnerHost host)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		if (typeof(TOutputDevice) != typeof(WatchOutputDevice))
		{
			profile.DeviceChanged += host.ReportDevice;
			host.AssignDevicesWith(profile.AssignDevice);
		}
	}

	/// <summary>
	/// Another profile runs or has run: this one gives some of its outputs up, or takes them back. It is paused all the
	/// time, and runs again afterwards, so that it hears of its end, a new file, and when to go on.
	/// </summary>
	private static void MoveOutputs<TInputDevice, TOutputDevice>(ProfileRuntime<TInputDevice, TOutputDevice> profile, OutputsRequest request, IRunnerHost host)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		if (!request.IsBack)
		{
			// The loop may have ended before it saw that it is to pause.
			profile.PauseNow();
			profile.ReleaseOutputs(request.DeviceIds);
			host.Report(new(RunnerStatus.Yielded, RunnerMessage.ToText(profile.CaptureHandover())));
			return;
		}

		try
		{
			if (host.GoesOnWith(request))
			{
				profile.ReclaimOutputsAndResume(request.DeviceIds);
			}
			else
			{
				profile.ReclaimOutputs(request.DeviceIds);
			}
		}
		// Usually another program has one of them. The message is all that the user gets to see. If it fails later than that, it ends.
		catch (Exception exception) when (profile.IsPaused)
		{
			host.Report(new(RunnerStatus.RegainFailed, exception.Message) { TakenDevice = (exception as OutputDeviceInUseException)?.DeviceId });
			return;
		}

		host.OutputsAreBack(request);
		host.Report(new(RunnerStatus.Regained));
	}

	/// <summary>Why the profile stopped running.</summary>
	/// <param name="Next">Its next state, which takes over.</param>
	/// <param name="IsRelease">Its outputs are wanted by another process of the same profile.</param>
	/// <param name="Outputs">Some of them are wanted by another profile, or are free again.</param>
	/// <param name="IsWhere">Somebody wants to know where it is.</param>
	/// <remarks>Without any of them, the host said stop.</remarks>
	private readonly record struct NextStep<TInputDevice, TOutputDevice>(ProfileRuntime<TInputDevice, TOutputDevice>? Next, bool IsRelease = false, OutputsRequest? Outputs = null, bool IsWhere = false)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice;

	/// <summary>Runs the profile until its next state is ready to take over. Opening the devices takes a moment, in which the old one goes on.</summary>
	private static NextStep<TInputDevice, TOutputDevice> RunUntilNext<TInputDevice, TOutputDevice>(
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
				return await BuildNextAsync(profile, build, host, keepsRunning, stop).ConfigureAwait(false);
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

	private static async Task<NextStep<TInputDevice, TOutputDevice>> BuildNextAsync<TInputDevice, TOutputDevice>(
		ProfileRuntime<TInputDevice, TOutputDevice> profile, Func<ProfileRuntime<TInputDevice, TOutputDevice>> build, IRunnerHost host, bool keepsRunning, CancellationToken stop)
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
						return new(null, IsRelease: true);
					}

					if (keepsRunning && host.TakeOutputsRequest() is { } outputs)
					{
						return new(null, Outputs: outputs);
					}

					if (keepsRunning && host.TakeWhere())
					{
						return new(null, IsWhere: true);
					}
				} while (!host.TakeReload());
			}
			catch (OperationCanceledException)
			{
				return new(null);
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

				// A paused one holds nothing that could be lost, and says where it is once the next state has taken over.
				if (keepsRunning && !profile.IsPaused && next.RunsLike(profile))
				{
					next.Dispose();
					host.GoesOnAsItIs();
					continue;
				}

				return new(next);
			}
			// Like the first build: the message is all that the user gets to see.
			catch (Exception exception) when (keepsRunning)
			{
				host.Report(new(RunnerStatus.ReloadFailed, exception.Message));
			}
		}
	}

	/// <summary>
	/// Tells the host when the button that pauses the profile does so. The loop of the profile only leaves the news here: writing them can
	/// take a moment.
	/// </summary>
	private sealed class PauseNews(IRunnerHost host) : IThreadPoolWorkItem
	{
		private readonly Lock _Gate = new();
		private volatile bool _IsPaused;
		private bool _Told;
		private int _IsQueued;

		/// <summary>From the thread of the loop.</summary>
		public void Set(bool isPaused)
		{
			_IsPaused = isPaused;
			if (Interlocked.Exchange(ref _IsQueued, 1) == 0)
			{
				ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
			}
		}

		void IThreadPoolWorkItem.Execute()
		{
			Interlocked.Exchange(ref _IsQueued, 0);
			lock (_Gate)
			{
				var isPaused = _IsPaused;
				if (isPaused != _Told)
				{
					_Told = isPaused;
					host.Report(new(isPaused ? RunnerStatus.PausedByButton : RunnerStatus.PauseButtonOff));
				}
			}
		}
	}
}
