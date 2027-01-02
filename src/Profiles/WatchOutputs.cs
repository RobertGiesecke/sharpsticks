using Collections.Pooled;

namespace SharpSticks.Profiles;

/// <summary>
/// Stands in for an output device while a profile is only watched: takes every value and does nothing
/// with it. No driver is loaded and no device is opened for it.
/// </summary>
public sealed class WatchOutputDevice : OutputDevice
{
	internal WatchOutputDevice(uint deviceId) : base(deviceId)
	{
	}

	public override void SetAxisValue(Axis axis, double normalizedValue)
	{
	}

	public override void SetButtonState(int buttonNumber, bool pressed)
	{
	}

	public override void SetHatState(int hatNumber, HatDirection? direction)
	{
	}

	protected override void OnDispose()
	{
	}
}

internal sealed class WatchOutputDeviceFactory : IOutputDeviceFactory<WatchOutputDevice>
{
	public static readonly WatchOutputDeviceFactory Instance = new();

	/// <summary>Not null: the runtime refuses routes to the mouse and the keyboard without one.</summary>
	public IInputSynthesizer InputSynthesizer { get; } = new WatchInputSynthesizer();

	public PooledList<WatchOutputDevice> EnumerateConnectedOutputDevices(
		IReadOnlyCollection<OutputDeviceRequest> requests,
		IReadOnlyList<JoystickDevice> availableInputs)
	{
		var devices = new PooledList<WatchOutputDevice>(requests.Count);
		foreach (var request in requests)
		{
			devices.Add(new(request.DeviceId));
		}

		return devices;
	}

	/// <summary>The keyboard and mouse that nobody hears.</summary>
	private sealed class WatchInputSynthesizer : IInputSynthesizer
	{
		public void KeyDown(Key key)
		{
		}

		public void KeyUp(Key key)
		{
		}

		public void MouseButtonDown(OutputMouseButton button)
		{
		}

		public void MouseButtonUp(OutputMouseButton button)
		{
		}

		public void MoveMouseRelative(int dx, int dy)
		{
		}

		public void MoveMouseAbsolute(double x, double y)
		{
		}

		public void Scroll(int vertical, int horizontal, MouseScrollUnit unit = MouseScrollUnit.Notch)
		{
		}

		public void Flush()
		{
		}
	}
}
