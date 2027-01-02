using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.OutputAbstractions;

public static partial class RuntimeBuilder
{
	private static readonly TimeSpan DefaultPauseDelay = TimeSpan.FromMilliseconds(200);

	public readonly record struct BuildOptions<TInputDevice, TOutputDevice>()
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		public required string Name { get; init; }
		public DebugLogger? DebugLogger { get; init; }
		public IOutputDeviceFactory<TOutputDevice>? OutputDeviceFactory { get; init; }
		public ITimeSource? TimeSource { get; init; }

		/// <summary>
		/// OS keyboard/mouse event sink for key/mouse macro actions. Optional —
		/// leave null for profiles that don't synthesize input. A profile that
		/// uses key/mouse macro actions without one fails fast at build.
		/// </summary>
		public IInputSynthesizer? InputSynthesizer { get; init; }

		/// <summary>
		/// Whether <see cref="Runtime{TInputDevice,TOutputDevice}.Run"/> calls
		/// <see cref="IInputSynthesizer.EnsureInitialized"/> as it starts, so the
		/// backend (e.g. the Linux uinput device) is created up front and any failure
		/// surfaces at startup. Set false to defer setup to first use — e.g. a
		/// joystick-only profile that never wants the synthetic device created.
		/// Default true; no-op when there is no synthesizer.
		/// </summary>
		public bool InitializeInputSynthesizer { get; init; } = true;

		/// <summary>
		/// Plays sounds, speaks and starts programs for the macro steps that want it. Null: what the platform has
		/// (<see cref="IOutputDeviceFactory.CreateMacroHost"/>).
		/// </summary>
		public IMacroHost? MacroHost { get; init; }

		/// <summary>
		/// Minimum frame cadence while a continuous (time-integrating) route is active —
		/// relative mouse/scroll movement or an absolute-relative axis — or a macro step asks
		/// for every frame (<see cref="MacroStatus.RunAgainNextFrame"/>). The run loop wakes
		/// at least this often even without device events, so those integrators advance
		/// smoothly rather than only when a device reports. Device events still dispatch
		/// immediately; this is a floor, not a throttle. Defaults to 4 ms (~250 Hz);
		/// ignored while there is neither.
		/// </summary>
		public TimeSpan? UpdateInterval { get; init; }

		/// <summary>
		/// System mouse, keyboard and process watcher for <c>Mouse</c>, <c>Keyboard</c>
		/// and <c>ProcessEvents</c> sources. Opened only when a route uses one; a
		/// profile that uses them without a host input fails at build.
		/// </summary>
		public IHostInputFactory? HostInput { get; init; }

		/// <summary>
		/// Curves with an id can be changed while the runtime runs, see
		/// <see cref="Runtime{TInputDevice,TOutputDevice}.TryTune"/>. Each of them then reads its numbers every
		/// frame, instead of being the fastest modifier for the numbers it was built with. Off by default.
		/// </summary>
		public bool EnableLiveTuning { get; init; }

		/// <summary>Who closes the devices. With <see cref="OutputAbstractions.DeviceOwnership.Caller"/>, the runtime can be replaced on them.</summary>
		public DeviceOwnership DeviceOwnership { get; init; }

		/// <summary>
		/// Output devices that are opened by this build keep the values they have, instead of starting from their
		/// reset state: for taking over from another process that has just given them up.
		/// </summary>
		public bool KeepOutputValues { get; init; }

		/// <summary>
		/// False for a runtime that only shows or tries something. The targets that were written outside of the library
		/// then do nothing, and <see cref="ButtonTarget.CreateRuntimeSink"/> isn't called for them.
		/// </summary>
		public bool OpensExtensionOutputs { get; init; } = true;

		/// <summary>
		/// Pauses the profile while this holds, for example while another program is in front:
		/// <c>PauseWhen = ProcessEvents.For("Editor.exe").Focused</c>. See
		/// <see cref="IOutputRuntimeContext{TInputDevice,TOutputDevice}.Pause"/> for what a pause does.
		/// </summary>
		public IConditionSource? PauseWhen { get; init; }

		/// <summary>
		/// Pauses the profile while this does not hold: <c>PauseUnless = ProcessEvents.For("Game.exe").Focused</c>
		/// lets everything go while the game is not in front. With <see cref="PauseWhen"/> too, either one pauses.
		/// </summary>
		public IConditionSource? PauseUnless { get; init; }

		/// <summary>
		/// Pauses the profile while this button is pressed, at once: <c>PauseWhilePressed = stick.BindButton(8).Toggled()</c> pauses with one
		/// press and goes on with the next. Only what this button is made of is read meanwhile. It can't depend on a layer, which stays
		/// as it is during a pause.
		/// </summary>
		public IButtonSource? PauseWhilePressed { get; init; }

		/// <summary>
		/// How long a reason to pause must last before the profile pauses. Focus often leaves for a moment, for
		/// example when a notification opens. It goes on at once. 200 ms if not set.
		/// </summary>
		public TimeSpan? PauseDelay { get; init; }

		/// <summary>Output axes that don't go to their neutral position while paused, such as a throttle that stays.</summary>
		public ImmutableArray<PausedAxisOutput> WhilePaused { get; init; } = [];

		/// <summary>
		/// Output axes that are smoothed, whatever drives them: <c>SmoothedOutputs = [vJoy.BindAxis(Axis.X).Smoothed(TimeSpan.FromMilliseconds(80))]</c>.
		/// </summary>
		public ImmutableArray<SmoothedAxisOutput> SmoothedOutputs { get; init; } = [];

		/// <summary>
		/// Where output axes are until somebody moves the input of their route: <c>AtStart = [vJoy.BindAxis(Axis.Z).StartAt(-1)]</c> for a throttle
		/// that is closed at first, wherever the lever is.
		/// </summary>
		public ImmutableArray<StartAxisOutput> AtStart { get; init; } = [];

		public required ImmutableArray<TInputDevice> ConnectedDevices { get; init; }

		/// <summary>What happens if a route reads a device that is not among <see cref="ConnectedDevices"/>.</summary>
		public MissingDevices MissingDevices { get; init; } = MissingDevices.Throw;

		/// <summary>What the inputs of a device read while it is missing or can't be read.</summary>
		public LostDevices LostDevices { get; init; } = LostDevices.Neutral;
		public ImmutableArray<IConfigurableRoute> Routes { get; init; } = [];

		/// <summary>
		/// Outputs with values of their own, such as a light with a color, and what each of them shows when:
		/// <c>Outputs = [light.Show(new(gearIsDown, green), new(Layers.Combat, red))]</c>. They work in all layers.
		/// </summary>
		public ImmutableArray<OutputRules> Outputs { get; init; } = [];
		/// <summary>The layer of all routes without one. It must be named like <see cref="Layer.Main"/>.</summary>
		public Layer MainLayer { get; init; } = Layer.Main;
		public ImmutableArray<Layer> Layers { get; init; } = [];

		/// <summary>The layer that is chosen at the start, as if it had been chosen with a button. Null for the main one.</summary>
		public LayerReference? StartLayer { get; init; }

		/// <summary>
		/// Starts in the layer that was chosen last, and keeps the one that is chosen when <see cref="Runtime{TInputDevice,TOutputDevice}.Run"/>
		/// ends: <c>LastLayer = new LastLayerFile("flight.layer")</c>. <see cref="StartLayer"/> counts the first time, and if that layer is gone.
		/// </summary>
		public ILastLayer? LastLayer { get; init; }

		/// <summary>
		/// What to do about a setup that may set itself off again and again: F9 switches a layer on, and entering
		/// that layer presses F9. One that is certain to do so always fails.
		/// </summary>
		public PossibleCircles PossibleCircles { get; init; } = PossibleCircles.Report;

		/// <summary>
		/// What the setup sends and also reads again on purpose, so that it isn't reported:
		/// <c>ReadBack = [NamedKey.F9]</c>.
		/// </summary>
		public ImmutableArray<ReadBackControl> ReadBack { get; init; } = [];

		/// <summary>
		/// States that nothing in the setup uses, to show their live values. They are only worked out while somebody
		/// watches the controls (<see cref="RuntimeTrace.Watch"/>), and one that needs a device, a keyboard or a
		/// mouse that the setup doesn't read is left out.
		/// </summary>
		public ImmutableArray<IButtonSource> UnusedStates { get; init; } = [];

		/// <summary>
		/// Reads <see cref="UnusedStates"/> as if a route used them, with everything they need. For a runtime that only
		/// exists to be watched.
		/// </summary>
		public bool ReadsUnusedStates { get; init; }

		/// <summary>
		/// What runs beside the setup, already started. The runtime says what is wrong with them, see <see cref="ITraceableRuntime.ReadProblems"/>,
		/// and ends them after it has closed the devices, if it owns those. If it can't be built, they go on.
		/// </summary>
		public RunningCompanions? Companions { get; init; }

		/// <summary>
		/// Whether computed sources may open their connections to a game or to anything else outside. Without it,
		/// <see cref="IRuntimeContext.OutsideSignal"/> is null and they have no data: for a runtime that only shows what a setup would do.
		/// </summary>
		public bool OpensOutsideSources { get; init; } = true;

		/// <summary>
		/// Settings that are set once for the whole setup, such as how long a tap may last: <c>Defaults = [new TapTimes { LongestMs = 250 }]</c>.
		/// At most one of each type. A layer can have others, see <see cref="Layer.Defaults{T}(T)"/>, and a single place can have named ones.
		/// </summary>
		public ImmutableArray<SharedSettings> Defaults
		{
			get;
			init
			{
				field = value;
				SettingsStart = SettingsLevels.Start;
			}
		}

		/// <summary>
		/// What counts where <see cref="Defaults"/> say nothing: <c>DefaultsOfThisPc = SharedSettings.ReadThisPc()</c> takes what the user has set in
		/// the app for all profiles. Without it, the usual values count, and the setup works the same on every PC.
		/// </summary>
		public SettingsOfThisPc? DefaultsOfThisPc
		{
			get;
			init
			{
				field = value;
				SettingsStart = SettingsLevels.Start;
			}
		}

		/// <summary>Null if nothing has set any. So the code for the levels is only in programs that use them.</summary>
		internal Func<SettingsInput, SettingsSource>? SettingsStart { get; private init; }
	}

	/// <summary>The layer that was chosen last, if it is still there, and otherwise the one that the setup names.</summary>
	private static LayerReference? StartOf<TInputDevice, TOutputDevice>(BuildOptions<TInputDevice, TOutputDevice> options, List<Layer> layers)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice =>
		options.LastLayer?.Read() is { Length: > 0 } last && layers.Exists(layer => LayerReference.LayerNameComparer.Equals(layer, last)) ? last : options.StartLayer;

	/// <summary>Closes each of them, also if another one can't be closed, and empties the list.</summary>
	internal static void CloseAll(List<IOutsideRuntimeSource> sources)
	{
		// The last one first: it may have been made from an earlier one.
		for (var index = sources.Count - 1; index >= 0; index--)
		{
			try
			{
				sources[index].Dispose();
			}
			// It is somebody else's code. The others and the devices still have to be closed.
			catch (Exception exception)
			{
				Console.Error.WriteLine($"{sources[index].GetType().Name} could not be closed: {exception.Message}");
			}
		}

		sources.Clear();
	}

	extension<TInputDevice, TOutputDevice>(Runtime<TInputDevice, TOutputDevice>)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		public static IOutputRuntimeContext<TInputDevice, TOutputDevice> Build(
			BuildOptions<TInputDevice, TOutputDevice> options)
		{
			var optionsOutputDeviceFactory = options.OutputDeviceFactory ??
			                                 throw new ArgumentNullException(nameof(options.OutputDeviceFactory));
			var timeSource = options.TimeSource ?? StopwatchTimeSource.Instance;
			var ownsDevices = options.DeviceOwnership == DeviceOwnership.Runtime;
			// An explicit synthesizer wins; otherwise take the output backend's
			// platform default (vJoy → SendInput, uinput → uinput).
			var inputSynthesizer = options.InputSynthesizer ?? optionsOutputDeviceFactory.InputSynthesizer;

			using var connectedDevicesById = options.ConnectedDevices
				.ToPooledDictionary(device => device.DeviceId);
			using var referencedDeviceIds = new PooledSet<int>();

			var layers = new List<Layer>(options.Layers.Length + 1) { options.MainLayer };
			layers.AddRange(options.Layers);
			var routeGroups = new List<IRoute>[layers.Count];
			for (var index = 0; index < layers.Count; index++)
				routeGroups[index] = [];
			var cycles = new List<LayerCycleRoute>();
			var holds = new List<LayerHoldRoute>();
			var backs = new List<LayerBackRoute>();
			options = options with { Routes = RoutingEverything.Settle(options.Routes) };

			// By place in options.Routes. Layer controls stay at -1: nothing can replace or block them.
			var routeLayers = LayerOverrides.AreUsed(options.Routes, layers) ? new int[options.Routes.Length] : null;
			if (routeLayers is not null)
				Array.Fill(routeLayers, -1);
			var configuredIndex = -1;
			foreach (var configured in options.Routes)
			{
				configuredIndex++;
				var layerId = 0;
				IConfigurableRoute route = configured;
				if (configured is LayeredRoute layered)
				{
					route = layered.Route;
					layerId = layers.FindIndex(layer => LayerReference.LayerNameComparer.Equals(layer, layered.Layer));
					if (layerId < 0)
						throw new InvalidOperationException($"Unknown layer '{layered.Layer.LayerName}' for route.");
				}
				switch (route)
				{
					case LayerCycleRoute cycle when layerId == 0:
						cycles.Add(cycle);
						break;
					case LayerHoldRoute hold when layerId == 0:
						holds.Add(hold);
						break;
					case LayerBackRoute back when layerId == 0:
						backs.Add(back);
						break;
					case LayerCycleRoute or LayerHoldRoute or LayerBackRoute:
						throw new InvalidOperationException("Layer controls must not be assigned to a layer.");
					default:
						routeGroups[layerId].Add(route);
						if (routeLayers is not null)
							routeLayers[configuredIndex] = layerId;
						break;
				}
			}

			var mergeOptions = new MergeableObjectExtensions.MergeOrGetAllOptions { ReturnUniqueItems = true };
			var usedSourceRoutes = new List<LayerRoute<IRoute>>();
			for (var layerId = 0; layerId < layers.Count; layerId++)
			{
				if (routeLayers is not null)
				{
					var indexes = Enumerable.Range(0, routeLayers.Length).Where(index => routeLayers[index] == layerId);
					usedSourceRoutes.AddRange(LayerOverrides.Normalize(routeGroups[layerId].Zip(indexes), layerId));
					continue;
				}

				ImmutableArray<IRoute> group = [..routeGroups[layerId]];
				group = group.MergeOrGetAll(mergeOptions);
				var expanded = new List<IRoute>();
				var seen = new HashSet<IRoute>();
				foreach (var route in group)
				{
					foreach (var child in route.Expand())
						if (seen.Add(child))
							expanded.Add(child);
				}
				ImmutableArray<IRoute> normalized = [..expanded];
				foreach (var route in normalized.MergeOrGetAll(mergeOptions))
					usedSourceRoutes.Add(new(route, layerId));
			}

			var layeredButtonRoutes = usedSourceRoutes.Where(entry => entry.Route is ButtonToTargetRoute)
				.Select(entry => new LayerRoute<ButtonToTargetRoute>((ButtonToTargetRoute)entry.Route, entry.LayerId, entry.Origins)).ToImmutableArray();
			var layeredAxisRoutes = usedSourceRoutes.Where(entry => entry.Route is AxisRoute)
				.Select(entry => new LayerRoute<AxisRoute>((AxisRoute)entry.Route, entry.LayerId, entry.Origins)).ToImmutableArray();
			var layeredMacroRoutes = usedSourceRoutes.Where(entry => entry.Route is ButtonMacroRoute)
				.Select(entry => new LayerRoute<ButtonMacroRoute>((ButtonMacroRoute)entry.Route, entry.LayerId, entry.Origins)).ToImmutableArray();
			var layeredZoneRoutes = usedSourceRoutes.Where(entry => entry.Route is AxisZoneRoute)
				.Select(entry => new LayerRoute<AxisZoneRoute>((AxisZoneRoute)entry.Route, entry.LayerId, entry.Origins)).ToImmutableArray();
			var layeredMouseRoutes = usedSourceRoutes.Where(entry => entry.Route is AxisToMouseRoute)
				.Select(entry => new LayerRoute<AxisToMouseRoute>((AxisToMouseRoute)entry.Route, entry.LayerId, entry.Origins)).ToImmutableArray();
			var layeredScrollRoutes = usedSourceRoutes.Where(entry => entry.Route is AxisToScrollRoute)
				.Select(entry => new LayerRoute<AxisToScrollRoute>((AxisToScrollRoute)entry.Route, entry.LayerId, entry.Origins)).ToImmutableArray();
			var table = LayerRoutingTable.Build(layers, layeredButtonRoutes, layeredAxisRoutes, layeredMacroRoutes,
				layeredZoneRoutes, layeredMouseRoutes, layeredScrollRoutes, [..cycles], [..holds],
				routeLayers is not null ? new LayerOverrides(options.Routes, routeLayers) : null,
				[..backs], StartOf(options, layers));
			using var buttonToTargetRoutes = layeredButtonRoutes.Select(entry => entry.Route).ToPooledList();
			using var axisRoutes = layeredAxisRoutes.Select(entry => entry.Route).ToPooledList();
			using var macroRoutes = layeredMacroRoutes.Select(entry => entry.Route).ToPooledList();
			using var axisZoneRoutes = layeredZoneRoutes.Select(entry => entry.Route).ToPooledList();
			using var axisToMouseRoutes = layeredMouseRoutes.Select(entry => entry.Route).ToPooledList();
			using var axisToScrollRoutes = layeredScrollRoutes.Select(entry => entry.Route).ToPooledList();
			using var claimedAxes = new PooledSet<(int LayerId, uint OutputDeviceId, Axis Axis)>();
			using var referencedOutputDeviceIds = new PooledSet<uint>();
			using var auxiliaryOutputButtons = new PooledSet<OutputButtonBinding>();
			using var auxiliaryTargets = new PooledSet<ButtonTarget>();
			// The highest hat of each output device that something pushes.
			using var usedHats = new PooledDictionary<uint, int>();
			using var auxiliaryAxes = new PooledSet<OutputAxisBinding>();

			foreach (var route in buttonToTargetRoutes)
			{
				ValidateButtonSource(route.Source);
				route.Source.FillDevices(referencedDeviceIds);

				// Only vJoy targets reference an output device; key/mouse/scroll go to the synthesizer.
				if (route.Target is OutputButtonBinding outputButton)
				{
					if (outputButton.ButtonNumber < 1)
					{
						throw new InvalidOperationException("Target buttons are 1-based.");
					}

					if (outputButton.OutputDeviceId < 1)
					{
						throw new InvalidOperationException("Output device ids are 1-based.");
					}

					referencedOutputDeviceIds.Add(outputButton.OutputDeviceId);
				}

				AddHat(route.Target);
			}

			for (var index = 0; index < axisRoutes.Count; index++)
			{
				var mapping = axisRoutes[index];
				if (mapping.OutputBinding.OutputDeviceId < 1)
				{
					throw new InvalidOperationException("Output device ids are 1-based.");
				}

				if (!claimedAxes.Add((layeredAxisRoutes[index].LayerId, mapping.OutputBinding.OutputDeviceId, mapping.OutputBinding.Axis)))
				{
					throw new InvalidOperationException(
						$"Target axis '{mapping.OutputBinding.Axis}' on Output device {mapping.OutputBinding.OutputDeviceId} is mapped more than once.");
				}

				mapping.Source.FillDevices(referencedDeviceIds);
				if (mapping.Modifier is { } m)
				{
					m.FillDevices(referencedDeviceIds);
				}

				referencedOutputDeviceIds.Add(mapping.OutputBinding.OutputDeviceId);
			}

			foreach (var route in macroRoutes)
			{
				ValidateButtonSource(route.Binding);
				route.Binding.FillDevices(referencedDeviceIds);

				foreach (var action in route.OnPress)
				{
					AddOutputs(action);
				}

				foreach (var action in route.OnRelease)
				{
					AddOutputs(action);
				}
			}
			foreach (var layer in layers)
			{
				foreach (var action in layer.OnActivated)
					AddOutputs(action);
				foreach (var action in layer.OnDeactivated)
					AddOutputs(action);
			}

			foreach (var axis in auxiliaryAxes)
			{
				if (axis.OutputDeviceId < 1)
				{
					throw new InvalidOperationException("Output device ids are 1-based.");
				}

				referencedOutputDeviceIds.Add(axis.OutputDeviceId);
			}

			// The device of an output button has to be opened too, whichever way it was reported.
			foreach (var target in auxiliaryTargets)
			{
				if (target is OutputButtonBinding button)
				{
					auxiliaryOutputButtons.Add(button);
				}

				AddHat(target);
			}

			foreach (var route in axisZoneRoutes)
			{
				if (route.Max < route.Min)
				{
					throw new InvalidOperationException(
						$"AxisZoneRoute: Max ({route.Max}) must be >= Min ({route.Min}).");
				}

				if (route.Mode == AxisZoneTriggerMode.Pulse && route.PulseDuration is { } pulse && pulse <= TimeSpan.Zero)
				{
					throw new InvalidOperationException(
						"AxisZoneRoute.PulseDuration must be positive when Mode is Pulse.");
				}

				route.Source.FillDevices(referencedDeviceIds);

				// A vJoy-targeted zone with no button source still needs the device to expose
				// the button, so register it as an auxiliary output.
				if (route.Target is OutputButtonBinding outputButton)
				{
					if (outputButton.OutputDeviceId < 1)
					{
						throw new InvalidOperationException("Output device ids are 1-based.");
					}

					if (outputButton.ButtonNumber < 1)
					{
						throw new InvalidOperationException("Target buttons are 1-based.");
					}

					auxiliaryOutputButtons.Add(outputButton);
				}

				AddHat(route.Target);
			}

			foreach (var route in axisToMouseRoutes)
			{
				route.Source.FillDevices(referencedDeviceIds);
				route.Modifier?.FillDevices(referencedDeviceIds);
			}

			foreach (var route in axisToScrollRoutes)
			{
				route.Source.FillDevices(referencedDeviceIds);
				route.Modifier?.FillDevices(referencedDeviceIds);
			}
			foreach (var control in cycles.Select(cycle => cycle.Source).Concat(holds.Select(hold => hold.Source)).Concat(backs.Select(back => back.Source))
				.Concat(options.PauseWhilePressed is { } pausing ? [pausing] : []))
			{
				ValidateButtonSource(control);
				control.FillDevices(referencedDeviceIds);
			}

			var outputs = options.Outputs.IsDefault ? [] : options.Outputs;
			foreach (var output in outputs)
			{
				if (outputs.Count(other => other.Of.Equals(output.Of)) > 1)
				{
					throw new InvalidOperationException($"The output {output.Of} has two lists of rules. Only one of them could count, so put them together.");
				}

				if (output.WhyNotAlong is { } reason)
				{
					throw new InvalidOperationException(reason);
				}

				for (var rule = 0; rule < output.Count; rule++)
				{
					if (output[rule].When.Value is IButtonSource source)
					{
						ValidateButtonSource(source);
						source.FillDevices(referencedDeviceIds);
					}

					output[rule].Along?.FillDevices(referencedDeviceIds);
				}
			}

			var unusedStates = options.UnusedStates.IsDefault ? [] : options.UnusedStates;
			foreach (var state in unusedStates)
			{
				ValidateButtonSource(state);
				if (options.ReadsUnusedStates)
				{
					state.FillDevices(referencedDeviceIds);
				}
			}

			foreach (var output in options.SmoothedOutputs.IsDefault ? [] : options.SmoothedOutputs)
			{
				output.Smoothing.Check();
			}

			var starts = options.AtStart.IsDefault ? [] : options.AtStart;
			foreach (var start in starts)
			{
				if (start.Output.OutputDeviceId < 1)
				{
					throw new InvalidOperationException("Output device ids are 1-based.");
				}

				if (!(start.Position is >= -1.0 and <= 1.0))
				{
					throw new InvalidOperationException($"{start.Output}: the position at the start is from -1 to 1.");
				}

				if (starts.Count(other => other.Output == start.Output) > 1)
				{
					throw new InvalidOperationException($"{start.Output} has two positions at the start.");
				}

				// Also without a route, somebody has to put it there.
				referencedOutputDeviceIds.Add(start.Output.OutputDeviceId);
			}

			foreach (var output in auxiliaryOutputButtons)
			{
				if (output.OutputDeviceId < 1)
				{
					throw new InvalidOperationException("Output device ids are 1-based.");
				}

				if (output.ButtonNumber < 1)
				{
					throw new InvalidOperationException("Target buttons are 1-based.");
				}

				referencedOutputDeviceIds.Add(output.OutputDeviceId);
			}

			var devices = new PooledDictionary<int, TInputDevice>();
			using var circles = new PooledList<string>();
			var setup = new SetupCircles
			{
				Layers = layers, Cycles = [..cycles], Holds = [..holds], Backs = [..backs], Start = table.Start, Routes = [..usedSourceRoutes], Outputs = outputs,
				InputDevice = connectedDevicesById.GetValueOrDefault, OutputDeviceIds = [..referencedOutputDeviceIds],
			};
			using var missingDeviceIds = new PooledList<int>();

			try
			{
				// Before any output is opened. What goes through classes of the setup's own comes at the end.
				foreach (var circle in setup.FindModesAndSelfRoutes())
				{
					AddCircle(circle);
				}

				foreach (var device in options.ConnectedDevices)
				{
					if (ownsDevices && !referencedDeviceIds.Contains(device.DeviceId))
					{
						device.Dispose();
					}
				}

				foreach (var deviceId in referencedDeviceIds)
				{
					if (connectedDevicesById.TryGetValue(deviceId, out var device))
					{
						devices.Add(deviceId, device);
					}
					else if (options.MissingDevices == MissingDevices.Throw)
					{
						throw new InvalidOperationException(
							$"Configured joystick {DeclaredInputDevices.Describe(deviceId)} is not connected.");
					}
					else
					{
						missingDeviceIds.Add(deviceId);
					}
				}

				// In the order of their ids, so that the same profile is always laid out the same way.
				missingDeviceIds.Sort();

				using var openedOutputs = CreateOutputDeviceList();

				ImmutableArray<TOutputDevice> outputDevices = [..openedOutputs.Span];
				var hostInput = options.HostInput is { } factory ? new TrackingHostInput(factory) : null;
				using var opened = new PooledList<IDisposable>();
				var outsideSources = new List<IOutsideRuntimeSource>();
				try
				{
					var runtime = new Runtime<TInputDevice, TOutputDevice>(
						options.Name,
						options.DebugLogger,
						devices,
						[..buttonToTargetRoutes.Span],
						[..axisRoutes.Span],
						[..macroRoutes.Span],
						[..axisZoneRoutes.Span],
						[..axisToMouseRoutes.Span],
						[..axisToScrollRoutes.Span],
						[..auxiliaryOutputButtons],
						timeSource,
						outputDevices,
						inputSynthesizer,
						options.InitializeInputSynthesizer,
						options.UpdateInterval,
						table,
						hostInput,
						unusedStates,
						options.ReadsUnusedStates,
						options.EnableLiveTuning,
						options.DeviceOwnership,
						[..missingDeviceIds.Span],
						options.LostDevices,
						[..auxiliaryTargets],
						options.OpensExtensionOutputs,
						opened,
						options.OpensOutsideSources,
						outsideSources,
						outputs,
						StartSettings(options, layers, table),
						options.PauseWhilePressed,
						options.MacroHost,
						optionsOutputDeviceFactory)
					{
						Companions = options.Companions,
						// In the order in which a trace numbers them.
						LastLayer = options.LastLayer,
						Routes =
						[
							..layeredAxisRoutes.Select(entry => ToRuntimeRoute(RuntimeRouteKind.Axis, entry)),
							..layeredMouseRoutes.Select(entry => ToRuntimeRoute(RuntimeRouteKind.Mouse, entry)),
							..layeredScrollRoutes.Select(entry => ToRuntimeRoute(RuntimeRouteKind.Scroll, entry)),
							..layeredButtonRoutes.Select(entry => ToRuntimeRoute(RuntimeRouteKind.Button, entry)),
							..layeredZoneRoutes.Select(entry => ToRuntimeRoute(RuntimeRouteKind.Zone, entry)),
							..layeredMacroRoutes.Select(entry => ToRuntimeRoute(RuntimeRouteKind.Macro, entry)),
						],
					};
					var reads = runtime.TakeSourceReads();
					// What only shows or tries something presses nothing, so there any source can be the input.
					if (options.OpensExtensionOutputs && setup.FindPressedWithoutLeave(reads) is { } refused)
					{
						throw new InvalidOperationException(refused);
					}

					if (options.PossibleCircles != PossibleCircles.Ignore)
					{
						foreach (var circle in setup.FindCascades(reads, options.ReadBack.IsDefault ? [] : options.ReadBack))
						{
							AddCircle(circle);
						}
					}

					foreach (var circle in circles)
					{
						Console.Error.WriteLine(circle);
					}

					if (options.PauseWhen is not null || options.PauseUnless is not null || !options.WhilePaused.IsDefaultOrEmpty)
					{
						try
						{
							runtime.UsePause(options.PauseWhen, options.PauseUnless, options.PauseDelay ?? DefaultPauseDelay, options.WhilePaused);
						}
						catch
						{
							// It owns the macro engine and the host inputs already. The devices are closed by the callers.
							runtime.DisposeWithoutDevices();
							throw;
						}
					}

					if (!options.SmoothedOutputs.IsDefaultOrEmpty || !starts.IsEmpty)
					{
						runtime.UseSmoothing(options.SmoothedOutputs.IsDefault ? [] : options.SmoothedOutputs, starts);
					}

					return runtime;
				}
				catch
				{
					// The first one is what the sources and the other ones have opened together.
					CloseAll(outsideSources);
					for (var index = opened.Count - 1; index >= 0; index--)
					{
						opened[index].Dispose();
					}

					hostInput?.Dispose();
					if (ownsDevices)
					{
						foreach (var outputDevice in outputDevices)
						{
							outputDevice.Dispose();
						}
					}

					throw;
				}
			}
			catch when (!ownsDevices)
			{
				devices.Dispose();
				throw;
			}
			catch
			{
				Runtime<TInputDevice, TOutputDevice>.DisposeDevices(devices.Values);
				foreach (var device in options.ConnectedDevices)
				{
					if (!devices.TryGetValue(device.DeviceId, out var selected) || !ReferenceEquals(selected, device))
					{
						device.Dispose();
					}
				}

				devices.Dispose();
				throw;
			}

			void AddHat(ButtonTarget target)
			{
				if (target is not OutputHatBinding hat)
				{
					return;
				}

				if (hat.OutputDeviceId < 1)
				{
					throw new InvalidOperationException("Output device ids are 1-based.");
				}

				if (hat.HatNumber is < 1 or > HatStates.MaxHats)
				{
					throw new InvalidOperationException($"The hats of an output device are numbered from 1 to {HatStates.MaxHats}, and this is hat {hat.HatNumber}.");
				}

				referencedOutputDeviceIds.Add(hat.OutputDeviceId);
				usedHats[hat.OutputDeviceId] = Math.Max(hat.HatNumber, usedHats.GetValueOrDefault(hat.OutputDeviceId));
			}

			void AddOutputs(IMacroAction action)
			{
				action.FillOutputs(auxiliaryOutputButtons);
				action.FillTargets(auxiliaryTargets);
				action.FillAxes(auxiliaryAxes);
			}

			void AddCircle(FoundCircle circle)
			{
				if (circle.IsCertain || options.PossibleCircles == PossibleCircles.Throw)
				{
					throw new InvalidOperationException(circle.Text);
				}

				if (options.PossibleCircles == PossibleCircles.Report)
				{
					circles.Add(circle.Text);
				}
			}

			RuntimeRoute ToRuntimeRoute<T>(RuntimeRouteKind kind, LayerRoute<T> entry) where T : IRoute =>
				new(kind, layers[entry.LayerId].Name, entry.Route);

			PooledList<TOutputDevice> CreateOutputDeviceList()
			{
				using var disposables = new PooledList<IDisposable>();
				try
				{
					using var outputRequests = new PooledList<OutputDeviceRequest>(referencedOutputDeviceIds.Count);

					foreach (var deviceId in referencedOutputDeviceIds)
					{
						var outputButtonsForDevice = buttonToTargetRoutes
							.Select(route => route.Target)
							.OfType<OutputButtonBinding>()
							.Where(button => button.OutputDeviceId == deviceId)
							.ToPooledList();
						disposables.Add(outputButtonsForDevice);
						var axisRoutesForDevice = axisRoutes
							.Where(route => route.OutputBinding.OutputDeviceId == deviceId).ToPooledList();
						disposables.Add(axisRoutesForDevice);
						var macroButtonNumbers = auxiliaryOutputButtons
							.Where(b => b.OutputDeviceId == deviceId)
							.Select(b => b.ButtonNumber)
							.Distinct()
							.ToPooledList();
						disposables.Add(macroButtonNumbers);

						// When an [OutputDevice] declares this id, merge it with the routed capabilities:
						// the device gets max(declared count, highest routed button) buttons and the
						// declared axis set, so it materializes with its full advertised capability
						// rather than only what a route happens to touch. Without a declaration
						// ButtonCount stays 0 and the factory keeps its routed-only behaviour.
						var buttonCount = 0u;
						var usedHat = (uint)usedHats.GetValueOrDefault(deviceId);
						var hatCount = usedHat;
						var declaredAxes = ImmutableArray<Axis>.Empty;
						if (DeclaredOutputDevices.TryGet(deviceId, out var declared))
						{
							declaredAxes = declared.Axes;
							buttonCount = declared.ButtonCount;
							hatCount = Math.Max(declared.HatCount, usedHat);
							foreach (var button in outputButtonsForDevice)
							{
								buttonCount = Math.Max(buttonCount, (uint)button.ButtonNumber);
							}

							foreach (var number in macroButtonNumbers)
							{
								buttonCount = Math.Max(buttonCount, (uint)number);
							}
						}

						foreach (var start in starts)
						{
							if (start.Output.OutputDeviceId == deviceId && !declaredAxes.Contains(start.Output.Axis))
							{
								declaredAxes = declaredAxes.Add(start.Output.Axis);
							}
						}

						outputRequests.Add(
							new(
								deviceId,
								outputButtonsForDevice,
								axisRoutesForDevice,
								macroButtonNumbers
							)
							{
								ButtonCount = buttonCount,
								HatCount = hatCount,
								HighestUsedHat = usedHat,
								DeclaredAxes = declaredAxes,
								KeepValues = options.KeepOutputValues,
								MacroAxes = [..auxiliaryAxes.Where(axis => axis.OutputDeviceId == deviceId).Select(static axis => axis.Axis)],
							}
						);
					}

					outputRequests.Sort((a, b) => a.DeviceId.CompareTo(b.DeviceId));
					return optionsOutputDeviceFactory.EnumerateConnectedOutputDevices(outputRequests,
						options.ConnectedDevices);
				}
				finally
				{
					foreach (var disposable in disposables)
					{
						disposable.Dispose();
					}
				}
			}
		}
	}

	private static void ValidateButtonSource(IButtonSource source)
	{
		if (source is ButtonBinding { ButtonNumber: < 1 })
		{
			throw new InvalidOperationException("Source buttons are 1-based.");
		}

		if (source is HatBinding { HatNumber: < 1 or > HatStates.MaxHats } hat)
		{
			throw new InvalidOperationException($"Hats are numbered from 1 to {HatStates.MaxHats}, and this is hat {hat.HatNumber}.");
		}
	}
}