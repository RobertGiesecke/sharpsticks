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
	private readonly PooledDictionary<Axis, double> _Axes;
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
		_Axes = new(declaredAxes?.Count ?? 0);
		_Buttons = new(buttonCount ?? 0);
	}

	/// <summary>How often a button was written, whether or not its state was another one.</summary>
	public int ButtonWrites { get; private set; }

	/// <summary>How often a button went down or up.</summary>
	public int ButtonChanges { get; private set; }

	/// <summary>When set, taking the device back fails with this text, as if another program had it.</summary>
	public string? FailReclaimWith { get; set; }

	protected override void OnReclaim()
	{
		if (FailReclaimWith is { } error)
		{
			throw new InvalidOperationException(error);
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

		_Axes[axis] = AxisArithmetic.Output(normalizedValue);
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

		ButtonWrites++;
		if (GetButtonState(buttonNumber) != pressed)
		{
			ButtonChanges++;
		}

		_Buttons[buttonNumber] = pressed;
	}

	public double GetAxisValue(Axis axis) => _Axes.GetValueOrDefault(axis, 0.0);

	public bool GetButtonState(int buttonNumber) => _Buttons.GetValueOrDefault(buttonNumber, false);

	protected override void OnDispose()
	{
		_Axes.Dispose();
		_Buttons.Dispose();
	}
}