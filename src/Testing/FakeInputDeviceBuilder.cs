namespace SharpSticks.Testing;

/// <summary>
/// Fluent builder for a <see cref="FakeJoystickDevice"/>. Returned by
/// <see cref="FakeDeviceManager.AddInputDevice"/>; configure axes/buttons and
/// call <see cref="Build"/> (or rely on the implicit conversion) to materialize
/// the device. The built device is registered with the manager for disposal.
/// </summary>
public sealed class FakeInputDeviceBuilder
{
	private readonly FakeDeviceManager _Manager;
	private readonly int _DeviceId;
	private readonly string _Name;
	private readonly List<Axis> _Axes = [];
	private readonly Dictionary<Axis, double> _RestValues = [];
	private int _ButtonCount;
	private int _HatCount;
	private string? _InstanceName;
	private Guid? _InstanceGuid;
	private Guid? _ProductGuid;
	private FakeJoystickDevice? _Built;
	private bool _ReadsTravel;

	internal FakeInputDeviceBuilder(FakeDeviceManager manager, int deviceId, string name)
	{
		_Manager = manager;
		_DeviceId = deviceId;
		_Name = name;
	}

	public FakeInputDeviceBuilder AddAxis(Axis axis, double restAt = 0.0)
	{
		ThrowIfBuilt();
		if (_Axes.Contains(axis))
		{
			throw new InvalidOperationException($"Axis '{axis}' is already declared on this device.");
		}

		_Axes.Add(axis);
		_RestValues[axis] = restAt;
		return this;
	}

	public FakeInputDeviceBuilder AddButtons(int count)
	{
		ThrowIfBuilt();
		if (count < 0)
		{
			throw new ArgumentOutOfRangeException(nameof(count));
		}

		_ButtonCount = count;
		return this;
	}

	public FakeInputDeviceBuilder AddHats(int count)
	{
		ThrowIfBuilt();
		if (count < 0 || count > HatStates.MaxHats)
		{
			throw new ArgumentOutOfRangeException(nameof(count));
		}

		_HatCount = count;
		return this;
	}

	public FakeInputDeviceBuilder WithInstanceName(string instanceName)
	{
		ThrowIfBuilt();
		_InstanceName = instanceName;
		return this;
	}

	public FakeInputDeviceBuilder WithInstanceGuid(Guid instanceGuid)
	{
		ThrowIfBuilt();
		_InstanceGuid = instanceGuid;
		return this;
	}

	/// <summary>
	/// Sets the HID product identity. Use e.g.
	/// <see cref="VirtualOutputProducts.VJoyProductGuid"/> to simulate the
	/// input-side mirror of a virtual output device.
	/// </summary>
	public FakeInputDeviceBuilder WithProductGuid(Guid productGuid)
	{
		ThrowIfBuilt();
		_ProductGuid = productGuid;
		return this;
	}

	/// <summary>Makes it read like a real device, see <see cref="FakeJoystickDevice.ReadsTravel"/>.</summary>
	public FakeInputDeviceBuilder ReadingTravel()
	{
		ThrowIfBuilt();
		_ReadsTravel = true;
		return this;
	}

	public FakeJoystickDevice Build()
	{
		if (_Built is not null)
		{
			return _Built;
		}

		var device = new FakeJoystickDevice(
			_DeviceId,
			_Name,
			[.._Axes],
			Math.Max(_ButtonCount, 1),
			_InstanceName,
			_InstanceGuid,
			_ProductGuid,
			_HatCount) { ReadsTravel = _ReadsTravel };

		foreach (var (axis, rest) in _RestValues)
		{
			if (rest != 0.0)
			{
				device.SetAxisValue(axis, rest);
			}
		}

		_Built = device;
		_Manager.RegisterInput(device);
		return device;
	}

	public static implicit operator FakeJoystickDevice(FakeInputDeviceBuilder builder) =>
		builder.Build();

	private void ThrowIfBuilt()
	{
		if (_Built is not null)
		{
			throw new InvalidOperationException("Device has already been built; configuration is frozen.");
		}
	}
}
