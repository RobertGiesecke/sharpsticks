using SharpSticks.InputSynthesis.Calls;

namespace SharpSticks.OutputAbstractions;

public abstract class CombinedDeviceFactoryBase<TInput, TOutput> : ICombinedDeviceFactory<TInput, TOutput>
	where TInput : JoystickDevice
	where TOutput : OutputDevice
{
	private readonly IJoystickDeviceFactory<TInput> _JoystickDeviceFactory;
	private readonly IOutputDeviceFactory<TOutput> _OutputDeviceFactory;

	protected CombinedDeviceFactoryBase(
		IJoystickDeviceFactory<TInput> joystickDeviceFactory,
		IOutputDeviceFactory<TOutput> outputDeviceFactory)
	{
		_JoystickDeviceFactory =
			joystickDeviceFactory ?? throw new ArgumentNullException(nameof(joystickDeviceFactory));
		_OutputDeviceFactory = outputDeviceFactory ?? throw new ArgumentNullException(nameof(outputDeviceFactory));
	}

	public IInputSynthesizer? InputSynthesizer => _OutputDeviceFactory.InputSynthesizer;

	public IMacroHost? CreateMacroHost() => _OutputDeviceFactory.CreateMacroHost();

	public PooledList<TInput> EnumerateConnectedInputDevices() =>
		_JoystickDeviceFactory.EnumerateConnectedInputDevices();

	public PooledList<TOutput> EnumerateConnectedOutputDevices(
		IReadOnlyCollection<OutputDeviceRequest> requests,
		IReadOnlyList<JoystickDevice> availableInputs) =>
		_OutputDeviceFactory.EnumerateConnectedOutputDevices(requests, availableInputs);

	public ImmutableArray<AvailableInputDevice> EnumerateAvailableInputs() =>
		_JoystickDeviceFactory.EnumerateAvailableInputs();

	public IDeviceWatcher? WatchDevices() => _JoystickDeviceFactory.WatchDevices();

	public ImmutableArray<string> FindParts(string path, Guid interfaceClass) => _JoystickDeviceFactory.FindParts(path, interfaceClass);

	public IHostInputFactory? HostInput => _JoystickDeviceFactory.HostInput;

	public ImmutableArray<AvailableOutputDevice> EnumerateAvailableOutputs() =>
		_OutputDeviceFactory.EnumerateAvailableOutputs();

	public AvailableOutputDevice DescribeDeclaredOutput(uint deviceId, ImmutableArray<Axis> axes, uint buttonCount) =>
		_OutputDeviceFactory.DescribeDeclaredOutput(deviceId, axes, buttonCount);
}