using System.Runtime.CompilerServices;
using SharpSticks.Profiles;

namespace SharpSticks.Console;

/// <summary>What SharpSticks.Console has, so that a script compiles, but nothing here can start a profile.</summary>
public static class FactoryExtensions
{
	internal static NotSupportedException RunsNothing() =>
		new("The script starts its runtime itself, so its setup can't be exported. Only a script that calls BuildAndRunAsConsole can be.");

	extension<TInputDevice, TOutputDevice>(ICombinedDeviceFactory<TInputDevice, TOutputDevice> factory)
		where TInputDevice : JoystickDevice, IJoystickDeviceWithFactory<TInputDevice>
		where TOutputDevice : OutputDevice, IOutputDeviceWithFactory<TOutputDevice>
	{
		/// <summary>Writes the setup to the standard output as a profile and ends the program. Opens no output device.</summary>
		public static void BuildAndRunAsConsole(
			ConsoleExtensions<TInputDevice, TOutputDevice>.BuildOptions buildOptions,
			DebugLogger? debugLogger = null)
		{
			var code = Export<TInputDevice, TOutputDevice>(buildOptions, System.Console.Out, System.Console.Error);
			// Nothing after this call may run: a script can start its profile again and again.
			Environment.Exit(code);
		}

		internal static int Export(ConsoleExtensions<TInputDevice, TOutputDevice>.BuildOptions options, TextWriter output, TextWriter messages) =>
			ExportCommand.Run(() => ExportSource(options), output, messages);

		private static ProfileExportSource ExportSource(ConsoleExtensions<TInputDevice, TOutputDevice>.BuildOptions options) => new()
		{
			Name = options.Name,
			Routes = options.Routes,
			Layers = options.Layers,
			Outputs = options.Outputs,
			ReadBack = options.ReadBack,
			WhilePaused = options.WhilePaused,
			SmoothedOutputs = options.SmoothedOutputs,
			Defaults = options.Defaults,
			DefaultsOfThisPc = options.DefaultsOfThisPc,
			Companions = options.Companions,
			AtStart = options.AtStart,
			MainLayer = options.MainLayer,
			StartLayer = options.StartLayer,
			LastLayer = options.LastLayer,
			PauseWhilePressed = options.PauseWhilePressed,
			CustomTypes = options.CustomTypes as CustomKinds,
			Script = ExportCommand.ScriptName,
			Library = ExportCommand.LibraryVersion,
			ExportedAt = DateTimeOffset.UtcNow,
			Notes =
			[
				..options.PauseWhen is null && options.PauseUnless is null ? [] : (OriginNoteDto[])
					[ExportCommand.NotExported("pause", "when the script pauses. In the app, the programs in the \"Profile\" tab decide that")],
				..options.RunEventFactory is null ? [] : (OriginNoteDto[])
					[ExportCommand.NotExported("runEventFactory", "RunEventFactory, for example an overlay")],
				..options.InputSynthesizer is null ? [] : (OriginNoteDto[])
					[ExportCommand.NotExported("inputSynthesizer", "the script's own InputSynthesizer")],
				..options.MacroHost is null ? [] : (OriginNoteDto[])
					[ExportCommand.NotExported("macroHost", "the script's own MacroHost")],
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

		/// <exception cref="NotSupportedException">Always: this library runs nothing.</exception>
		[OverloadResolutionPriority(2)]
		public static IOutputRuntimeContext<TInputDevice, TOutputDevice> Build(
			ConsoleExtensions<TInputDevice, TOutputDevice>.BuildOptions buildOptions) => throw RunsNothing();

		/// <exception cref="NotSupportedException">Always: this library runs nothing.</exception>
		[OverloadResolutionPriority(2)]
		public static IOutputRuntimeContext<TInputDevice, TOutputDevice> BuildFromConfig(
			AppConfig config) => throw RunsNothing();
	}
}