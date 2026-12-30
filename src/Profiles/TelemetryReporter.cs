using System.Runtime.InteropServices;

namespace SharpSticks.Profiles;

/// <summary>Takes one message with live values. It is only valid during the call.</summary>
public delegate void TelemetrySink(ReadOnlySpan<byte> message);

/// <summary>
/// Turns what a running profile does into the messages of <see cref="LiveMessageWriter"/> (library
/// design, section 7). Its thread reads the runtime's buffers, so the frame loop neither formats nor
/// waits, whatever the sink does. Once the messages have their size, the thread allocates nothing
/// either: a garbage collection would stop the frame loop too.
/// </summary>
public sealed class TelemetryReporter : IDisposable
{
	/// <summary>About the finest step of a 16-bit axis. More digits only make the messages longer.</summary>
	internal const int Decimals = 5;

	private sealed class WatchedRoute
	{
		public required ImmutableArray<int> Numbers { get; init; }
		public required ImmutableArray<WatchedPart> Parts { get; init; }
		public RouteSample? Sent;
		public required LiveRoute Live { get; init; }

		/// <summary>A macro, which also says what it holds down.</summary>
		public bool IsMacro { get; init; }

		public List<HeldControl> Held = [];
		public int InputPresses;
		public int OutputPresses;
	}

	private sealed class WatchedPart
	{
		public required int Number { get; init; }

		/// <summary>Which of the modifiers of the route that apply one after the other. Null for an output.</summary>
		public int? Step { get; init; }

		public RouteSample Sent;
	}

	private readonly RuntimeTrace _Trace;
	private readonly RuntimeTraceFrame _Frame;
	private readonly ITimeSource _Time;
	private readonly TelemetrySink _Sink;
	private readonly ImmutableArray<RuntimeControl> _RuntimeControls;
	private readonly ITraceableRuntime _Runtime;
	private readonly Dictionary<string, TelemetryRoute> _Routes;
	private readonly LiveMessageWriter _Writer = new();

	private readonly Lock _StartGate = new();
	private bool _IsStarted;
	private TelemetryWatch? _Requested;
	private volatile bool _IsDisposed;

	// Only for the thread.
	private TelemetryWatch _Watch = new();

	/// <summary>What the values belong to. Null while nobody asks for any.</summary>
	private LiveLayout? _Layout;

	private ImmutableArray<WatchedRoute> _Watched = [];
	private TelemetryControls? _Controls;

	/// <summary>The next message with routes has all of them.</summary>
	private bool _IsFull;

	/// <summary>Somebody asked for the controls.</summary>
	private bool _WantsControls;

	/// <summary>Somebody asked for them, and there are some.</summary>
	private bool _WatchesControls;

	private bool _HasFrame;

	/// <summary>
	/// The last message showed a button as pressed that was already up again, because the press fell between
	/// two messages. The next one takes it back, whether or not there is a new frame.
	/// </summary>
	private bool _HasTaps;

	// The ids of the outputs that a macro can press buttons of.
	private ImmutableArray<string> _HeldOutputs = [];

	// By the number of a held button: the place of its output and its number there. -1 for one that the profile doesn't have.
	private (int Output, int Button)[]? _HeldButtons;

	// Filled for each macro, and then changes places with the list of the route.
	private List<HeldControl> _HeldNow = [];
	private int _WatchNumber;
	private long _Period;
	private long _NotBefore = long.MinValue;

	/// <param name="runtime">Not running yet.</param>
	/// <param name="origins">Which profile routes the runtime's routes come from.</param>
	/// <param name="sink">Called on the reporter's own thread, which it may block.</param>
	internal TelemetryReporter(ITraceableRuntime runtime, ImmutableArray<RouteOrigin> origins, TelemetrySink sink)
	{
		_RuntimeControls = runtime.Controls;
		_Runtime = runtime;
		_Trace = runtime.EnableTrace();
		_Frame = _Trace.CreateFrame();
		_Time = runtime.TimeSource;
		_Sink = sink;
		_Routes = TelemetryRoutes.Map(origins, runtime.Routes);
	}

	/// <summary>The profile has no outputs, and the messages say so.</summary>
	internal bool IsWatch { get; init; }

	/// <summary>The profile's devices by device id.</summary>
	internal ImmutableDictionary<int, string> Aliases { get; init; } = ImmutableDictionary<int, string>.Empty;

	/// <summary>
	/// Devices of the profile that the runtime doesn't read. The reporter reads them itself, on its own
	/// thread and only while controls are watched, and closes them at the end.
	/// </summary>
	internal UnusedDevices? Unused
	{
		get;
		init
		{
			field = value;
			value?.Hinted = _Trace.Interrupt;
		}
	}

	/// <summary>The ids of the profile's outputs by the number of their device.</summary>
	internal ImmutableDictionary<uint, string> Outputs { get; init; } = ImmutableDictionary<uint, string>.Empty;

	/// <summary>The profile's computed sources. Those that the runtime doesn't have are left out.</summary>
	internal ImmutableArray<ComputedOrigin> ComputedSources { get; init; } = [];

	/// <summary>
	/// Replaces what is reported. The next message has all watched routes, later ones only those that
	/// changed. Ids that don't run are left out: the editor may already have routes that aren't applied.
	/// </summary>
	public void Watch(TelemetryWatch watch)
	{
		Volatile.Write(ref _Requested, watch);
		lock (_StartGate)
		{
			if (!_IsStarted && !_IsDisposed)
			{
				_IsStarted = true;
				new Thread(Run)
				{
					IsBackground = true,
					Name = "Telemetry",
					// The profile comes first when the game leaves little of the processor.
					Priority = ThreadPriority.BelowNormal,
				}.Start();
			}
		}

		_Trace.Interrupt();
	}

	/// <summary>Ends the reports. Doesn't wait for a sink that is stuck.</summary>
	public void Dispose()
	{
		lock (_StartGate)
		{
			if (!_IsStarted && !_IsDisposed)
			{
				Unused?.Dispose();
			}

			_IsDisposed = true;
		}

		_Trace.Interrupt();
	}

	private void Run()
	{
		try
		{
			while (!_IsDisposed)
			{
				if (Interlocked.Exchange(ref _Requested, null) is { } watch)
				{
					Apply(watch);
				}

				while (_Trace.TryReadLayerChange(out var change))
				{
					if (!_Watched.IsEmpty)
					{
						Send(change);
					}
				}

				if (_WantsControls && Unused?.Update(_Time) == true)
				{
					// The next message has all of them again.
					_Controls = CreateControls();
					_WatchesControls = !_Controls.IsEmpty;
					SendLayout();
				}

				// Nothing is looked for while nobody watches, but a hint is kept until somebody does.
				var isLooking = _WantsControls && Unused?.IsDue == true;
				var now = _Time.GetTimestamp();
				// An older number is a frame from before the last Watch, without the values it asked for.
				if (now >= _NotBefore)
				{
					var isNew = _Trace.TryRead(_Frame) && _Frame.Watch == _WatchNumber;
					_HasFrame |= isNew;
					var isDue = isNew || _HasFrame && _HasTaps;
					_HasTaps = false;
					var hasRoutes = isDue && WriteChanges();

					// No frame announces the devices that the runtime doesn't read, so those are asked each time.
					var isAsked = _WatchesControls && _HasFrame && (isDue || _Controls!.HasReaders);
					if (isAsked && WriteControls(now, hasRoutes) || hasRoutes)
					{
						// Both at once: each send costs the app the same, however short it is.
						_Sink(_Writer.Written);
					}

					if (isDue || isAsked || isLooking)
					{
						_NotBefore = now + _Period;
					}
				}

				// The next message can be due before this one is sent, and those two don't come with a frame.
				var isPolling = _HasFrame && (_HasTaps || isLooking || _WatchesControls && _Controls!.HasReaders);
				_Trace.Wait(_Frame, _NotBefore, needsFrame: !isPolling);
			}
		}
		catch (Exception exception)
		{
			// Left alone, it would end the process and with it the profile that somebody plays with.
			Console.Error.WriteLine($"Live values stopped: {exception.Message}");
		}
		finally
		{
			_Trace.Watch([]);
			Unused?.Dispose();
		}
	}

	private void Apply(TelemetryWatch watch)
	{
		_Watch = watch;
		_Watched =
		[
			..watch.Routes.Where(_Routes.ContainsKey).Select(id => new WatchedRoute
			{
				Live = new(id, IsMacro(id), [.._Routes[id].Parts.Select(static part => part.Target), ..Enumerable.Range(0, StepsOf(id)).Select(LiveSteps.Name)]),
				Numbers = _Routes[id].Numbers,
				IsMacro = IsMacro(id),
				Parts =
				[
					.._Routes[id].Parts.Select(static part => new WatchedPart
					{
						Number = part.Number,
					}),
					..Enumerable.Range(0, StepsOf(id)).Select(step => new WatchedPart
					{
						Number = _Routes[id].Numbers[0], Step = step,
					}),
				],
			}),
		];
		if (_HeldButtons is null)
		{
			_HeldOutputs = [..Outputs.Values.Distinct().Order(StringComparer.Ordinal)];
			_HeldButtons =
			[
				.._Runtime.OutputButtons.Select(button =>
					button is OutputButtonBinding binding && Outputs.TryGetValue(binding.OutputDeviceId, out var output)
						? (_HeldOutputs.IndexOf(output), binding.ButtonNumber)
						: (-1, 0)),
			];
		}

		_IsFull = true;
		_Period = _Time.Frequency / Math.Clamp(watch.MaxHz, 1, TelemetryWatch.MaxHzLimit);
		_NotBefore = long.MinValue;
		_HasFrame = false;
		_HasTaps = false;
		if (watch.Controls)
		{
			_Controls ??= CreateControls();
			_Controls.Restart();
		}

		_WantsControls = watch.Controls;
		_WatchesControls = watch.Controls && !_Controls!.IsEmpty;
		SendLayout();
		_WatchNumber = _Trace.Watch(
		[
			.._Watched.SelectMany(static route => route.Numbers.Concat(route.Parts.Select(static part => part.Number))),
		], _WatchesControls);
	}

	/// <summary>How many modifiers it has that apply one after the other. 0 for a single one.</summary>
	private int StepsOf(string route) => _Frame.StepsOf(_Routes[route].Numbers[0]).Length;

	private bool IsMacro(string route) => _Runtime.Routes[_Routes[route].Numbers[0]].Kind == RuntimeRouteKind.Macro;

	/// <summary>Says what the next values are about, and in which order they are.</summary>
	private void SendLayout()
	{
		if (_Watch.Routes.IsEmpty && !_WantsControls)
		{
			_Layout = null;
			return;
		}

		var controls = _WantsControls ? _Controls : null;
		_Layout = new()
		{
			Number = _Watch.Number,
			Profile = _Watch.Profile,
			Branch = _Watch.Branch,
			Revision = _Watch.Revision,
			IsWatch = IsWatch,
			Modes = _Runtime.LayerNames,
			Outputs = _HeldOutputs,
			Routes = [.._Watched.Select(static route => route.Live)],
			Devices = controls?.Joysticks ?? [],
			MouseAxes = controls?.MouseAxes ?? [],
			MouseButtons = controls?.MouseButtons ?? [],
			Keys = controls?.Keys ?? [],
			Computed = controls?.Computed ?? [],
			Programs = controls?.Programs ?? [],
		};
		_Writer.WriteLayout(_Layout);
		_Sink(_Writer.Written);
	}

	private TelemetryControls CreateControls() => new(_RuntimeControls, Aliases, Unused?.Devices ?? [], ComputedControls(), _Runtime.Conditions);

	/// <summary>
	/// The ids of the computed sources with the controls that have their values. Equal ones have the same, and a state
	/// that is just a button or a program has that one.
	/// </summary>
	private ImmutableArray<(string Id, RuntimeControl Control)> ComputedControls() =>
	[
		..ComputedSources.Select(source => (source.Id, Control: _Runtime.FindControl(source.Source)))
			.Where(static source => source.Control is not null).Select(static source => (source.Id, source.Control!.Value)),
	];

	/// <returns>False if nothing has changed.</returns>
	private bool WriteControls(long now, bool followsRoutes)
	{
		var hasChanged = _Controls!.Read(_Frame);
		_HasTaps |= _Controls.HasTaps;
		if (!hasChanged)
		{
			return false;
		}

		_Controls.Write(_Writer, _Layout!, now * 1000.0 / _Time.Frequency, followsRoutes);
		// Only now: a state can have the value of one of the other controls.
		_Controls.Keep();
		return true;
	}

	private void Send(LayerChange change)
	{
		_Writer.WriteMode(_Layout!, change);
		_Sink(_Writer.Written);
	}

	/// <returns>False if nothing has changed.</returns>
	private bool WriteChanges()
	{
		var hasChanges = false;
		for (var place = 0; place < _Watched.Length; place++)
		{
			var route = _Watched[place];
			var sample = WithTaps(route, Read(route.Numbers));
			var isOther = route.Sent != sample;
			route.Sent = sample;
			if (route.IsMacro)
			{
				isOther |= ReadHeld(route);
			}

			foreach (var part in route.Parts)
			{
				var value = Rounded(part.Step is { } step ? StepOf(route, step) : _Frame.Samples[part.Number]);
				isOther |= part.Sent != value;
				part.Sent = value;
			}

			if (!isOther)
			{
				continue;
			}

			if (!hasChanges)
			{
				hasChanges = true;
				_Writer.BeginRoutes(_Layout!, _IsFull, _Frame.Timestamp * 1000.0 / _Time.Frequency, _Frame.Layer);
			}

			Add(place, route);
		}

		_IsFull &= !hasChanges;
		return hasChanges;
	}

	/// <summary>Both halves of a fine axis have the same steps, and only those of one that works are from this frame.</summary>
	private RouteSample StepOf(WatchedRoute route, int step)
	{
		foreach (var part in route.Parts)
		{
			if (_Frame.Samples[part.Number] is { Active: true, Scaled: not null })
			{
				return LiveSteps.ToPart(_Frame.StepsOf(part.Number)[step], isActive: true);
			}
		}

		return default;
	}

	private void Add(int place, WatchedRoute route)
	{
		_Writer.AddRoute(place, route.Sent.GetValueOrDefault());
		foreach (var part in route.Parts)
		{
			_Writer.AddPart(part.Sent);
		}

		if (!route.IsMacro)
		{
			return;
		}

		_Writer.BeginHeld();
		foreach (var held in route.Held)
		{
			if (held.Kind != HeldControlKind.OutputButton)
			{
				_Writer.AddHeld(new(held.Kind, 0, held.Number));
			}
			else if (_HeldButtons![held.Number] is var (output, button) && output >= 0)
			{
				_Writer.AddHeld(new(held.Kind, output, button));
			}
		}
	}

	/// <returns>Whether the macro holds something else than before.</returns>
	private bool ReadHeld(WatchedRoute route)
	{
		_HeldNow.Clear();
		foreach (var held in _Frame.Held)
		{
			if (held.Route == route.Numbers[0])
			{
				_HeldNow.Add(held);
			}
		}

		// In the same order each time, whichever went down first.
		var now = CollectionsMarshal.AsSpan(_HeldNow);
		now.Sort(static (one, other) => (one.Kind, one.Number).CompareTo((other.Kind, other.Number)));
		if (now.SequenceEqual(CollectionsMarshal.AsSpan(route.Held)))
		{
			return false;
		}

		(route.Held, _HeldNow) = (_HeldNow, route.Held);
		return true;
	}

	/// <summary>A button that is up, but was down since the last message, is shown as pressed once.</summary>
	private RouteSample WithTaps(WatchedRoute route, RouteSample sample)
	{
		var (input, output) = (0, 0);
		foreach (var number in route.Numbers)
		{
			input += _Frame.InputPresses[number];
			output += _Frame.OutputPresses[number];
		}

		// The first message after a Watch only says how things are.
		if (route.Sent is not null)
		{
			if (input != route.InputPresses && sample.Normalized == 0.0)
			{
				sample = sample with { Normalized = 1.0 };
				_HasTaps = true;
			}

			if (output != route.OutputPresses && sample.Output == 0.0)
			{
				sample = sample with { Output = 1.0 };
				_HasTaps = true;
			}
		}

		(route.InputPresses, route.OutputPresses) = (input, output);
		return sample;
	}

	/// <summary>Several numbers are the zones of one route: they share the input, and any of them can press.</summary>
	private RouteSample Read(ImmutableArray<int> numbers)
	{
		var sample = _Frame.Samples[numbers[0]];
		for (var index = 1; index < numbers.Length; index++)
		{
			var other = _Frame.Samples[numbers[index]];
			sample = sample with
			{
				Active = sample.Active || other.Active,
				Output = sample.Output is { } output ? Math.Max(output, other.Output ?? output) : other.Output,
			};
		}

		return Rounded(sample);
	}

	// Before comparing, so that noise too small to be seen isn't a change.
	private static RouteSample Rounded(in RouteSample sample) => sample with
	{
		Normalized = Round(sample.Normalized),
		Scaled = Round(sample.Scaled),
		Modified = Round(sample.Modified),
		Output = Round(sample.Output),
		Blend = Round(sample.Blend),
	};

	// A modifier can give infinity or NaN, which no page can show. Adding zero turns -0 into 0.
	private static double? Round(double? value) =>
		value is { } number && double.IsFinite(number) ? Math.Round(number, Decimals) + 0.0 : null;
}
