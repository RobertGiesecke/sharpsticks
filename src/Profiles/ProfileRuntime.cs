namespace SharpSticks.Profiles;

/// <summary>A profile that is ready to run in this process.</summary>
public sealed class ProfileRuntime<TInputDevice, TOutputDevice> : IDisposable
	where TInputDevice : JoystickDevice
	where TOutputDevice : OutputDevice
{
	private readonly IOutputRuntimeContext<TInputDevice, TOutputDevice> _Runtime;
	private readonly HeldInputTracker? _HeldInputs;

	internal ProfileRuntime(IOutputRuntimeContext<TInputDevice, TOutputDevice> runtime, HeldInputTracker? heldInputs)
	{
		_Runtime = runtime;
		_HeldInputs = heldInputs;
	}

	/// <summary>Runs until cancelled. Releases every key and mouse button that is still held.</summary>
	public void Run(CancellationToken cancellationToken)
	{
		try
		{
			_Runtime.Run(cancellationToken);
		}
		finally
		{
			_HeldInputs?.ReleaseAll();
		}
	}

	public void Dispose() => _Runtime.Dispose();
}

public static class ProfileRuntime
{
	/// <summary>
	/// Registers the profile's devices, opens them and builds the runtime. The registries are
	/// process-wide, so a process runs one profile.
	/// </summary>
	/// <exception cref="ProfileException">The profile has errors, or a device is not connected.</exception>
	public static ProfileRuntime<TInputDevice, TOutputDevice> Build<TInputDevice, TOutputDevice>(
		LoadedProfile profile)
		where TInputDevice : JoystickDevice, IJoystickDeviceWithFactory<TInputDevice>
		where TOutputDevice : OutputDevice, IOutputDeviceWithFactory<TOutputDevice>
	{
		var deviceIds = DeviceMatching.AssignIds(profile.Devices, DeviceMatching.CurrentPlatform);
		var compiled = ProfileCompiler.Compile(profile, deviceIds);

		foreach (var device in DeviceMatching.Declare(profile.Devices, deviceIds, DeviceMatching.CurrentPlatform))
		{
			DeclaredInputDevices.Register(device.DeviceId, device.Identity.ProductName, device.Identity.ProductGuid,
				device.Identity.InstanceGuid);
		}

		foreach (var output in profile.Document.Outputs?.Values ?? [])
		{
			DeclaredOutputDevices.Register(output.DeviceId, (uint)(output.ButtonCount ?? 0), output.Axes.OrEmpty());
		}

		using var connected = TInputDevice.Factory.EnumerateConnectedInputDevices();
		var connectedIds = connected.Select(static device => device.DeviceId).ToHashSet();
		ProfileProblem[] missing =
		[
			..from alias in compiled.UsedDevices
			where !connectedIds.Contains(deviceIds[alias])
			select new ProfileProblem
			{
				Severity = ProblemSeverity.Error,
				Code = "device.not-connected",
				Path = $"devices.{alias}",
				Message = $"'{profile.Devices[alias].Name ?? alias}' is not connected.",
			},
		];
		if (missing.Length > 0)
		{
			throw new ProfileException([..missing]);
		}

		var outputs = TOutputDevice.Factory;
		var heldInputs = outputs.InputSynthesizer is { } synthesizer ? new HeldInputTracker(synthesizer) : null;
		var runtime = RuntimeBuilder.Build(new RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice>
		{
			Name = compiled.Name,
			OutputDeviceFactory = outputs,
			InputSynthesizer = heldInputs,
			// Linux needs permissions for it, which not every profile should ask for.
			InitializeInputSynthesizer = compiled.SynthesizesInput,
			HostInput = TInputDevice.Factory.HostInput,
			ConnectedDevices = [..connected],
			MainLayer = compiled.MainLayer,
			Layers = compiled.Layers,
			Routes = compiled.Routes,
		});
		return new(runtime, heldInputs);
	}
}
