using System.Collections.Immutable;

namespace SharpSticks.LinuxOutput;

/// One-time setup steps required before <see cref="LinuxOutputDeviceFactory"/> can be used
/// from a non-root process. Invoked via <c>setup uinput</c> on the host program's CLI.
/// <see cref="UinputSetup"/> does the work, as for the app.
public static class LinuxOutputSetup
{
	internal const string SubcommandName = UinputSetup.Name;

	/// Allow the user to make virtual devices, and then validate
	/// that each output device declared by the host's routes can actually be created via
	/// uinput. <paramref name="outputButtons"/>/<paramref name="axisRoutes"/> are filtered to
	/// the deviceIds we'll be creating; the implementation groups by OutputBinding.OutputDeviceId
	/// and runs one create/destroy cycle per distinct device.
	public static void Run(
		IReadOnlyCollection<OutputButtonBinding> outputButtons,
		IReadOnlyCollection<AxisRoute> axisRoutes,
		IReadOnlyCollection<int> macroButtonNumbers)
	{
		if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
		{
			Console.Error.WriteLine("setup uinput only works on Linux.");
			Environment.Exit(2);
		}

		// The program, "setup" and "uinput" come first.
		if (SetupOptions.Parse(Environment.GetCommandLineArgs().AsSpan(3..)) is not { } options)
		{
			Console.Error.WriteLine("setup uinput knows --check, --yes and --remove.");
			Environment.Exit(2);
			return;
		}

		var system = new LinuxSetupSystem();
		var setup = new UinputSetup(system, Environment.ProcessPath ?? "sharpsticks");
		// Scripts were always started as root for this, and can be. They go on then, also if the user has to restart the PC first.
		var isDone = system.IsRoot && options is { IsCheck: false, IsRemove: false }
			? setup.ApplyAsRoot(Console.Out) != SetupOutcome.Failed
			: setup.Run(options, Console.In, Console.Out) == 0;
		if (!isDone)
		{
			Environment.Exit(3);
		}

		if (!options.IsRemove)
		{
			ValidateOutputDevices(outputButtons, axisRoutes);
		}
	}

	private static void ValidateOutputDevices(
		IReadOnlyCollection<OutputButtonBinding> outputButtons,
		IReadOnlyCollection<AxisRoute> axisRoutes)
	{
		var deviceIds = outputButtons.Select(static b => b.OutputDeviceId)
			.Concat(axisRoutes.Select(static r => r.OutputBinding.OutputDeviceId))
			.Distinct()
			.OrderBy(static id => id)
			.ToArray();

		if (deviceIds.Length == 0)
		{
			Console.WriteLine("  i no output devices declared in routes; skipping per-device validation");
			return;
		}

		var factory = LinuxOutputDeviceFactory.Instance;
		foreach (var deviceId in deviceIds)
		{
			var deviceButtons = outputButtons.Where(b => b.OutputDeviceId == deviceId).ToArray();
			var deviceAxes = axisRoutes.Where(r => r.OutputBinding.OutputDeviceId == deviceId).ToArray();

			// Mirror the runtime merge (RuntimeBuilder) so the probe validates the same device the
			// profile will create: full declared capability unioned with the routed buttons/axes.
			// macroButtonNumbers carries no device id (and callers pass none for setup), so it can't
			// be attributed to a specific device — validating direct-route buttons + the declared
			// capacity is enough, and a declared count already covers any macro button within range.
			var buttonCount = 0u;
			var declaredAxes = ImmutableArray<Axis>.Empty;
			if (DeclaredOutputDevices.TryGet(deviceId, out var declared))
			{
				declaredAxes = declared.Axes;
				buttonCount = declared.ButtonCount;
				foreach (var button in deviceButtons)
				{
					buttonCount = Math.Max(buttonCount, (uint)button.ButtonNumber);
				}
			}

			var axisCount = deviceAxes.Select(r => r.OutputBinding.Axis).Concat(declaredAxes).Distinct().Count();
			var reportedButtons = buttonCount > 0 ? (int)buttonCount : deviceButtons.Length;

			try
			{
				using var probe = factory.EnumerateConnectedOutputDevices(
					[new(deviceId, deviceButtons, deviceAxes, [])
					{
						ButtonCount = buttonCount,
						DeclaredAxes = declaredAxes,
						HatCount = declared.HatCount,
					}]);
				Console.WriteLineInterpolated(
					$"  ✓ output device {deviceId} created + destroyed " +
					$"({axisCount} axes, {reportedButtons} buttons)");
			}
			catch (Exception ex)
			{
				Console.Error.WriteLineInterpolated($"  ✗ output device {deviceId}: {ex.Message}");
				Environment.Exit(4);
			}
		}
	}
}
