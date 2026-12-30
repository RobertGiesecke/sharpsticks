using Collections.Pooled;

namespace SharpSticks.Testing;

/// <summary>
/// In-memory <see cref="OutputDevice"/> for deterministic tests. Stores the
/// latest value per axis / button; inspect via <see cref="GetAxisValue"/> and
/// <see cref="GetButtonState"/>.
/// </summary>
/// <remarks>
/// When declared axes / button count are supplied (typically via
/// <see cref="FakeDeviceManager.AddOutputDevice"/>), writes to undeclared
/// axes or buttons beyond the count throw — mirroring the strictness of
/// <c>VJoyDevice</c> so tests catch routing typos. When declared axes is
/// <c>null</c>, the device is permissive (any axis/button accepted).
/// </remarks>
public sealed class FakeOutputDevice : OutputDevice, IFakeDevice
{
	private readonly double[] _Axes = new double[Enum.GetValues<Axis>().Length];

	// Any number is allowed without a count. Also the lock, because a test looks at it while a loop writes on another thread.
	private readonly PooledDictionary<int, bool> _Buttons;
	private readonly ImmutableHashSet<Axis>? _DeclaredAxes;
	private readonly int? _ButtonCount;

	public FakeOutputDevice(
		uint deviceId,
		ImmutableHashSet<Axis>? declaredAxes = null,
		int? buttonCount = null)
		: base(deviceId)
	{
		_DeclaredAxes = declaredAxes;
		_ButtonCount = buttonCount;
		_Buttons = new(buttonCount ?? 0);
	}

	/// <summary>How often a button was written, whether or not its state was another one.</summary>
	public int ButtonWrites { get; private set; }

	/// <summary>How often a button went down or up.</summary>
	public int ButtonChanges { get; private set; }

	/// <summary>When set, taking the device back fails with this text, as if another program had it.</summary>
	public string? FailReclaimWith { get; set; }

	private double[] _AxesBefore = [];
	private KeyValuePair<int, bool>[] _ButtonsBefore = [];

	/// <summary>What was written since the device was taken back.</summary>
	private readonly HashSet<Axis> _WrittenAxes = [];

	private readonly HashSet<int> _WrittenButtons = [];

	protected override void OnRelease()
	{
		lock (_Buttons)
		{
			(_AxesBefore, _ButtonsBefore) = ([.._Axes], [.._Buttons]);
		}
	}

	public override void RestoreValues()
	{
		ThrowIfDisposed();
		ThrowIfReleased();
		for (var axis = 0; axis < _AxesBefore.Length; axis++)
		{
			if (_WrittenAxes.Add((Axis)axis))
			{
				_Axes[axis] = _AxesBefore[axis];
			}
		}

		lock (_Buttons)
		{
			foreach (var (button, isPressed) in _ButtonsBefore)
			{
				if (_WrittenButtons.Add(button))
				{
					_Buttons[button] = isPressed;
				}
			}
		}
	}

	public override void ReleaseButtons()
	{
		if (Disposed || IsReleased)
		{
			return;
		}

		lock (_Buttons)
		{
			foreach (var button in _Buttons.Where(static button => button.Value).Select(static button => button.Key).ToArray())
			{
				_Buttons[button] = false;
				ButtonChanges++;
			}
		}
	}

	/// <summary>Another program writes to the device while it is given up.</summary>
	public void WriteAsAnother(Axis axis, double normalizedValue)
	{
		if (!IsReleased)
		{
			throw new InvalidOperationException($"Fake output device {DeviceId} was not given up.");
		}

		_Axes[(int)axis] = normalizedValue;
	}

	protected override void OnReclaim()
	{
		if (FailReclaimWith is { } error)
		{
			throw new InvalidOperationException(error);
		}

		_WrittenAxes.Clear();
		lock (_Buttons)
		{
			_WrittenButtons.Clear();
		}
	}

	private void ThrowIfReleased()
	{
		if (IsReleased)
		{
			throw new InvalidOperationException($"Fake output device {DeviceId} was given up and not taken back.");
		}
	}

	public override void SetAxisValue(Axis axis, double normalizedValue)
	{
		ThrowIfDisposed();
		ThrowIfFrozen();
		ThrowIfReleased();

		if (_DeclaredAxes is { } declared && !declared.Contains(axis))
		{
			throw new InvalidOperationException(
				$"Axis '{axis}' was not declared on fake output device {DeviceId}.");
		}

		_Axes[(int)axis] = AxisArithmetic.Output(normalizedValue);
		if (_AxesBefore.Length > 0)
		{
			_WrittenAxes.Add(axis);
		}
	}

	public override void SetButtonState(int buttonNumber, bool pressed)
	{
		ThrowIfDisposed();
		ThrowIfFrozen();
		ThrowIfReleased();

		if (_ButtonCount is { } count && buttonNumber > count)
		{
			throw new InvalidOperationException(
				$"Button {buttonNumber} exceeds declared count {count} on fake output device {DeviceId}.");
		}

		lock (_Buttons)
		{
			ButtonWrites++;
			if (_Buttons.GetValueOrDefault(buttonNumber, false) != pressed)
			{
				ButtonChanges++;
			}

			_Buttons[buttonNumber] = pressed;
			if (_AxesBefore.Length > 0)
			{
				_WrittenButtons.Add(buttonNumber);
			}
		}
	}

	public double GetAxisValue(Axis axis) => _Axes[(int)axis];

	public bool GetButtonState(int buttonNumber)
	{
		lock (_Buttons)
		{
			return _Buttons.GetValueOrDefault(buttonNumber, false);
		}
	}

	protected override void OnDispose()
	{
		lock (_Buttons)
		{
			_Buttons.Dispose();
		}
	}
}