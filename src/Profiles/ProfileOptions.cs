namespace SharpSticks.Profiles;

/// <summary>What a profile itself says about how it runs. The devices, and whatever else a PC has, are up to whoever builds it.</summary>
internal static class ProfileOptions
{
	/// <param name="compiled">The profile.</param>
	/// <param name="connected">The devices that are there.</param>
	/// <remarks>
	/// It doesn't start what runs beside the profile (<see cref="CompiledProfile.Companions"/>), and it keeps no mode for the next start
	/// (<see cref="CompiledProfile.StartsInLastLayer"/>).
	/// </remarks>
	public static RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice> Of<TInputDevice, TOutputDevice>(CompiledProfile compiled, ImmutableArray<TInputDevice> connected)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		var options = new RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice>
		{
			Name = compiled.Name,
			ConnectedDevices = connected,
			// Linux needs permissions for it, which not every profile should ask for.
			InitializeInputSynthesizer = compiled.SynthesizesInput,
			MainLayer = compiled.MainLayer,
			Layers = compiled.Layers,
			Routes = compiled.Routes,
			Outputs = compiled.Outputs,
			// They are among the problems of the profile already, with the names that it has for everything.
			PossibleCircles = PossibleCircles.Ignore,
			UnusedStates = compiled.UnusedStates,
			WhilePaused = compiled.WhilePaused,
			SmoothedOutputs = compiled.SmoothedOutputs,
			AtStart = compiled.AtStart,
			StartLayer = compiled.StartLayer,
			PauseWhilePressed = compiled.PausedWhile,
		};

		// The levels of a profile without any are only made if they can change while it runs.
		return compiled.Defaults.IsEmpty && compiled.DefaultsOfThisPc is null ? options : WithDefaults(options, compiled);
	}

	/// <summary>With the settings that are set once, also if there are none yet.</summary>
	public static RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice> WithDefaults<TInputDevice, TOutputDevice>(RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice> options, CompiledProfile compiled)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice => options with { Defaults = compiled.Defaults, DefaultsOfThisPc = compiled.DefaultsOfThisPc };
}
