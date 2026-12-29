using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SharpSticks.Profiles;

/// <summary>Takes one protocol message as UTF-8, with a line break at the end.</summary>
public delegate void TelemetrySink(ReadOnlySpan<byte> line);

/// <summary>
/// Turns what a running profile does into <c>telemetry</c>, <c>controls</c> and <c>layer.changed</c> messages (library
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
		public required JsonEncodedText Id { get; init; }
		public required ImmutableArray<int> Numbers { get; init; }
		public required ImmutableArray<WatchedPart> Parts { get; init; }
		public RouteSample? Sent;

		/// <summary>A macro, which also says what it holds down.</summary>
		public bool IsMacro { get; init; }

		public List<HeldControl> Held = [];
		public int InputPresses;
		public int OutputPresses;
	}

	private sealed class WatchedPart
	{
		public required JsonEncodedText Target { get; init; }
		public required int Number { get; init; }
		public RouteSample Sent;
	}

	private readonly RuntimeTrace _Trace;
	private readonly RuntimeTraceFrame _Frame;
	private readonly ITimeSource _Time;
	private readonly TelemetrySink _Sink;
	private readonly ImmutableArray<RuntimeControl> _RuntimeControls;
	private readonly ITraceableRuntime _Runtime;
	private readonly Dictionary<string, TelemetryRoute> _Routes;
	private readonly ImmutableArray<JsonEncodedText> _LayerNames;
	private readonly ArrayBufferWriter<byte> _Buffer = new(4096);
	private readonly Utf8JsonWriter _Json;

	private readonly Lock _StartGate = new();
	private bool _IsStarted;
	private TelemetryWatch? _Requested;
	private volatile bool _IsDisposed;

	// Only for the thread.
	private ImmutableArray<WatchedRoute> _Watched = [];
	private TelemetryControls? _Controls;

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

	// By the number of a held button: its output and its number there. No name for one that the profile doesn't have.
	private (JsonEncodedText? Output, int Button)[]? _HeldButtons;

	// The names of the keys and mouse buttons that macros have held so far, as JSON.
	private readonly Dictionary<(HeldControlKind Kind, int Number), byte[]> _HeldNames = [];

	// Filled for each macro, and then changes places with the list of the route.
	private List<HeldControl> _HeldNow = [];
	private int _WatchNumber;
	private int _Revision;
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
		_LayerNames = [..runtime.LayerNames.Select(static name => JsonEncodedText.Encode(name))];
		_Json = new(_Buffer);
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
					if (isDue)
					{
						SendChanges();
					}

					// No frame announces the devices that the runtime doesn't read, so those are asked each time.
					var isAsked = _WatchesControls && _HasFrame && (isDue || _Controls!.HasReaders);
					if (isAsked)
					{
						SendControls(now);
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
		_Watched =
		[
			..watch.Routes.Where(_Routes.ContainsKey).Select(id => new WatchedRoute
			{
				Id = JsonEncodedText.Encode(id),
				Numbers = _Routes[id].Numbers,
				IsMacro = _Runtime.Routes[_Routes[id].Numbers[0]].Kind == RuntimeRouteKind.Macro,
				Parts =
				[
					.._Routes[id].Parts.Select(static part => new WatchedPart
					{
						Target = JsonEncodedText.Encode(part.Target),
						Number = part.Number,
					}),
				],
			}),
		];
		_HeldButtons ??=
		[
			.._Runtime.OutputButtons.Select(button =>
				button is OutputButtonBinding binding && Outputs.TryGetValue(binding.OutputDeviceId, out var output)
					? ((JsonEncodedText?)JsonEncodedText.Encode(output), binding.ButtonNumber)
					: (null, 0)),
		];
		_Revision = watch.Revision;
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
		_WatchNumber = _Trace.Watch(
		[
			.._Watched.SelectMany(static route => route.Numbers.Concat(route.Parts.Select(static part => part.Number))),
		], _WatchesControls);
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

	private void SendControls(long now)
	{
		var hasChanged = _Controls!.Read(_Frame);
		_HasTaps |= _Controls.HasTaps;
		if (!hasChanged)
		{
			return;
		}

		Begin("controls"u8);
		_Json.WriteNumber("revision"u8, _Revision);
		_Json.WriteNumber("t"u8, Math.Round(now * 1000.0 / _Time.Frequency, 1));
		_Controls.Write(_Json);
		End();
	}

	private void Send(LayerChange change)
	{
		Begin("layer.changed"u8);
		_Json.WriteString("layer"u8, _LayerNames[change.Layer]);
		_Json.WriteString("previous"u8, _LayerNames[change.Previous]);
		_Json.WriteString("cause"u8, change.Cause switch
		{
			LayerChangeCause.Hold => "hold"u8,
			LayerChangeCause.Cycle => "cycle"u8,
			_ => "macro"u8,
		});
		End();
	}

	private void SendChanges()
	{
		var hasChanges = false;
		foreach (var route in _Watched)
		{
			var sample = WithTaps(route, Read(route.Numbers));
			var isOther = route.Sent != sample;
			route.Sent = sample;
			if (route.IsMacro)
			{
				isOther |= ReadHeld(route);
			}

			foreach (var part in route.Parts)
			{
				var value = Rounded(_Frame.Samples[part.Number]);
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
				Begin("telemetry"u8);
				_Json.WriteNumber("revision"u8, _Revision);
				_Json.WriteNumber("t"u8, Math.Round(_Frame.Timestamp * 1000.0 / _Time.Frequency, 1));
				_Json.WriteString("layer"u8, _LayerNames[_Frame.Layer]);
				_Json.WriteStartArray("routes"u8);
			}

			Write(route);
		}

		if (hasChanges)
		{
			_Json.WriteEndArray();
			End();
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

	// A modifier can give infinity or NaN, which JSON doesn't have. Adding zero turns -0 into 0.
	private static double? Round(double? value) =>
		value is { } number && double.IsFinite(number) ? Math.Round(number, Decimals) + 0.0 : null;

	private void Write(WatchedRoute route)
	{
		var sample = route.Sent.GetValueOrDefault();
		_Json.WriteStartObject();
		_Json.WriteString("route"u8, route.Id);
		_Json.WriteBoolean("active"u8, sample.Active);
		_Json.WriteBoolean("available"u8, sample.Available);
		Write("raw"u8, sample.Raw);
		Write("rawMin"u8, sample.RawMin);
		Write("rawMax"u8, sample.RawMax);
		Write("normalized"u8, sample.Normalized);
		Write("scaled"u8, sample.Scaled);
		Write("modified"u8, sample.Modified);
		Write("output"u8, sample.Output);
		Write("blend"u8, sample.Blend);
		if (route.IsMacro)
		{
			// What it holds down at this moment.
			_Json.WriteStartArray("held"u8);
			foreach (var held in route.Held)
			{
				if (held.Kind != HeldControlKind.OutputButton)
				{
					_Json.WriteStartObject();
					_Json.WritePropertyName(held.Kind == HeldControlKind.Key ? "key"u8 : "mouseButton"u8);
					_Json.WriteRawValue(NameOf(held), skipInputValidation: true);
					_Json.WriteEndObject();
				}
				else if (_HeldButtons![held.Number] is ({ } output, var button))
				{
					_Json.WriteStartObject();
					_Json.WriteString("output"u8, output);
					_Json.WriteNumber("button"u8, button);
					_Json.WriteEndObject();
				}
			}

			_Json.WriteEndArray();
		}

		if (!route.Parts.IsEmpty)
		{
			_Json.WriteStartArray("parts"u8);
			foreach (var part in route.Parts)
			{
				// The parts share the input, so its values are only in the route.
				_Json.WriteStartObject();
				_Json.WriteString("target"u8, part.Target);
				_Json.WriteBoolean("active"u8, part.Sent.Active);
				Write("scaled"u8, part.Sent.Scaled);
				Write("modified"u8, part.Sent.Modified);
				Write("output"u8, part.Sent.Output);
				_Json.WriteEndObject();
			}

			_Json.WriteEndArray();
		}

		_Json.WriteEndObject();
	}

	private byte[] NameOf(HeldControl held)
	{
		if (!_HeldNames.TryGetValue((held.Kind, held.Number), out var name))
		{
			_HeldNames[(held.Kind, held.Number)] = name = held.Kind == HeldControlKind.Key
				? TelemetryControls.NameOf(new Key(held.Number))
				: TelemetryControls.NameOf(new RuntimeControl(RuntimeControlKind.MouseButton, 0, held.Number));
		}

		return name;
	}

	private void Write(ReadOnlySpan<byte> name, int? value)
	{
		if (value is { } number)
		{
			_Json.WriteNumber(name, number);
		}
		else
		{
			_Json.WriteNull(name);
		}
	}

	private void Write(ReadOnlySpan<byte> name, double? value)
	{
		if (value is { } number)
		{
			_Json.WriteNumber(name, number);
		}
		else
		{
			_Json.WriteNull(name);
		}
	}

	private void Begin(ReadOnlySpan<byte> type)
	{
		_Buffer.ResetWrittenCount();
		_Json.Reset();
		_Json.WriteStartObject();
		// First, because TelemetryWatch.IsForEditor looks for it there.
		_Json.WriteString("type"u8, type);
		if (IsWatch)
		{
			_Json.WriteString("source"u8, "watch"u8);
		}
	}

	private void End()
	{
		_Json.WriteEndObject();
		_Json.Flush();
		_Buffer.Write("\n"u8);
		_Sink(_Buffer.WrittenSpan);
	}
}
