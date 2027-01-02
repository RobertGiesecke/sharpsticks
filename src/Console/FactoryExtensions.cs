using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace SharpSticks.Console;

public static class FactoryExtensions
{
	/// <summary>
	/// The app exports a script by building it with SharpSticks.ScriptExport in place of this library. Whoever asks this
	/// one for it, such as an older app, must not get a running profile that takes the output devices.
	/// </summary>
	/// <param name="args">With the program as the first one.</param>
	internal static bool RefusesExport(string[] args, TextWriter errors)
	{
		if (args.Length < 2 || !string.Equals(args[1], "export", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}

		errors.WriteLine("This program can't export its setup. Import the script in the SharpSticks editor.");
		// Not Environment.Exit: code after this call runs like after Ctrl+C.
		Environment.ExitCode = 1;
		return true;
	}

	extension<TInputDevice, TOutputDevice>(ICombinedDeviceFactory<TInputDevice, TOutputDevice> factory)
		where TInputDevice : JoystickDevice, IJoystickDeviceWithFactory<TInputDevice>
		where TOutputDevice : OutputDevice, IOutputDeviceWithFactory<TOutputDevice>
	{
		public static void BuildAndRunAsConsole(
			ConsoleExtensions<TInputDevice, TOutputDevice>.BuildOptions buildOptions,
			DebugLogger? debugLogger = null)
		{
			var effectiveOptions = buildOptions switch
			{
				{ OutputDeviceFactory: null } => buildOptions with
				{
					OutputDeviceFactory = TOutputDevice.Factory,
				},
				_ => buildOptions,
			};

			if (RefusesExport(Environment.GetCommandLineArgs(), System.Console.Error) || TryRunSetupSubcommand(effectiveOptions))
			{
				return;
			}

			using var runtimeMapping = Build(effectiveOptions);


			using PooledList<IRuntimeEventInstance>? eventInstances =
				effectiveOptions.RunEventFactory is null
					? null
					: new(ClearMode.Always);

			if (effectiveOptions.RunEventFactory is not null)
			{
				var r = effectiveOptions.RunEventFactory(runtimeMapping);

				foreach (var t in r)
				{
					if (t is not null)
					{
						eventInstances!.Add(t);
					}
				}
			}

			using var supervisor = effectiveOptions.SuperviseDevices
				? new DeviceSupervisor<TInputDevice, TOutputDevice>(runtimeMapping, TInputDevice.Factory, TInputDevice.Factory.WatchDevices())
				: null;
			supervisor?.Changed += static change => System.Console.Error.WriteLine(change switch
			{
				{ Kind: DeviceEventKind.Lost } => $"'{change.ProductName}' (device {change.Slots[0]}) is disconnected. Its buttons are released and its axes are in neutral.",
				{ Kind: DeviceEventKind.Reconnected } => $"'{change.ProductName}' (device {change.Slots[0]}) is back.",
				_ => $"{change.Candidates.Length} connected devices could be '{change.ProductName}' (device {string.Join(", ", change.Slots)}). None is used: unplug the others, or start again.",
			});
			runtimeMapping.RunAsConsole(debugLogger, runtimeEventInstances: eventInstances);
		}

		private static bool TryRunSetupSubcommand(ConsoleExtensions<TInputDevice, TOutputDevice>.BuildOptions options)
		{
			var args = Environment.GetCommandLineArgs();
			if (args.Length < 3 || !string.Equals(args[1], "setup", StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}

			var subcommand = args[2];
			// ReSharper disable once SuspiciousTypeConversion.Global
			if (options.OutputDeviceFactory is not ISupportsOutputSetup setupCapable)
			{
				System.Console.Error.WriteLine(
					$"The configured output device factory does not support setup subcommands.");
				Environment.Exit(2);
				return true;
			}

			if (!string.Equals(setupCapable.SetupSubcommandName, subcommand, StringComparison.OrdinalIgnoreCase))
			{
				System.Console.Error.WriteLine(
					$"Unknown setup subcommand '{subcommand}'. " +
					$"This factory supports: {setupCapable.SetupSubcommandName}");
				Environment.Exit(2);
				return true;
			}

			var routes = options.Routes.Select(route => route is LayeredRoute layered ? layered.Route : route).ToArray();
			var outputButtons = routes.OfType<ButtonToTargetRoute>().Select(route => route.Target)
				.Concat(routes.OfType<AxisZoneRoute>().Select(route => route.Target))
				.OfType<OutputButtonBinding>()
				.ToArray();
			var axisRoutes = routes.OfType<AxisRoute>().ToArray();
			// Macro-only output buttons are discovered by walking IMacroAction.FillOutputs;
			// not extracted here. Setup only needs to validate that buttons declared in
			// direct routes can be created.
			setupCapable.RunSetup(outputButtons, axisRoutes, []);
			return true;
		}


		[OverloadResolutionPriority(2)]
		public static IOutputRuntimeContext<TInputDevice, TOutputDevice> Build(
			ConsoleExtensions<TInputDevice, TOutputDevice>.BuildOptions buildOptions)
		{
			if (buildOptions.ConnectedDevices is null)
			{
				ConnectedInputDevices.Source = TInputDevice.Factory;
			}

			// Before any device is opened: one of them may have to make that possible.
			var companions = buildOptions.Companions.IsDefaultOrEmpty ? null : ConsoleCompanions.Start(buildOptions.Name, buildOptions.Companions,
				SetupInputs.DeviceIdsOf(buildOptions.Routes, buildOptions.Outputs), TInputDevice.Factory.EnumerateAvailableInputs(), System.Console.Error);
			try
			{
				using var connectedDevices = buildOptions.ConnectedDevices is null
					? TInputDevice.Factory.EnumerateConnectedInputDevices()
					: null;

				return RuntimeBuilder.Build(
					ConsoleExtensions.EnsureOutputDeviceFactory(
						CopyOptions(
							buildOptions,
							connectedDevices)) with { Companions = companions });
			}
			catch
			{
				companions?.Dispose();
				throw;
			}
		}

		internal static RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice> CopyOptions(
			ConsoleExtensions<TInputDevice, TOutputDevice>.BuildOptions o,
			PooledList<TInputDevice>? joystickDevices) => o.WithSettings(new()
		{
			Name = o.Name,
			DebugLogger = o.DebugLogger,
			OutputDeviceFactory = o.OutputDeviceFactory,
			InputSynthesizer = o.InputSynthesizer,
			InitializeInputSynthesizer = o.InitializeInputSynthesizer,
			MacroHost = o.MacroHost,
			HostInput = o.HostInput ?? TInputDevice.Factory.HostInput,
			ConnectedDevices = o.ConnectedDevices ?? [.. joystickDevices!],
			Routes = o.Routes,
			Layers = o.Layers,
			Outputs = o.Outputs,
			PossibleCircles = o.PossibleCircles,
			ReadBack = o.ReadBack,
			PauseWhen = o.PauseWhen,
			PauseUnless = o.PauseUnless,
			PauseWhilePressed = o.PauseWhilePressed,
			StartLayer = o.StartLayer,
			LastLayer = o.LastLayer,
			PauseDelay = o.PauseDelay,
			WhilePaused = o.WhilePaused,
			SmoothedOutputs = o.SmoothedOutputs,
			AtStart = o.AtStart,
			MainLayer = o.MainLayer ?? Layer.Main,
		});


		[OverloadResolutionPriority(2)]
		public static IOutputRuntimeContext<TInputDevice, TOutputDevice> BuildFromConfig(
			AppConfig config)
		{
			var buildOptions = ConsoleExtensions.EnsureOutputDeviceFactory(
				Runtime<TInputDevice, TOutputDevice>.GetBuildOptionsFromConfig(
					config,
					TOutputDevice.Factory,
					TInputDevice.Factory));
			return Build<TInputDevice, TOutputDevice>(new()
			{
				Name = buildOptions.Name,
				DebugLogger = buildOptions.DebugLogger,
				OutputDeviceFactory = buildOptions.OutputDeviceFactory,
				HostInput = buildOptions.HostInput,
				ConnectedDevices = buildOptions.ConnectedDevices,
				Routes = buildOptions.Routes,
				Layers = buildOptions.Layers,
			});
		}
	}
}