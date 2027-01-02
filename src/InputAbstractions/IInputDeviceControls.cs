namespace SharpSticks.InputAbstractions;

/// <summary>
/// A joystick that says what it has, also while it isn't connected: a connected device, and each device class that is generated for a script.
/// </summary>
public interface IInputDeviceControls : IJoystickDevice
{
	/// <summary>The axes it has.</summary>
	ImmutableArray<Axis> AxesOfDevice { get; }

	/// <summary>How many buttons it has.</summary>
	int ButtonCount { get; }

	/// <summary>How many hats it has.</summary>
	int HatCount { get; }
}
