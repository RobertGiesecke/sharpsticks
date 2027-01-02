namespace SharpSticks.Profiles;

/// <summary>
/// The output devices of a process, open for as long as it lives, and the keys and mouse buttons that are down. Every state
/// of a profile is built on the same one, so that the next state can take over without anything being let go.
/// </summary>
public sealed class ProfileOutputs<TOutputDevice> : IDisposable
	where TOutputDevice : OutputDevice
{
	/// <param name="factory">Opens the devices.</param>
	public ProfileOutputs(IOutputDeviceFactory<TOutputDevice> factory)
	{
		Devices = new(factory);
		// Through the gate, so that a profile that runs only for its editor sends nothing.
		HeldInputs = factory.InputSynthesizer is { } synthesizer ? new(new HeldBackInput(synthesizer)) : null;
	}

	internal KeptOutputDevices<TOutputDevice> Devices { get; }
	internal HeldInputSynthesizer? HeldInputs { get; }

	/// <summary>What runs beside the profile, in any of its states. Null until one of them has a companion.</summary>
	internal RunningCompanions? Companions { get; set; }

	/// <summary>
	/// Releases every key and mouse button that is still held, and closes the devices. Buttons on them are released before, but not on
	/// those that another process has taken over. Axes stay: a throttle would drop if they didn't.
	/// </summary>
	public void Dispose()
	{
		HeldInputs?.ReleaseAll();
		foreach (var device in Devices.Devices)
		{
			device.ReleaseButtons();
		}

		Devices.Dispose();
		// The input devices are closed before this is disposed.
		Companions?.Dispose();
	}
}

/// <summary>What a build of a profile can be asked for beyond the profile itself.</summary>
public sealed record ProfileBuildSettings
{
	/// <summary>Curves can get new numbers while the profile runs, see <see cref="RuntimeBuilder.BuildOptions{TInputDevice,TOutputDevice}.EnableLiveTuning"/>.</summary>
	public bool EnableLiveTuning { get; init; }

	/// <summary>The output devices were given up by another process just now and are opened as they are.</summary>
	public bool KeepOutputValues { get; init; }
}
