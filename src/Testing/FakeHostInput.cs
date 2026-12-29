using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.InputSynthesis.Mouse;

namespace SharpSticks.Testing;

/// <summary>
/// In-memory system mouse, keyboard and process table. <see cref="FakeDeviceManager.BuildRuntime"/>
/// wires it in by default; tests move the mouse, press keys and start or focus processes, then
/// call <c>ProcessFrame</c>. The runtime "opening" a device only counts; the manager owns them.
/// </summary>
public sealed class FakeHostInput : IHostInputFactory, IDisposable
{
	private readonly Dictionary<string, (bool Running, bool Focused)> _Processes =
		new(StringComparer.OrdinalIgnoreCase);

	private readonly List<FakeProcessCondition> _Conditions = [];

	public FakeMouse Mouse { get; } = new();
	public FakeKeyboard Keyboard { get; } = new();

	/// <summary>False makes every <c>Open*</c> return null, as on a platform without host input.</summary>
	public bool Supported { get; set; } = true;

	/// <summary>False for a system that doesn't say which window is in front: a focused condition then holds while its program runs.</summary>
	public bool KnowsWindowInFront { get; set; } = true;

	public int MouseOpenCount { get; private set; }
	public int KeyboardOpenCount { get; private set; }
	public int ConditionOpenCount { get; private set; }

	public MouseDevice? OpenMouse()
	{
		if (!Supported)
		{
			return null;
		}

		MouseOpenCount++;
		return Mouse;
	}

	public KeyboardDevice? OpenKeyboard()
	{
		if (!Supported)
		{
			return null;
		}

		KeyboardOpenCount++;
		return Keyboard;
	}

	public IRuntimeCondition? OpenProcessCondition(ProcessCondition condition) => Open(condition, null);

	public IRuntimeCondition? OpenProcessCondition(ProcessCondition condition, EventWaitHandle changed) => Open(condition, changed);

	private IRuntimeCondition? Open(ProcessCondition condition, EventWaitHandle? changed)
	{
		if (!Supported)
		{
			return null;
		}

		ConditionOpenCount++;
		var fake = new FakeProcessCondition(this, condition, changed);
		_Conditions.Add(fake);
		return fake;
	}

	/// <summary>
	/// Sets a process's state; <paramref name="focused"/> implies running. Only one process is
	/// focused at a time, so focusing one unfocuses the rest.
	/// </summary>
	public void SetProcess(string executableName, bool running, bool focused = false)
	{
		running |= focused;
		if (focused)
		{
			foreach (var name in _Processes.Keys.ToArray())
			{
				_Processes[name] = _Processes[name] with { Focused = false };
			}
		}

		_Processes[TrimExe(executableName)] = (running, focused);
		foreach (var condition in _Conditions)
		{
			condition.Refresh();
		}
	}

	private bool Evaluate(ProcessCondition condition)
	{
		foreach (var (name, state) in _Processes)
		{
			if (condition.Matches(name) &&
			    (condition.Kind == ProcessConditionKind.Running || !KnowsWindowInFront ? state.Running : state.Focused))
			{
				return true;
			}
		}

		return false;
	}

	private static string TrimExe(string name) =>
		name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

	public void Dispose()
	{
		Mouse.Release();
		Keyboard.Release();
		foreach (var condition in _Conditions)
		{
			condition.Release();
		}
	}

	private sealed class FakeProcessCondition : IRuntimeCondition
	{
		private readonly FakeHostInput _Owner;
		private readonly ProcessCondition _Condition;
		private readonly EventWaitHandle _Changed;
		private readonly bool _IsShared;

		public FakeProcessCondition(FakeHostInput owner, ProcessCondition condition, EventWaitHandle? shared)
		{
			_Owner = owner;
			_Condition = condition;
			_IsShared = shared is not null;
			_Changed = shared ?? new AutoResetEvent(false);
			IsActive = owner.Evaluate(condition);
		}

		public bool IsActive { get; private set; }

		public WaitHandle Changed => _Changed;

		public void Refresh()
		{
			var active = _Owner.Evaluate(_Condition);
			if (active != IsActive)
			{
				IsActive = active;
				_Changed.Set();
			}
		}

		public void Dispose()
		{
			// The runtime's event is gone after this. One of its own stays usable, like the other fakes.
			if (_IsShared)
			{
				_Owner._Conditions.Remove(this);
			}
		}

		public void Release()
		{
			if (!_IsShared)
			{
				_Changed.Dispose();
			}
		}
	}
}

/// <summary>Fake system mouse: <see cref="Move"/>, <see cref="Scroll"/>, <see cref="Press"/>.</summary>
public sealed class FakeMouse : MouseDevice
{
	private readonly AutoResetEvent _DataAvailable = new(false);
	private MouseState _State;

	public override WaitHandle DataAvailable => _DataAvailable;

	/// <summary>When set, the next reads fail with this error (the runtime holds the last state).</summary>
	public string? FailWith { get; set; }

	public void Move(long dx, long dy)
	{
		_State = _State with { X = _State.X + dx, Y = _State.Y + dy };
		_DataAvailable.Set();
	}

	public void Scroll(long delta)
	{
		_State = _State with { Wheel = _State.Wheel + delta };
		_DataAvailable.Set();
	}

	public void Press(MouseButton button) => SetButton(button, true);

	public void Release(MouseButton button) => SetButton(button, false);

	public void SetButton(MouseButton button, bool pressed)
	{
		_State = _State.WithButton(button, pressed);
		_DataAvailable.Set();
	}

	public override bool TryReadState(out MouseState state, out string? error)
	{
		state = _State;
		error = FailWith;
		return FailWith is null;
	}

	/// <summary>The runtime's dispose; the manager owns the fake, so it stays usable.</summary>
	public override void Dispose()
	{
	}

	internal void Release() => _DataAvailable.Dispose();
}

/// <summary>Fake system keyboard: <see cref="Press"/> / <see cref="Release(Key)"/>.</summary>
public sealed class FakeKeyboard : KeyboardDevice
{
	private readonly AutoResetEvent _DataAvailable = new(false);
	private KeyboardState _State;

	public override WaitHandle DataAvailable => _DataAvailable;

	public string? FailWith { get; set; }

	public void Press(Key key) => SetKey(key, true);

	public void Release(Key key) => SetKey(key, false);

	public void SetKey(Key key, bool down)
	{
		if (key.UsagePage != Key.KeyboardUsagePage)
		{
			throw new ArgumentException($"{key} is not on the HID keyboard page.", nameof(key));
		}

		_State = _State.WithKey(key.Usage, down);
		_DataAvailable.Set();
	}

	public override bool TryReadState(out KeyboardState state, out string? error)
	{
		state = _State;
		error = FailWith;
		return FailWith is null;
	}

	public override void Dispose()
	{
	}

	internal void Release() => _DataAvailable.Dispose();
}