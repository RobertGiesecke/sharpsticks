using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using SharpSticks.Profiles;

namespace SharpSticks.Console;

public static class FactoryExtensions
{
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

			if (TryExport(effectiveOptions) || TryRunSetupSubcommand(effectiveOptions))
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

		private static bool TryExport(ConsoleExtensions<TInputDevice, TOutputDevice>.BuildOptions options)
		{
			var args = Environment.GetCommandLineArgs();
			if (args.Length < 2 || !string.Equals(args[1], ExportCommand.Verb, StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}

			// Not Environment.Exit: code after this call runs like after Ctrl+C.
			Environment.ExitCode = ExportCommand.Run(args.AsSpan(2), () => ExportSource(options),
				System.Console.Out, System.Console.Error);
			return true;
		}

		private static ProfileExportSource ExportSource(ConsoleExtensions<TInputDevice, TOutputDevice>.BuildOptions options) => new()
		{
			Name = options.Name,
			Routes = options.Routes,
			Layers = options.Layers,
			ReadBack = options.ReadBack,
			MainLayer = options.MainLayer,
			CustomTypes = options.CustomTypes,
			Script = ExportCommand.ScriptName,
			Library = ExportCommand.LibraryVersion,
			ExportedAt = DateTimeOffset.UtcNow,
			Notes =
			[
				..options.RunEventFactory is null ? [] : (OriginNoteDto[])
					[ExportCommand.NotExported("runEventFactory", "RunEventFactory, for example an overlay")],
				..options.InputSynthesizer is null ? [] : (OriginNoteDto[])
					[ExportCommand.NotExported("inputSynthesizer", "the script's own InputSynthesizer")],
				..options.HostInput is null ? [] : (OriginNoteDto[])
					[ExportCommand.NotExported("hostInput", "the script's own HostInput")],
				..options.DebugLogger is null ? [] : (OriginNoteDto[])
					[ExportCommand.NotExported("debugLogger", "the script's own DebugLogger")],
				..options.OutputDeviceFactory is null || ReferenceEquals(options.OutputDeviceFactory, TOutputDevice.Factory)
					? []
					: (OriginNoteDto[])[ExportCommand.NotExported("outputDeviceFactory", "the script's own OutputDeviceFactory")],
			],
			ConnectedInputs = ExportCommand.Snapshot(static () => TInputDevice.Factory.EnumerateAvailableInputs()),
			ConnectedOutputs = ExportCommand.Snapshot(static () => TOutputDevice.Factory.EnumerateAvailableOutputs()),
		};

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
			using var connectedDevices = buildOptions.ConnectedDevices is null
				? TInputDevice.Factory.EnumerateConnectedInputDevices()
				: null;

			return RuntimeBuilder.Build(
				EnsureOutputDeviceFactory(
					CopyOptions(
						buildOptions,
						connectedDevices)));
		}

		internal static RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice> CopyOptions(
			ConsoleExtensions<TInputDevice, TOutputDevice>.BuildOptions o,
			PooledList<TInputDevice>? joystickDevices) => new()
		{
			Name = o.Name,
			DebugLogger = o.DebugLogger,
			OutputDeviceFactory = o.OutputDeviceFactory,
			InputSynthesizer = o.InputSynthesizer,
			InitializeInputSynthesizer = o.InitializeInputSynthesizer,
			HostInput = o.HostInput ?? TInputDevice.Factory.HostInput,
			ConnectedDevices = o.ConnectedDevices ?? [.. joystickDevices!],
			Routes = o.Routes,
			Layers = o.Layers,
			PossibleCircles = o.PossibleCircles,
			ReadBack = o.ReadBack,
			MainLayer = o.MainLayer ?? Layer.Main,
		};


		[OverloadResolutionPriority(2)]
		public static IOutputRuntimeContext<TInputDevice, TOutputDevice> BuildFromConfig(
			AppConfig config)
		{
			var buildOptions = EnsureOutputDeviceFactory(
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