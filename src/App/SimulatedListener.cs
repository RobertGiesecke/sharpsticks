using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using SharpSticks.InputAbstractions;
using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.OutputAbstractions;
// Also a global using of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// Made-up devices to listen to, to look at the editor without touching a real one. The devices are those of
/// SHARPSTICKS_DEVICES_FILE, whether a profile knows them or not, and <see cref="Variable"/> names a text file
/// that says what somebody does with them. Each of its lines is one move, and a line that is added later is
/// done when it is found:
/// <code>
/// { "device": 3, "axis": "x", "value": 0.4 }
/// { "device": 0, "button": 5, "pressed": true }
/// { "device": 0, "hat": 1, "direction": "up" }
/// { "key": "F5", "pressed": true }
/// { "mouseButton": "X1", "pressed": false }
/// { "device": 3, "plugged": false }
/// { "device": 3, "silent": true }
/// { "mouseAxis": "x", "counts": 120 }
/// </code>
/// The device is its number in the list. An axis goes from -1 to 1 and rests at 0, a slider at -1. A device
/// that is pulled out is gone for whoever listens, until a line plugs it in again. The mouse moves on by its
/// counts, which can be negative. A hat without a direction is at rest. A silent device seems to be at rest whenever
/// somebody begins to listen, until something on it is moved (<see cref="JoystickDevice.StartsSilent"/>).
/// </summary>
internal sealed class SimulatedListener : IInputListener, IDisposable
{
	public const string Variable = "SHARPSTICKS_LISTEN_FILE";

	private static readonly TimeSpan _LookEvery = TimeSpan.FromMilliseconds(20);

	private readonly string _System;
	private readonly ImmutableArray<Stick> _Sticks;
	private readonly Mouse _Mouse = new();
	private readonly Keyboard _Keyboard = new();
	private readonly LocalListener _Listener;
	private readonly Lock _Gate = new();
	private readonly HashSet<int> _Gone = [];
	private readonly string? _Path;
	private readonly CancellationTokenSource _Stop = new();
	private long _Read;

	/// <param name="devices">What is connected, as <c>sharpsticks devices</c> prints it.</param>
	/// <param name="path">The file with the moves. Null if only <see cref="Do"/> makes them.</param>
	public SimulatedListener(DeviceList devices, string? path = null)
	{
		_System = devices.System;
		_Sticks = [..(devices.Devices ?? []).OrderBy(static device => device.Number).Select(static device => new Stick(device))];
		_Listener = new((accept, ignored) =>
		{
			var there = Present(ignored);
			foreach (var stick in _Sticks)
			{
				stick.Open();
			}

			var loop = new ListenLoop(_System, there, _Mouse, _Keyboard, accept);
			loop.Plugs = _ =>
			{
				// The loop keeps the order in which they came, as with real ones.
				var now = Present(ignored);
				var hasChanged = false;
				foreach (var stick in there.Except(now))
				{
					hasChanged |= loop.Remove(stick) is not null;
				}

				foreach (var stick in now.Except(there))
				{
					loop.Add(stick);
					hasChanged = true;
				}

				there = now;
				return hasChanged;
			};
			return (loop, static () => { });
		});
		_Path = path;
		if (path is not null)
		{
			// What is in the file already was for an app before this one.
			_Read = File.Exists(path) ? new FileInfo(path).Length : 0;
			_ = Task.Run(FollowAsync);
		}
	}

	private ImmutableArray<Stick> Present(IgnoredHardware? ignored)
	{
		ImmutableArray<Stick> present;
		lock (_Gate)
		{
			present = [.._Sticks.Where(stick => !_Gone.Contains(stick.DeviceId))];
		}

		return ignored?.Without(present, static stick => new() { ProductName = stick.Name, ProductGuid = stick.ProductGuid, InstanceGuid = stick.InstanceGuid }) ?? present;
	}

	/// <summary>Null unless the environment asks for it.</summary>
	public static SimulatedListener? FromEnvironment()
	{
		// Devices that are made up have nothing real to listen to, also when nobody plays moves on them.
		var path = Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } moves ? moves : null;
		var list = Environment.GetEnvironmentVariable("SHARPSTICKS_DEVICES_FILE") is { Length: > 0 } file && File.Exists(file) ? file : null;
		if (path is null && list is null)
		{
			return null;
		}

		return new(list is null ? new() { System = DeviceMatching.CurrentPlatform ?? DeviceMatching.Windows } : DeviceList.Parse(File.ReadAllText(list)), path);
	}

	public void Start(object receiver, ImmutableArray<RuntimeControlKind> accept, Action<string> send, IgnoredHardware? ignored = null) =>
		_Listener.Start(receiver, accept, send, ignored);
	public bool Restart(object receiver) => _Listener.Restart(receiver);
	public bool Stop(object receiver) => _Listener.Stop(receiver);

	public void Dispose()
	{
		_Stop.Cancel();
		_Listener.Dispose();
	}

	/// <summary>Makes one move.</summary>
	/// <param name="line">As in the file.</param>
	/// <returns>False if the line says nothing that can be done.</returns>
	public bool Do(string line)
	{
		try
		{
			using var document = JsonDocument.Parse(line);
			var move = document.RootElement;
			var isPressed = move.TryGetProperty("pressed", out var pressed) && pressed.ValueKind == JsonValueKind.True;
			if (move.TryGetProperty("key", out var key))
			{
				return Enum.TryParse<NamedKey>(key.GetString(), ignoreCase: true, out var named) && _Keyboard.Set(named, isPressed);
			}

			if (move.TryGetProperty("mouseButton", out var mouseButton))
			{
				return Enum.TryParse<NamedMouseButton>(mouseButton.GetString(), ignoreCase: true, out var named) && _Mouse.Set(named, isPressed);
			}

			if (move.TryGetProperty("mouseAxis", out var mouseAxis))
			{
				return Enum.TryParse<MouseAxis>(mouseAxis.GetString(), ignoreCase: true, out var which) && Enum.IsDefined(which)
				       && move.TryGetProperty("counts", out var counts) && counts.TryGetInt64(out var by) && _Mouse.Move(which, by);
			}

			if (!move.TryGetProperty("device", out var number) || !number.TryGetInt32(out var index) || _Sticks.FirstOrDefault(known => known.DeviceId == index) is not { } stick)
			{
				return false;
			}

			if (move.TryGetProperty("plugged", out var plugged))
			{
				lock (_Gate)
				{
					return plugged.ValueKind == JsonValueKind.True ? _Gone.Remove(index) : plugged.ValueKind == JsonValueKind.False && _Gone.Add(index);
				}
			}

			if (move.TryGetProperty("silent", out var silent))
			{
				stick.IsSilent = silent.ValueKind == JsonValueKind.True;
				return true;
			}

			if (move.TryGetProperty("button", out var button))
			{
				return button.TryGetInt32(out var which) && stick.SetButton(which, isPressed);
			}

			if (move.TryGetProperty("hat", out var hat))
			{
				return hat.TryGetInt32(out var which)
				       && stick.SetHat(which, move.TryGetProperty("direction", out var way) && HatDto.TryParseDirection(way.GetString() ?? string.Empty, out var direction) ? direction : null);
			}

			return move.TryGetProperty("axis", out var axis) && Enum.TryParse<Axis>(axis.GetString(), ignoreCase: true, out var moved)
			       && move.TryGetProperty("value", out var value) && value.TryGetDouble(out var position) && stick.SetAxis(moved, position);
		}
		catch (Exception exception) when (exception is JsonException or InvalidOperationException)
		{
			return false;
		}
	}

	private async Task FollowAsync()
	{
		using var timer = new PeriodicTimer(_LookEvery);
		try
		{
			do
			{
				ReadNewLines();
			} while (await timer.WaitForNextTickAsync(_Stop.Token).ConfigureAwait(false));
		}
		catch (OperationCanceledException)
		{
		}
	}

	private void ReadNewLines()
	{
		try
		{
			using var file = new FileStream(_Path!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
			if (file.Length < _Read)
			{
				// Somebody has started it anew.
				_Read = 0;
			}

			file.Position = _Read;
			var rest = new byte[file.Length - _Read];
			file.ReadExactly(rest);

			// A line that is still being written is read the next time.
			var end = Array.LastIndexOf(rest, (byte)'\n') + 1;
			_Read += end;
			foreach (var line in System.Text.Encoding.UTF8.GetString(rest, 0, end).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
			{
				if (!Do(line))
				{
					Console.Error.WriteLine($"listen: no move in '{line}'");
				}
			}
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// Not there yet, or somebody writes it at this moment.
		}
	}

	private sealed class Stick : JoystickDevice
	{
		private const int Range = 32767;
		private readonly Lock _Gate = new();
		private readonly Dictionary<Axis, double> _Axes = [];
		private ulong _Low, _High;
		private HatStates _Hats;
		private bool _HasMoved;

		public bool IsSilent { get; set; }
		public override bool StartsSilent => IsSilent;

		public void Open()
		{
			lock (_Gate)
			{
				_HasMoved = false;
			}
		}

		[SetsRequiredMembers]
		public Stick(ConnectedDevice device)
		{
			DeviceId = device.Number;
			Name = device.ProductName;
			InstanceName = device.InstanceName ?? device.ProductName;
			ProductGuid = device.ProductGuid ?? Guid.Empty;
			InstanceGuid = device.InstanceGuid ?? Guid.Empty;
			PhysicalAxes = device.Axes ?? [];
			Capabilities = new((uint)PhysicalAxes.Length, (uint)Math.Clamp(device.ButtonCount ?? 0, 0, 128), (uint)Math.Clamp(device.HatCount ?? 0, 0, HatStates.MaxHats));
			DataAvailable = new ManualResetEvent(false);
		}

		public bool SetAxis(Axis axis, double position)
		{
			lock (_Gate)
			{
				_HasMoved = true;
				_Axes[axis] = Math.Clamp(position, -1.0, 1.0);
				return PhysicalAxes.Contains(axis);
			}
		}

		public bool SetHat(int number, HatDirection? direction)
		{
			if (number < 1 || number > Capabilities.NumPovs)
			{
				return false;
			}

			lock (_Gate)
			{
				_HasMoved = true;
				_Hats = _Hats.With(number, direction);
				return true;
			}
		}

		public bool SetButton(int number, bool isPressed)
		{
			if (number < 1 || number > Capabilities.NumButtons)
			{
				return false;
			}

			lock (_Gate)
			{
				_HasMoved = true;
				ref var bits = ref number <= 64 ? ref _Low : ref _High;
				var bit = 1UL << (number - 1) % 64;
				bits = isPressed ? bits | bit : bits & ~bit;
				return true;
			}
		}

		public override bool TryReadState(out JoystickState state, out string? error)
		{
			lock (_Gate)
			{
				var isSilent = IsSilent && !_HasMoved;
				state = new(At(Axis.X), At(Axis.Y), At(Axis.Z), At(Axis.Rx), At(Axis.Ry), At(Axis.Rz), At(Axis.Slider1), At(Axis.Slider2), isSilent ? 0 : _Low, isSilent ? 0 : _High) { Hats = isSilent ? default : _Hats };
			}

			error = null;
			return true;

			// A slider rests at its low end, everything else in the middle.
			int At(Axis axis) => (int)Math.Round(_Axes.GetValueOrDefault(axis, axis is Axis.Slider1 or Axis.Slider2 ? -1.0 : 0.0) * Range);
		}

		public override double ReadNormalizedAxisValue(in JoystickState state, AxisBinding binding) => ReadAxisDebugSample(in state, binding).NormalizedValue;

		public override AxisDebugSample ReadAxisDebugSample(in JoystickState state, AxisBinding binding)
		{
			var raw = state.GetAxisValue(binding.Axis);
			var position = (double)raw / Range;
			return new(raw, -Range, Range, binding.Mode == AxisMode.Unsigned ? (position + 1) / 2 : position, AxisDecoderKind.NativeSigned);
		}
	}

	private sealed class Mouse : MouseDevice
	{
		private MouseState _State;

		public override WaitHandle DataAvailable { get; } = new ManualResetEvent(false);

		public bool Set(MouseButton button, bool isPressed)
		{
			lock (DataAvailable)
			{
				_State = _State.WithButton(button, isPressed);
				return true;
			}
		}

		public bool Move(MouseAxis axis, long counts)
		{
			lock (DataAvailable)
			{
				_State = axis switch
				{
					MouseAxis.X => _State with { X = _State.X + counts },
					MouseAxis.Y => _State with { Y = _State.Y + counts },
					_ => _State with { Wheel = _State.Wheel + counts },
				};
				return true;
			}
		}

		public override bool TryReadState(out MouseState state, out string? error)
		{
			lock (DataAvailable)
			{
				(state, error) = (_State, null);
				return true;
			}
		}

		public override void Dispose()
		{
		}
	}

	private sealed class Keyboard : KeyboardDevice
	{
		private KeyboardState _State;

		public override WaitHandle DataAvailable { get; } = new ManualResetEvent(false);

		public bool Set(Key key, bool isPressed)
		{
			lock (DataAvailable)
			{
				_State = _State.WithKey(key.Usage, isPressed);
				return true;
			}
		}

		public override bool TryReadState(out KeyboardState state, out string? error)
		{
			lock (DataAvailable)
			{
				(state, error) = (_State, null);
				return true;
			}
		}

		public override void Dispose()
		{
		}
	}
}
