using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.App;

/// <summary>
/// Made-up live values, to look at the editor without devices: every input moves slowly, and the mode
/// changes now and then. Only for <c>sharpsticks editor</c> with <see cref="Variable"/> set to 1. With
/// "watch", the values say that they come from a profile that doesn't run, and the controls of the
/// devices move one after the other, to look at how the page finds them. "held" is the same with a device that is
/// connected and can't be read, and with "stopped" there are no values, because the process that reads them has ended.
/// </summary>
internal sealed class SimulatedTelemetry(IProfileStore store) : IProfileTelemetry, IDisposable
{
	private const string Variable = "SHARPSTICKS_SIMULATE";
	private const double SecondsPerMode = 5.0;
	private const int RawMax = 65535;

	private readonly Lock _Gate = new();
	private readonly Dictionary<object, CancellationTokenSource> _Running = new(ReferenceEqualityComparer.Instance);
	private readonly Stopwatch _Clock = Stopwatch.StartNew();

	/// <summary>Whether the values are those of a profile that runs, see <c>SimulatedRun</c>.</summary>
	public static bool SimulatesRun => Environment.GetEnvironmentVariable(Variable) is "1" or "blend";

	/// <summary>Null unless the environment asks for it.</summary>
	public static SimulatedTelemetry? FromEnvironment(IProfileStore store) => Environment.GetEnvironmentVariable(Variable) switch
	{
		"1" => new(store),
		"blend" => new(store) { SendsBlend = true },
		"watch" => new(store) { IsWatch = true },
		"held" => new(store) { IsWatch = true, HoldsDevice = true },
		"stopped" => new(store) { IsWatch = true, Obstacle = new(WatchObstacleKind.Stopped, "The process ended with code 134.") },
		_ => null,
	};

	private bool IsWatch { get; init; }

	/// <summary>Another program has the first device of each profile.</summary>
	private bool HoldsDevice { get; init; }

	/// <summary>Why there are no values. Trying again takes a moment and doesn't help.</summary>
	private WatchObstacle? Obstacle { get; init; }

	private static readonly TimeSpan _Try = TimeSpan.FromSeconds(1.5);

	private readonly Dictionary<object, (string Key, Action<string> Send)> _Waiting = new(ReferenceEqualityComparer.Instance);

	public void Retry(string profileId) => _ = Task.Run(async () =>
	{
		await Task.Delay(_Try).ConfigureAwait(false);
		lock (_Gate)
		{
			foreach (var (key, send) in _Waiting.Values.Where(waiting => waiting.Key == profileId))
			{
				send(WatchObstacle.ToLine(key, Obstacle, isRetried: true));
			}
		}
	});

	/// <summary>Says which devices are pulled out. Null: none ever is.</summary>
	public SimulatedPlugs? Plugs
	{
		get;
		set => (field, MissingOf) = (value, value is null ? null : value.Missing);
	}

	/// <summary>The devices of a profile that are pulled out right now. Comes with <see cref="Plugs"/>; set alone by a test.</summary>
	internal Func<string, ImmutableHashSet<string>>? MissingOf { get; set; }

	/// <summary>The real source doesn't send the position of a blended curve yet, so this one only does when asked with "blend".</summary>
	private bool SendsBlend { get; init; }

	public void Subscribe(object receiver, string profileId, ImmutableArray<string> routes, int maxHz, Action<string> send, bool controls = false)
	{
		// The browser checks read this to see what the page asks for.
		Console.Error.WriteLine($"telemetry.subscribe {profileId} {maxHz} Hz, {(controls ? "controls, " : null)}{routes.Length} routes: {string.Join(' ', routes)}");
		var stop = new CancellationTokenSource();
		lock (_Gate)
		{
			End(receiver);
			if (routes.IsEmpty && !controls)
			{
				return;
			}

			if (Obstacle is not null)
			{
				_Waiting[receiver] = (profileId, send);
				send(WatchObstacle.ToLine(profileId, Obstacle));
				return;
			}

			_Running[receiver] = stop;
		}

		_ = Task.Run(() => SendAsync(profileId, routes, maxHz, controls, send, stop.Token));
	}

	public void Unsubscribe(object receiver)
	{
		lock (_Gate)
		{
			End(receiver);
		}
	}

	public void Dispose()
	{
		lock (_Gate)
		{
			foreach (var receiver in _Running.Keys.ToArray())
			{
				End(receiver);
			}
		}
	}

	private void End(object receiver)
	{
		_Waiting.Remove(receiver);
		if (_Running.Remove(receiver, out var stop))
		{
			stop.Cancel();
		}
	}

	private async Task SendAsync(string profileId, ImmutableArray<string> routes, int maxHz, bool controls, Action<string> send, CancellationToken stop)
	{
		Simulation? simulation = null;
		var revision = 0;
		string? layer = null;
		var sent = new Dictionary<string, Sample>();
		var sentControls = new Dictionary<SimulatedControl, int>();
		using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1.0 / maxHz));
		try
		{
			while (await timer.WaitForNextTickAsync(stop).ConfigureAwait(false))
			{
				if (simulation is null || revision != RevisionOf(profileId))
				{
					revision = RevisionOf(profileId);
					simulation = Read(profileId);
					sent.Clear();
					sentControls.Clear();
					if (simulation is null)
					{
						return;
					}
				}

				var time = _Clock.Elapsed;
				var (now, cause) = simulation.LayerAt(time.TotalSeconds);
				var isOther = layer != now;
				if (isOther && layer is not null)
				{
					send(LayerChanged(now, layer, cause));
				}

				layer = now;
				var missing = MissingOf?.Invoke(WatchKey.Split(profileId).ProfileId);
				if (HoldsDevice && simulation.Controls.Select(static control => control.Device).FirstOrDefault(static device => device is not null) is { } held)
				{
					missing = (missing ?? []).Add(held);
				}

				simulation.Lose(missing ?? [], time.TotalSeconds);
				var changed = new List<(string Id, Sample Sample)>();
				foreach (var id in routes)
				{
					if (simulation.At(id, now, time.TotalSeconds) is not { } sample)
					{
						continue;
					}

					sample = SendsBlend ? sample : sample with { Blend = null };
					if (!sent.TryGetValue(id, out var last) || last != sample)
					{
						sent[id] = sample;
						changed.Add((id, sample));
					}
				}

				if (changed.Count > 0 || isOther)
				{
					send(Telemetry(revision, time.TotalMilliseconds, now, changed));
				}

				if (controls)
				{
					var isFull = sentControls.Count == 0;
					var moved = new List<(SimulatedControl Control, int Value)>();
					foreach (var control in simulation.Controls)
					{
						var value = control.Device is { } device && missing?.Contains(device) == true ? Unavailable : simulation.At(control, time.TotalSeconds);
						if (!sentControls.TryGetValue(control, out var last) || last != value)
						{
							sentControls[control] = value;
							moved.Add((control, value));
						}
					}

					if (moved.Count > 0)
					{
						send(ControlsMessage(revision, time.TotalMilliseconds, isFull, moved));
					}
				}
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception exception)
		{
			// Nobody waits for this task, so a mistake in here would go unnoticed.
			Console.Error.WriteLine(exception);
		}
	}

	private int RevisionOf(string key) => WatchKey.Split(key) is (var profileId, null) ? store.Revision(profileId) : 0;

	private Simulation? Read(string key)
	{
		try
		{
			var (profileId, branch) = WatchKey.Split(key);
			if ((branch is null ? store.Read(profileId) : store.ReadBranch(profileId, branch)) is not { } text)
			{
				return null;
			}

			// The routes read the devices as they are in effect, not what the profile has otherwise than the library.
			var profile = LoadedProfile.FromDocument(ProfileJson.Parse(text), store.ReadDeviceFile);
			return new(profile.Document with { DeviceFile = null, Devices = profile.Devices }, IsWatch, SimulatedBuilds.KindsFromEnvironment());
		}
		catch (ProfileException)
		{
			return null;
		}
	}

	private string ControlsMessage(int revision, double milliseconds, bool isFull, List<(SimulatedControl Control, int Value)> moved) => Write("controls", json =>
	{
		json.WriteNumber("revision", revision);
		json.WriteNumber("t", Math.Round(milliseconds, 1));
		json.WriteBoolean("full", isFull);
		json.WriteStartArray("devices");
		foreach (var device in moved.Where(static entry => entry.Control.Device is not null).GroupBy(static entry => entry.Control.Device))
		{
			json.WriteStartObject();
			json.WriteString("device", device.Key);
			// A device that is pulled out has no values, as in what a real profile sends.
			json.WriteBoolean("available", device.All(static entry => entry.Value != Unavailable));
			json.WriteStartArray("axes");
			foreach (var (control, value) in device)
			{
				if (control.Axis is { } axis && value != Unavailable)
				{
					json.WriteStartObject();
					json.WriteString("axis", axis.ToString().ToLowerInvariant());
					json.WriteNumber("raw", value);
					json.WriteNumber("rawMin", 0);
					json.WriteNumber("rawMax", RawMax);
					json.WriteEndObject();
				}
			}

			json.WriteEndArray();
			json.WriteStartArray("buttons");
			foreach (var (control, value) in device)
			{
				if (control.Button is { } button && value != Unavailable)
				{
					json.WriteStartObject();
					json.WriteNumber("button", button);
					json.WriteBoolean("pressed", value != 0);
					json.WriteEndObject();
				}
			}

			json.WriteEndArray();
			// As the real source: only a device that has hats says so.
			if (device.Any(static entry => entry.Control.Hat is not null))
			{
				json.WriteStartArray("hats");
				foreach (var (control, value) in device)
				{
					if (control.Hat is { } hat)
					{
						json.WriteStartObject();
						json.WriteNumber("hat", hat);
						json.WriteString("direction", JoystickControls.HatDirectionOf(value) is { } direction
							? JsonNamingPolicy.CamelCase.ConvertName(direction.ToString())
							: null);
						json.WriteEndObject();
					}
				}

				json.WriteEndArray();
			}

			json.WriteEndObject();
		}

		json.WriteEndArray();
		Named("mouse", "buttons", "button", static control => control.MouseButton);
		Named("keyboard", "keys", "key", static control => control.Key);
		if (moved.Any(static entry => entry.Control.Computed is not null))
		{
			json.WriteStartArray("computed");
			foreach (var (control, value) in moved.Where(static entry => entry.Control.Computed is not null))
			{
				json.WriteStartObject();
				json.WriteString("source", control.Computed);
				json.WriteBoolean("available", value != Unavailable);
				if (value != Unavailable && control.IsButton)
				{
					json.WriteBoolean("pressed", value != 0);
				}
				else if (value != Unavailable)
				{
					json.WriteNumber("value", value / ComputedSteps);
				}

				json.WriteEndObject();
			}

			json.WriteEndArray();
		}

		return;

		void Named(string name, string list, string property, Func<SimulatedControl, string?> nameOf)
		{
			var entries = moved.Where(entry => nameOf(entry.Control) is not null || name == "mouse" && entry.Control is { Device: null, Axis: not null }).ToArray();
			if (entries.Length == 0)
			{
				return;
			}

			json.WriteStartObject(name);
			json.WriteBoolean("available", true);
			if (name == "mouse")
			{
				json.WriteStartArray("axes");
				foreach (var (control, value) in entries)
				{
					if (control.Axis is { } axis)
					{
						json.WriteStartObject();
						json.WriteString("axis", axis == Axis.Z ? "wheel" : axis.ToString().ToLowerInvariant());
						json.WriteNumber("raw", value);
						json.WriteEndObject();
					}
				}

				json.WriteEndArray();
			}

			json.WriteStartArray(list);
			foreach (var (control, value) in entries.Where(static entry => entry.Control.Axis is null))
			{
				json.WriteStartObject();
				json.WriteString(property, nameOf(control));
				json.WriteBoolean("pressed", value != 0);
				json.WriteEndObject();
			}

			json.WriteEndArray();
			json.WriteEndObject();
		}
	});

	private string LayerChanged(string layer, string previous, string cause) => Write("layer.changed", json =>
	{
		json.WriteString("layer", layer);
		json.WriteString("previous", previous);
		json.WriteString("cause", cause);
	});

	private string Telemetry(int revision, double milliseconds, string layer, List<(string Id, Sample Sample)> routes) => Write("telemetry", json =>
	{
		json.WriteNumber("revision", revision);
		json.WriteNumber("t", Math.Round(milliseconds, 1));
		json.WriteString("layer", layer);
		json.WriteStartArray("routes");
		foreach (var (id, sample) in routes)
		{
			json.WriteStartObject();
			json.WriteString("route", id);
			json.WriteBoolean("active", sample.Active);
			json.WriteBoolean("available", sample.Available);
			Number("raw", sample.Raw);
			Number("rawMin", sample.Raw is null ? null : 0);
			Number("rawMax", sample.Raw is null ? null : RawMax);
			Number("normalized", sample.Normalized);
			Number("scaled", sample.Scaled);
			Number("modified", sample.Modified);
			Number("output", sample.Output);
			Number("blend", sample.Blend);
			if (sample.Held is { } held)
			{
				json.WriteStartArray("held");
				foreach (var target in held)
				{
					json.WriteStartObject();
					switch (target)
					{
						case OutputButtonTargetDto button:
							json.WriteString("output", button.Output);
							json.WriteNumber("button", button.Button);
							break;
						case KeyTargetDto key:
							json.WritePropertyName("key");
							json.WriteRawValue(TelemetryControls.NameOf(key.Key), skipInputValidation: true);
							break;
						case MouseButtonTargetDto mouse:
							json.WritePropertyName("mouseButton");
							json.WriteRawValue(TelemetryControls.NameOf(new RuntimeControl(RuntimeControlKind.MouseButton, 0, (int)mouse.Button)), skipInputValidation: true);
							break;
					}

					json.WriteEndObject();
				}

				json.WriteEndArray();
			}

			if (sample.First is { } first)
			{
				json.WriteStartArray("parts");
				WritePart(first);
				if (sample.Second is { } second)
				{
					WritePart(second);
				}

				json.WriteEndArray();
			}

			json.WriteEndObject();
		}

		json.WriteEndArray();
		return;

		void WritePart(Part part)
		{
			json.WriteStartObject();
			json.WriteString("target", part.Target);
			json.WriteBoolean("active", part.Output is not null);
			Number("scaled", part.Scaled);
			Number("modified", part.Modified);
			Number("output", part.Output);
			json.WriteEndObject();
		}

		void Number(string name, double? value)
		{
			if (value is { } number)
			{
				json.WriteNumber(name, Math.Round(number, 5));
			}
			else
			{
				json.WriteNull(name);
			}
		}
	});

	private string Write(string type, Action<Utf8JsonWriter> write)
	{
		var buffer = new ArrayBufferWriter<byte>();
		using (var json = new Utf8JsonWriter(buffer))
		{
			json.WriteStartObject();
			json.WriteString("type", type);
			if (IsWatch)
			{
				json.WriteString("source", "watch");
			}

			write(json);
			json.WriteEndObject();
		}

		return Encoding.UTF8.GetString(buffer.WrittenSpan);
	}

	/// <summary>
	/// A control as a <c>controls</c> message names it. One of the four after the device is set, or <paramref name="Computed"/>,
	/// or <paramref name="Hat"/> with the device. An axis without a device is one of the mouse, with <see cref="InputAbstractions.Axis.Z"/> for the wheel.
	/// </summary>
	private readonly record struct SimulatedControl(string? Device, Axis? Axis = null, int? Button = null, string? MouseButton = null, string? Key = null,
		string? Computed = null, bool IsButton = false, int? Hat = null);

	/// <summary>In place of the value of a computed input that reads a missing device.</summary>
	private const int Unavailable = int.MinValue;

	// Values are compared as whole numbers, and a computed axis has five decimals.
	private const double ComputedSteps = 100_000.0;

	private readonly record struct Sample
	{
		public bool Active { get; init; }
		public bool Available { get; init; }
		public double? Raw { get; init; }
		public double? Normalized { get; init; }
		public double? Scaled { get; init; }
		public double? Modified { get; init; }
		public double? Output { get; init; }
		public double? Blend { get; init; }

		/// <summary>For a macro: what it holds down.</summary>
		public ImmutableArray<ButtonTargetDto>? Held { get; init; }

		/// <summary>The outputs of a route with two, as the real source names them.</summary>
		public Part? First { get; init; }

		/// <inheritdoc cref="First"/>
		public Part? Second { get; init; }
	}

	private readonly record struct Part(string Target, double? Scaled, double? Modified, double? Output);

	private static ImmutableArray<ButtonTargetDto> HeldBy(ImmutableArray<MacroActionDto>? steps)
	{
		var held = new List<ButtonTargetDto>();
		foreach (var step in steps ?? [])
		{
			ButtonTargetDto? pressed = step switch
			{
				PressDto press => new OutputButtonTargetDto { Output = press.Output, Button = press.Button },
				PressKeyDto press => new KeyTargetDto { Key = press.Key },
				PressMouseButtonDto press => new MouseButtonTargetDto { Button = press.Button },
				_ => null,
			};
			ButtonTargetDto? released = step switch
			{
				ReleaseDto release => new OutputButtonTargetDto { Output = release.Output, Button = release.Button },
				ReleaseKeyDto release => new KeyTargetDto { Key = release.Key },
				ReleaseMouseButtonDto release => new MouseButtonTargetDto { Button = release.Button },
				_ => null,
			};
			if (pressed is not null && !held.Contains(pressed))
			{
				held.Add(pressed);
			}
			else if (released is not null)
			{
				held.Remove(released);
			}
		}

		return [..held];
	}

	/// <summary>The profile's routes with the numbers of its file. Good enough to look at, not the runtime.</summary>
	private sealed class Simulation
	{
		private readonly ProfileDocument _Document;
		private readonly ImmutableArray<LayerDto> _Layers;
		private readonly Dictionary<string, RouteDto> _Routes = [];
		private readonly Dictionary<string, HashSet<string>> _Active = [];

		private const int MinButtons = 32;
		private const double SecondsPerControl = 2.0;
		private const int MostNested = 8;

		// Not empty if the controls move one after the other: the control of each step.
		private readonly ImmutableArray<SimulatedControl> _Steps = [];

		// By control, because the text it is worked out from is long and asked for with every message.
		private readonly Dictionary<object, double> _Phases = [];

		/// <summary>More than the profile knows, as a real device may have: every axis, and one button more.</summary>
		public ImmutableArray<SimulatedControl> Controls { get; }

		private readonly CustomKinds _Kinds;

		/// <summary>
		/// The devices that are pulled out right now. As in a real profile, such a device counts as let go: its buttons
		/// are released and its axes are in neutral. Nothing is read from it, so its routes have no raw value.
		/// </summary>
		private ImmutableHashSet<string> _Lost = [];

		// Since when. A toggle stays as it was then.
		private readonly Dictionary<string, double> _LostAt = new(StringComparer.OrdinalIgnoreCase);

		/// <param name="devices">Those that are pulled out now.</param>
		/// <param name="seconds">The time of this look.</param>
		public void Lose(ImmutableHashSet<string> devices, double seconds)
		{
			if (ReferenceEquals(devices, _Lost))
			{
				return;
			}

			_Lost = devices;
			foreach (var back in _LostAt.Keys.Where(device => !devices.Contains(device)).ToArray())
			{
				_LostAt.Remove(back);
			}

			foreach (var device in devices)
			{
				_LostAt.TryAdd(device, seconds);
			}
		}

		private bool IsLost(string? device) => device is not null && _LostAt.ContainsKey(device);

		/// <summary>
		/// What the profile reads and the device is known not to have. It counts as let go, as on a lost device. Whatever
		/// else the device isn't known to have moves all the same, see <see cref="Controls"/>.
		/// </summary>
		private readonly HashSet<SimulatedControl> _Lacking = [];

		private bool IsLacking(SimulatedControl control) =>
			_Lacking.Count > 0 && control.Device is { } device && _Lacking.Contains(control with { Device = device.ToLowerInvariant() });

		private void FindLacking(JsonNode? node)
		{
			if (node is JsonArray array)
			{
				foreach (var item in array)
				{
					FindLacking(item);
				}
			}

			if (node is not JsonObject found)
			{
				return;
			}

			if (found["device"] is JsonValue name && name.TryGetValue(out string? alias) && _Document.Devices?.GetValueOrDefault(alias)?.Identities?.Values.FirstOrDefault() is { } identity)
			{
				var key = alias.ToLowerInvariant();
				if (found["axis"] is JsonValue axisName && axisName.TryGetValue(out string? text) && Enum.TryParse<Axis>(text, ignoreCase: true, out var axis)
				    && identity.Axes is { IsDefaultOrEmpty: false } axes && !axes.Contains(axis))
				{
					_Lacking.Add(new(key, Axis: axis));
				}

				if (found["button"] is JsonValue buttonNumber && buttonNumber.TryGetValue(out int button) && button > identity.ButtonCount)
				{
					_Lacking.Add(new(key, Button: button));
				}

				if (found["hat"] is JsonValue hatNumber && hatNumber.TryGetValue(out int hat) && hat > identity.HatCount)
				{
					_Lacking.Add(new(key, Hat: hat));
				}
			}

			foreach (var (_, value) in found)
			{
				FindLacking(value);
			}
		}

		/// <summary>The lost device that something reads, also through states. Not through a toggle, which keeps its value.</summary>
		private string? LostDeviceOf(object? source, int depth = 0)
		{
			if (_LostAt.Count == 0 && _Lacking.Count == 0 || depth >= MostNested)
			{
				return null;
			}

			SimulatedControl? control = source switch
			{
				DeviceAxisSourceDto axis => new(axis.Device, Axis: axis.Axis),
				DeviceButtonSourceDto button => new(button.Device, Button: button.Button),
				HatSourceDto hat => new(hat.Device, Hat: hat.Hat),
				_ => null,
			};
			return control is { Device: { } device } read ? IsLost(device) || IsLacking(read) ? device : null
				: source is ComputedButtonSourceDto { Source: var id } ? LostDeviceOf(id, depth + 1)
				: null;
		}

		private string? LostDeviceOf(string state, int depth) => _LostAt.Count == 0 && _Lacking.Count == 0 || _Document.Computed?.GetValueOrDefault(state) is not { Package: null } found ? null
			: found.Type == BuiltInSources.AxisZone ? LostDeviceOf(BuiltInSources.AxisIn(found), depth)
			: found.Type == BuiltInSources.ButtonState && !IsToggle(found) ? LostDeviceOf(BuiltInSources.ButtonIn(found), depth)
			: null;

		private static bool IsToggle(ComputedSourceDto state) => BuiltInSources.TextIn(state, BuiltInSources.Settings.How) == BuiltInSources.Settings.Toggle;

		/// <summary>Where the profile says that the axis rests, -1 to 1. If it doesn't say, as <see cref="AxisBinding.Neutral"/>.</summary>
		private double Rest(string device, Axis axis)
		{
			var neutral = _Document.Devices?.GetValueOrDefault(device)?.Axes?
				.FirstOrDefault(entry => Enum.TryParse<Axis>(entry.Key, ignoreCase: true, out var known) && known == axis).Value?.Neutral;
			return neutral switch
			{
				{ Kind: NeutralKind.Min } => -1.0,
				{ Kind: NeutralKind.Max } => 1.0,
				{ Kind: NeutralKind.Value, Value: { } value } => Math.Clamp(value, -1.0, 1.0),
				null when axis is Axis.Slider1 or Axis.Slider2 => -1.0,
				_ => 0.0,
			};
		}

		public Simulation(ProfileDocument document, bool isOneByOne, CustomKinds kinds)
		{
			_Document = document;
			_Kinds = kinds;
			var controls = new List<SimulatedControl>();
			var steps = new List<SimulatedControl>();
			foreach (var (alias, device) in document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty)
			{
				var identity = device.Identities?.Values.FirstOrDefault();
				var last = Math.Max(MinButtons, identity?.ButtonCount ?? 0) + 1;
				controls.AddRange(Enum.GetValues<Axis>().Select(axis => new SimulatedControl(alias, Axis: axis)));
				controls.AddRange(Enumerable.Range(1, last).Select(button => new SimulatedControl(alias, Button: button)));
				// Only the hats that the device is known to have: a device without one must look as it always did.
				var hats = Math.Min(identity?.HatCount ?? 0, HatStates.MaxHats);
				controls.AddRange(Enumerable.Range(1, hats).Select(hat => new SimulatedControl(alias, Hat: hat)));
				steps.AddRange(
				[
					new(alias, Axis: identity?.Axes is { IsDefaultOrEmpty: false } axes ? axes[0] : Axis.X),
					new(alias, Button: 1),
					new(alias, Axis: Axis.Rz),
					new(alias, Button: last),
				]);
				if (hats > 0)
				{
					steps.Add(new(alias, Hat: 1));
				}
			}

			foreach (var route in document.Routes ?? [])
			{
				switch ((route as ButtonRouteDto)?.Source ?? (route as MacroRouteDto)?.Source)
				{
					case MouseButtonSourceDto mouse when (NamedMouseButton)mouse.Button.Index is var named && Enum.IsDefined(named):
						controls.Add(new(null, MouseButton: named.ToString().ToLowerInvariant()));
						break;
					case KeySourceDto key:
						controls.Add(new(null, Key: key.Key.ToString()));
						break;
					case ComputedButtonSourceDto button:
						controls.Add(ControlOf(button));
						break;
				}

				// Those that only a modifier or a mode uses are left out.
				if (AxisOf(route) is ComputedAxisSourceDto axis)
				{
					controls.Add(new(null, Computed: axis.Source));
				}
				else if (AxisOf(route) is MouseAxisSourceDto { Axis: var moves })
				{
					controls.Add(new(null, Axis: moves switch { MouseAxis.X => Axis.X, MouseAxis.Y => Axis.Y, _ => Axis.Z }));
				}
			}

			// The states all have a value, used or not.
			controls.AddRange((document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty)
				.Where(static source => BuiltInSources.Find(source.Value.Type, source.Value.Package) is not null)
				.Select(static source => new SimulatedControl(null, Computed: source.Key, IsButton: true)));
			FindLacking(JsonNode.Parse(ProfileJson.Write(document)));
			Controls = [..controls.Distinct().Where(control => !IsLacking(control))];
			_Steps = isOneByOne ? [..steps] : [];
			_Layers = document.Layers is { IsDefaultOrEmpty: false } layers ? layers : [new() { Id = LayerDto.MainId }];
			foreach (var route in document.Routes ?? [])
			{
				_Routes[route.Id] = route;
			}

			foreach (var layer in _Layers)
			{
				_Active[layer.Id] = ActiveIn(layer);
			}
		}

		public (string Layer, string Cause) LayerAt(double seconds)
		{
			var layer = _Layers[(int)(seconds / SecondsPerMode) % _Layers.Length].Id;
			var isCycle = (_Document.LayerControls ?? []).Any(control => control is CycleLayersDto cycle && cycle.Layers.Any(id => Same(id, layer)));
			return (layer, isCycle ? "cycle" : "hold");
		}

		public Sample? At(string routeId, string layer, double seconds)
		{
			if (!_Routes.TryGetValue(routeId, out var route))
			{
				return null;
			}

			var isActive = _Active[layer].Contains(routeId);
			if (((route as ButtonRouteDto)?.Source ?? (route as MacroRouteDto)?.Source) is ComputedButtonSourceDto { Source: var pressed } && IsMissing(pressed)
			    || AxisOf(route) is ComputedAxisSourceDto { Source: var computed } && IsMissing(computed))
			{
				return new() { Active = isActive };
			}

			switch (route)
			{
				case ButtonRouteDto button:
					return Button(button.Source);
				case MacroRouteDto macro:
					// While its input is held, it holds what its steps press and don't let go again. Good enough to look at.
					var input = Button(macro.Source);
					ImmutableArray<ButtonTargetDto> held = input.Normalized is > 0 ? HeldBy(macro.OnPress) : [];
					return input with { Output = null, Held = held };
				case AxisRouteDto axis:
					return Axis(axis.Source, axis.Scale ?? 1.0, axis.Offset ?? 0.0, axis.Modifier);
				case AxisToMouseRouteDto mouse:
					return Axis(mouse.Source, 1.0, 0.0, mouse.Modifier);
				case AxisToScrollRouteDto scroll:
					return Axis(scroll.Source, 1.0, 0.0, scroll.Modifier);
				// The real source knows nothing of a route without any output.
				case ZonesRouteDto unbound when unbound.Zones.All(static zone => zone.Target is null):
					return null;
				case ZonesRouteDto zones:
					var value = Normalized(Read(zones.Source), seconds);
					return new()
					{
						Active = isActive,
						Available = true,
						Raw = Raw(zones.Source, seconds),
						Normalized = value,
						Output = isActive ? zones.Zones.Any(zone => zone.Target is not null && (value >= zone.Min && value <= zone.Max) != (zone.Inverted ?? false)) ? 1.0 : 0.0 : null,
					};
				case MergedAxisRouteDto merged:
				{
					// The message has the way of the first input. The second one only shows in the output.
					var first = Axis(merged.First.Source, merged.First.Scale ?? 1.0, merged.First.Offset ?? 0.0, merged.First.Modifier);
					double? none = null;
					var second = Apply(merged.Second.Modifier, Normalized(merged.Second.Source, seconds) * (merged.Second.Scale ?? 1.0) + (merged.Second.Offset ?? 0.0), seconds, ref none, 0);
					var curved = first.Modified ?? 0.0;
					double? merge = isActive
						? Math.Clamp(merged.Mode switch
						{
							MergeMode.Average => (curved + second) * 0.5,
							MergeMode.Min => Math.Min(curved, second),
							MergeMode.Max => Math.Max(curved, second),
							MergeMode.Multiply => curved * second,
							_ => curved + second,
						}, -1.0, 1.0)
						: null;
					return first with { Output = merge, First = new("target", first.Scaled, first.Modified, merge) };
				}
				case FineAxisRouteDto fine:
				{
					// Without the levers and the hysteresis of the real one.
					var both = Axis(fine.Source, fine.Scale ?? 1.0, fine.Offset ?? 0.0, fine.Modifier);
					if (both.Modified is not { } moved)
					{
						return both;
					}

					var isFine = fine.FineScale > 0.0 && Math.Abs(moved) <= fine.FineScale;
					var coarse = isFine ? 0.0 : Math.Clamp(moved, -1.0, 1.0);
					return both with
					{
						Output = coarse,
						First = new("coarse", both.Scaled, moved, coarse),
						Second = new("fine", both.Scaled, moved, isFine ? moved / fine.FineScale : 0.0),
					};
				}
				case AbsoluteRelativeRouteDto relative:
				{
					// The real one pushes until the game's value is where the input says. This pushes while the input moves.
					var target = Axis(relative.Source, 1.0, 0.0, null);
					if (target.Normalized is not { } now || !isActive)
					{
						return target with { Scaled = null, Modified = null, Output = null };
					}

					const double Step = 0.05;
					var push = Math.Clamp((now - Normalized(Read(relative.Source), seconds - Step)) / Step, -1.0, 1.0);
					return relative.Increase == relative.Decrease
						? target with { Scaled = now, Modified = now, Output = push, First = new("increase", now, now, push) }
						: target with
						{
							Scaled = now, Modified = now, Output = Math.Max(push, 0.0),
							First = new("increase", now, now, Math.Max(push, 0.0)),
							Second = new("decrease", now, now, Math.Max(-push, 0.0)),
						};
				}
				default:
					return new() { Active = isActive };
			}

			Sample Button(ButtonSourceDto source)
			{
				var pressed = IsPressed(source, seconds) ? 1.0 : 0.0;
				return new() { Active = isActive, Available = true, Normalized = pressed, Output = isActive ? pressed : null };
			}

			// With the range and direction that the compiler gives it.
			AxisSourceDto Read(AxisSourceDto source) => AxisReading.SourcesOf(route) is [var input]
				? As(input.Source, AxisReading.Of(_Document.Devices, input.Source, input.HasRouteSettings))
				: source;

			Sample Axis(AxisSourceDto source, double scale, double offset, ModifierDto? modifier)
			{
				var normalized = Normalized(Read(source), seconds);
				var scaled = normalized * scale + offset;
				double? blend = null;
				var modified = Apply(modifier, scaled, seconds, ref blend, 0);
				return new()
				{
					Active = isActive,
					Available = true,
					Raw = Raw(source, seconds),
					Normalized = normalized,
					Scaled = isActive ? scaled : null,
					Modified = isActive ? modified : null,
					Output = isActive ? Math.Clamp(modified, -1.0, 1.0) : null,
					Blend = isActive ? blend : null,
				};
			}
		}

		// Each kind of modifier the page can draw. The others let the value through.
		private double Apply(ModifierDto? modifier, double value, double seconds, ref double? blend, int depth)
		{
			if (depth > 8)
			{
				return value;
			}

			switch (modifier)
			{
				case CurveReferenceDto reference:
					return Apply(_Document.Curves?.GetValueOrDefault(reference.Curve), value, seconds, ref blend, depth + 1);
				case CurveDto curve:
					return Curve(curve, value);
				case AxisValueDto axis:
					var lever = axis.Source is DeviceAxisSourceDto known ? As(known, AxisReading.InModifier(_Document.Devices, known)) : axis.Source;
					return Apply(axis.Modifier, Normalized(lever, seconds), seconds, ref blend, depth + 1);
				case BlendedCurveDto blended:
					double? inner = null;
					var factor = 0.0;
					foreach (var source in blended.Factors)
					{
						factor = Math.Max(factor, Math.Clamp(Apply(source, 0.0, seconds, ref inner, depth + 1), 0.0, 1.0));
					}

					factor = Math.Clamp(Apply(blended.FactorCurve, factor, seconds, ref inner, depth + 1), 0.0, 1.0);
					var low = blended.FactorLow ?? 0.0;
					var share = low + ((blended.FactorHigh ?? 1.0) - low) * factor;
					blend = share;
					return Apply(blended.Normal, value, seconds, ref inner, depth + 1) * (1.0 - share)
					       + Apply(blended.Precision, value, seconds, ref inner, depth + 1) * share;
				default:
					return value;
			}
		}

		private static double Curve(CurveDto dto, double value) => new AxisCurve
		{
			Max = dto.Max ?? 1.0,
			Exponent = dto.Exponent ?? 1.0,
			LinearShare = dto.LinearShare ?? 0.0,
			Saturation = dto.Saturation ?? 1.0,
		}.CreateModifierRuntimeContext<JoystickDevice>(null!).Apply(value, null!, ApplyMode.Peek);

		// -1 to 1. Routes of the same input get the same position.
		private double Position(AxisSourceDto source, double seconds)
		{
			if (source is DeviceAxisSourceDto { Device: var alias, Axis: var held } && (IsLost(alias) || IsLacking(new(alias, Axis: held))))
			{
				return Rest(alias, held);
			}

			if (!_Steps.IsEmpty && source is DeviceAxisSourceDto { Axis: var axis } device)
			{
				var (step, progress) = StepAt(seconds);
				var turn = step.Axis == axis && Same(step.Device!, device.Device) ? progress * 2.0 * Math.PI : 0.0;
				return axis is Axis.Slider1 or Axis.Slider2 ? -Math.Cos(turn) : Math.Sin(turn);
			}

			var phase = Phase(source, source, InputKey);
			return Math.Sin(seconds * (0.6 + phase * 0.1) + phase);
		}

		/// <summary>What a <c>controls</c> message says: the raw position, or 1 and 0.</summary>
		public int At(SimulatedControl control, double seconds) => control.Computed is { } computed && IsMissing(computed) ? Unavailable
			: control is { Computed: { } id, IsButton: false } ? (int)Math.Round(Normalized(new ComputedAxisSourceDto { Source = id }, seconds) * ComputedSteps)
			: control is { Device: { } device, Axis: { } axis }
			? Raw(new DeviceAxisSourceDto { Device = device, Axis = axis }, seconds) is { } raw ? (int)raw : Unavailable
			: control is { Device: null, Axis: { } mouse } ? MouseCounts(mouse, seconds)
			: control.Hat is not null ? (int)JoystickControls.HatValue(HatAt(control, seconds))
			: IsPressed(control, seconds) ? 1 : 0;

		// The mouse goes there and back in two seconds and then rests for two. The wheel turns by a notch each second.
		private static int MouseCounts(Axis axis, double seconds) =>
			axis == Axis.Z ? (int)seconds * 120
			: seconds % 4.0 is var at && at < 2.0 ? (int)(600.0 * Math.Sin(at * Math.PI))
			: 0;

		private static AxisSourceDto? AxisOf(RouteDto route) => route switch
		{
			AxisRouteDto axis => axis.Source,
			ZonesRouteDto zones => zones.Source,
			AxisToMouseRouteDto mouse => mouse.Source,
			AxisToScrollRouteDto scroll => scroll.Source,
			MergedAxisRouteDto merged => merged.First.Source,
			FineAxisRouteDto fine => fine.Source,
			AbsoluteRelativeRouteDto relative => relative.Source,
			_ => null,
		};

		// A device without anything to recognize it by stands for one that isn't connected. A state that reads a lost one is off and has no value.
		private bool IsMissing(string computed) => LostDeviceOf(computed, 0) is not null
			|| _Document.Computed?.GetValueOrDefault(computed) is { } source && source.Settings.ToJsonString() is var text
			&& (_Document.Devices ?? ImmutableSortedDictionary<string, DeviceDto>.Empty)
			.Any(device => device.Value.Identities is null or { IsEmpty: true } && text.Contains($"\"{device.Key}\"", StringComparison.OrdinalIgnoreCase));

		private bool IsUncentered(string computed) =>
			_Document.Computed?.GetValueOrDefault(computed) is { } source && _Kinds.Find(source.Type, source.Package)?.Schema.Centered == false;

		private bool IsPressed(ButtonSourceDto source, double seconds, int depth = 0) => source switch
		{
			HatSourceDto hat => IsPressed(hat, seconds),
			ProcessSourceDto program when _Steps.IsEmpty => IsProgram(program.Program, program.Condition == ProcessConditionKind.Running, seconds),
			_ => IsPressed(ControlOf(source), seconds, depth),
		};

		/// <summary>A program runs for four of six seconds, and in the middle of that it is in front for two. So one in front always runs.</summary>
		private bool IsProgram(string name, bool isRunning, double seconds)
		{
			var program = ProgramNames.Key(name).ToLowerInvariant();
			var time = (seconds + Phase(program, program, static program => program)) % 6.0;
			return isRunning ? time < 4.0 : time is >= 1.0 and < 3.0;
		}

		private bool IsPressed(SimulatedControl control, double seconds, int depth = 0)
		{
			if (IsLost(control.Device) || IsLacking(control))
			{
				return false;
			}

			if (control.Computed is { } id && depth < MostNested && _Document.Computed?.GetValueOrDefault(id) is { } state
			    && BuiltInSources.Find(state.Type, state.Package) is not null)
			{
				// As in a real profile: pulling a cable presses nothing, so what reads a lost device is off, inverted or not.
				return LostDeviceOf(id, depth) is null && IsOn(state, control, seconds, depth) != (state.Inverted ?? false);
			}

			if (_Steps.IsEmpty)
			{
				return (seconds + Phase(control, control, static control => control.ToString())) % 4.0 < 1.0;
			}

			var (step, progress) = StepAt(seconds);
			return step.Button is { } button && button == control.Button && Same(step.Device!, control.Device ?? string.Empty) && progress is > 0.2 and < 0.7;
		}

		/// <summary>From the same simulated inputs as everything else, so that a zone is on while its axis is seen in it.</summary>
		private bool IsOn(ComputedSourceDto state, SimulatedControl control, double seconds, int depth)
		{
			switch (state.Type)
			{
				case BuiltInSources.AxisZone when BuiltInSources.AxisIn(state) is { } axis:
					var value = Normalized(axis is DeviceAxisSourceDto known ? As(known, AxisReading.InModifier(_Document.Devices, known)) : axis, seconds);
					return value >= Number(BuiltInSources.Settings.Min) && value <= Number(BuiltInSources.Settings.Max);
				case BuiltInSources.ButtonState when BuiltInSources.ButtonIn(state) is { } button:
					// Every second press of a toggle switches it off. Presses come every four seconds, as long as there is a button.
					return IsToggle(state)
						? (LostDeviceOf(button, depth) is { } lost ? _LostAt.GetValueOrDefault(lost) : seconds) % 8.0 < 4.0
						: IsPressed(button, seconds, depth + 1);
				case BuiltInSources.Program when BuiltInSources.TextIn(state, BuiltInSources.Settings.Program) is { } program:
					return IsProgram(program, BuiltInSources.TextIn(state, BuiltInSources.Settings.When) == BuiltInSources.Settings.Running, seconds);
				default:
					return (seconds + Phase(control, control, static program => program.ToString())) % 6.0 < 3.0;
			}

			double Number(string setting) => state.Settings[setting] is { } number && double.TryParse(number.ToJsonString(), CultureInfo.InvariantCulture, out var parsed) ? parsed : 0.0;
		}

		/// <summary>
		/// Where a hat is pushed. By itself it goes once around with a rest after every direction. One after the other, it is
		/// pushed up and then up and to the right, so that a look shows that "up" stays pressed on the diagonal.
		/// </summary>
		private HatDirection? HatAt(SimulatedControl hat, double seconds)
		{
			if (IsLost(hat.Device) || IsLacking(hat))
			{
				return null;
			}

			if (_Steps.IsEmpty)
			{
				var turn = (seconds + Phase(hat, hat, static control => control.ToString())) / 1.5;
				return turn % 1.0 < 0.6 ? (HatDirection)((int)turn % 8) : null;
			}

			var (step, progress) = StepAt(seconds);
			return step.Hat != hat.Hat || !Same(step.Device!, hat.Device ?? string.Empty) ? null
				: progress is > 0.15 and < 0.45 ? HatDirection.Up
				: progress is >= 0.45 and < 0.75 ? HatDirection.UpRight
				: null;
		}

		private bool IsPressed(HatSourceDto hat, double seconds) =>
			// The control as the list has it, so that the route and the row of the hat agree.
			default(HatStates).With(1, HatAt(Controls.FirstOrDefault(control => control.Hat == hat.Hat && Same(control.Device!, hat.Device),
				new(hat.Device, Hat: hat.Hat)), seconds)).IsPressed(1, hat.Direction);

		private (SimulatedControl Control, double Progress) StepAt(double seconds)
		{
			var steps = seconds / SecondsPerControl;
			return (_Steps[(int)steps % _Steps.Length], steps % 1.0);
		}

		private static SimulatedControl ControlOf(ButtonSourceDto source) => source switch
		{
			DeviceButtonSourceDto button => new(button.Device, Button: button.Button),
			MouseButtonSourceDto mouse => new(null, MouseButton: ((NamedMouseButton)mouse.Button.Index).ToString().ToLowerInvariant()),
			KeySourceDto key => new(null, Key: key.Key.ToString()),
			ComputedButtonSourceDto computed => new(null, Computed: computed.Source, IsButton: true),
			_ => new(source.ToString()),
		};

		private double? Raw(AxisSourceDto source, double seconds) =>
			source is DeviceAxisSourceDto { Device: var device, Axis: var axis } && !IsLost(device) && !IsLacking(new(device, Axis: axis)) ? Math.Round((Position(source, seconds) + 1.0) / 2.0 * RawMax) : null;

		private static DeviceAxisSourceDto As(DeviceAxisSourceDto source, AxisReading reading) =>
			source with { Mode = reading.Mode, Invert = reading.Invert };

		private double Normalized(AxisSourceDto source, double seconds)
		{
			var value = Position(source, seconds);
			if (source is ComputedAxisSourceDto computed)
			{
				// From here on the same as an axis of a device in that range.
				source = new DeviceAxisSourceDto
				{
					Device = string.Empty, Axis = Axis.X, Invert = computed.Invert, Deadzone = computed.Deadzone,
					Mode = IsUncentered(computed.Source) ? AxisMode.Unsigned : null,
				};
			}

			if (source is not DeviceAxisSourceDto axis)
			{
				return source is MouseAxisSourceDto { Invert: true } ? -value : value;
			}

			var isUnsigned = axis.Mode == AxisMode.Unsigned;
			value = isUnsigned ? (value + 1.0) / 2.0 : value;
			if (axis.Invert == true)
			{
				value = isUnsigned ? 1.0 - value : -value;
			}

			var deadzone = axis.Deadzone ?? 0.0;
			return Math.Abs(value) <= deadzone ? 0.0 : Math.CopySign((Math.Abs(value) - deadzone) / (1.0 - deadzone), value);
		}

		// 0 to 4, the same in every run.
		private double Phase<T>(object key, T source, Func<T, string> textOf)
		{
			if (!_Phases.TryGetValue(key, out var phase))
			{
				var hash = textOf(source).Aggregate(17u, static (hash, letter) => unchecked(hash * 31u + letter));
				_Phases[key] = phase = hash % 400u / 100.0;
			}

			return phase;
		}

		/// <summary>The routes that work in a mode, by the rules of the runtime's routing table.</summary>
		private HashSet<string> ActiveIn(LayerDto layer)
		{
			var active = new HashSet<string>();
			var sources = new HashSet<string>();
			var targets = new HashSet<string>();
			var current = layer;
			for (var steps = 0; current is not null && steps < _Layers.Length; steps++)
			{
				var own = _Routes.Values.Where(route => Same(route.Layer, current.Id)
				                                        && !sources.Contains(SourceKey(route))
				                                        && !targets.Contains(TargetKey(route))).ToArray();
				foreach (var route in own)
				{
					active.Add(route.Id);
					if (TargetKey(route) is { Length: > 0 } target)
					{
						targets.Add(target);
					}

					if ((current.HideSameSource ?? true) && SourceKey(route) is { Length: > 0 } source)
					{
						sources.Add(source);
					}
				}

				var parent = current.Base ?? LayerDto.MainId;
				current = Same(current.Id, LayerDto.MainId) ? null : _Layers.FirstOrDefault(other => Same(other.Id, parent));
			}

			return active;
		}

		private static string SourceKey(RouteDto route) => route switch
		{
			AxisRouteDto axis => InputKey(axis.Source),
			ZonesRouteDto zones => InputKey(zones.Source),
			AxisToMouseRouteDto mouse => InputKey(mouse.Source),
			AxisToScrollRouteDto scroll => InputKey(scroll.Source),
			_ => string.Empty,
		};

		private static string InputKey(AxisSourceDto source) => source switch
		{
			DeviceAxisSourceDto axis => $"{axis.Device.ToUpperInvariant()}/{axis.Axis}",
			MouseAxisSourceDto mouse => $"mouse:{mouse.Axis}",
			ComputedAxisSourceDto computed => $"computed:{computed.Source.ToUpperInvariant()}",
			_ => string.Empty,
		};

		private static string TargetKey(RouteDto route) =>
			route is AxisRouteDto axis ? $"{axis.Target.Output.ToUpperInvariant()}/{axis.Target.Axis}" : string.Empty;

		private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
	}
}
