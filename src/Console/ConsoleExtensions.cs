using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.Console;

/// <remarks>Also part of SharpSticks.ScriptExport, which has the same surface as this library.</remarks>
public static class ConsoleExtensions<TInputDevice, TOutputDevice>
	where TInputDevice : JoystickDevice, IJoystickDeviceWithFactory<TInputDevice>
	where TOutputDevice : OutputDevice, IOutputDeviceWithFactory<TOutputDevice>
{
	public readonly record struct BuildOptions()
	{
		public required string Name { get; init; }
		public DebugLogger? DebugLogger { get; init; }
		public IOutputDeviceFactory<TOutputDevice>? OutputDeviceFactory { get; init; }

		/// <summary>
		/// Can be used to register events that run before and after the main run loop.
		/// With support to pass state from the before to the after event
		/// </summary>
		public Func<IOutputRuntimeContext<TInputDevice, TOutputDevice>, ImmutableArray<IRuntimeEventInstance?>>?
			RunEventFactory { get; init; }

		/// <summary>
		/// OS keyboard/mouse sink for key/mouse macro actions. Leave null to use the
		/// output backend's default (<see cref="IOutputDeviceFactory.InputSynthesizer"/>);
		/// set it to override, or to opt out with a no-op.
		/// </summary>
		public IInputSynthesizer? InputSynthesizer { get; init; }

		/// <summary>
		/// Initialize the synthesizer's backend at startup (the Linux uinput device,
		/// etc.). Default true. Set false on a profile that doesn't synthesize input
		/// to keep the synthetic device from being created.
		/// </summary>
		public bool InitializeInputSynthesizer { get; init; } = true;

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.MacroHost"/>
		public IMacroHost? MacroHost { get; init; }

		/// <summary>
		/// System mouse, keyboard and process watcher. Leave null to use the input
		/// backend's default (<see cref="IJoystickDeviceFactory.HostInput"/>).
		/// </summary>
		public IHostInputFactory? HostInput { get; init; }

		/// <summary>
		/// Keeps the script going when a device is pulled out, and gives the device back to its routes when it returns
		/// (<see cref="DeviceSupervisor{TInputDevice,TOutputDevice}"/>). Default true.
		/// </summary>
		public bool SuperviseDevices { get; init; } = true;

		public ImmutableArray<TInputDevice>? ConnectedDevices { get; init; }
		public ImmutableArray<IConfigurableRoute> Routes { get; init; } = [];
		public ImmutableArray<Layer> Layers { get; init; } = [];

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.Outputs"/>
		public ImmutableArray<OutputRules> Outputs { get; init; } = [];

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.PossibleCircles"/>
		public PossibleCircles PossibleCircles { get; init; } = PossibleCircles.Report;

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.ReadBack"/>
		public ImmutableArray<ReadBackControl> ReadBack { get; init; } = [];

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.PauseWhen"/>
		public IConditionSource? PauseWhen { get; init; }

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.PauseUnless"/>
		public IConditionSource? PauseUnless { get; init; }

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.PauseWhilePressed"/>
		public IButtonSource? PauseWhilePressed { get; init; }

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.StartLayer"/>
		public LayerReference? StartLayer { get; init; }

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.LastLayer"/>
		public ILastLayer? LastLayer { get; init; }

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.PauseDelay"/>
		public TimeSpan? PauseDelay { get; init; }

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.WhilePaused"/>
		public ImmutableArray<PausedAxisOutput> WhilePaused { get; init; } = [];

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.SmoothedOutputs"/>
		public ImmutableArray<SmoothedAxisOutput> SmoothedOutputs { get; init; } = [];

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.AtStart"/>
		public ImmutableArray<StartAxisOutput> AtStart { get; init; } = [];

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.Defaults"/>
		public ImmutableArray<SharedSettings> Defaults
		{
			get;
			init
			{
				field = value;
				_TakeSettings = TakeSettings;
			}
		} = [];

		/// <inheritdoc cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.DefaultsOfThisPc"/>
		public SettingsOfThisPc? DefaultsOfThisPc
		{
			get;
			init
			{
				field = value;
				_TakeSettings = TakeSettings;
			}
		}

		// Only a script that sets one of the two refers to what puts them together, so all others stay as small as they are.
		private readonly Func<ImmutableArray<SharedSettings>, SettingsOfThisPc?, RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice>, RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice>>? _TakeSettings = null;

		private static RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice> TakeSettings(
			ImmutableArray<SharedSettings> defaults, SettingsOfThisPc? ofThisPc, RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice> options) =>
			options with { Defaults = defaults, DefaultsOfThisPc = ofThisPc };

		internal RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice> WithSettings(RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice> options) =>
			_TakeSettings?.Invoke(Defaults, DefaultsOfThisPc, options) ?? options;

		/// <summary>
		/// What runs for as long as the setup does, such as an extension that hides the real sticks from the game. They start before the input
		/// devices are opened and end after they are closed. What is wrong with one is written to the console.
		/// </summary>
		public ImmutableArray<IProfileCompanion> Companions { get; init; } = [];

		/// <summary>Only for its actions, such as those that run at the start. Its name stays the one of <see cref="Layer.Main"/>.</summary>
		public Layer? MainLayer { get; init; }

		/// <summary>
		/// The script's own types with <see cref="DeriveConfigAttribute"/>: <c>CustomTypes.All</c>. Only for
		/// importing the script as a profile. Without it they become placeholders there.
		/// </summary>
		public ICustomTypes? CustomTypes { get; init; }
	}

	public static PooledList<TInputDevice> EnumerateConnectedDevices() =>
		TInputDevice.Factory.EnumerateConnectedInputDevices();

	public static void BuildAndRunAsConsole(BuildOptions buildOptions,
		DebugLogger? debugLogger = null)
	{
		// ReSharper disable once InvokeAsExtensionMember
		FactoryExtensions.BuildAndRunAsConsole<TInputDevice, TOutputDevice>(buildOptions, debugLogger);
	}

	[OverloadResolutionPriority(2)]
	public static IOutputRuntimeContext<TInputDevice, TOutputDevice> BuildRuntime(
		BuildOptions buildOptions)
	{
		// ReSharper disable once InvokeAsExtensionMember
		return FactoryExtensions.Build<TInputDevice, TOutputDevice>(buildOptions);
	}
}
