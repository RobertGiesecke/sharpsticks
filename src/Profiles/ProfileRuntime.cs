namespace SharpSticks.Profiles;

/// <summary>A profile that is ready to run in this process.</summary>
public sealed class ProfileRuntime<TInputDevice, TOutputDevice> : IDisposable
	where TInputDevice : JoystickDevice
	where TOutputDevice : OutputDevice
{
	private readonly IOutputRuntimeContext<TInputDevice, TOutputDevice> _Runtime;
	private readonly HeldInputTracker? _HeldInputs;
	private readonly ImmutableArray<RouteOrigin> _Origins;
	private readonly ImmutableDictionary<int, string> _Aliases;

	/// <summary>Empty once a reporter owns them.</summary>
	private ImmutableArray<JoystickDevice> _UnusedDevices;

	/// <param name="runtime">What runs.</param>
	/// <param name="heldInputs">What it holds down.</param>
	/// <param name="origins">Which profile routes the runtime's routes come from.</param>
	/// <param name="aliases">The profile's devices by device id.</param>
	/// <param name="unusedDevices">Connected devices of the profile that no route reads. Only live values show them.</param>
	internal ProfileRuntime(IOutputRuntimeContext<TInputDevice, TOutputDevice> runtime, HeldInputTracker? heldInputs,
		ImmutableArray<RouteOrigin> origins, ImmutableDictionary<int, string>? aliases = null,
		ImmutableArray<JoystickDevice> unusedDevices = default)
	{
		_Runtime = runtime;
		_HeldInputs = heldInputs;
		_Origins = origins;
		_Aliases = aliases ?? ImmutableDictionary<int, string>.Empty;
		_UnusedDevices = unusedDevices.OrEmpty();
	}

	/// <summary>The computed sources of the profile. Only live values need them.</summary>
	internal ImmutableArray<ComputedOrigin> ComputedSources { get; init; } = [];

	/// <summary>
	/// Makes the profile's live values available. Call it once and before <see cref="Run"/>. Nothing is
	/// recorded until <see cref="TelemetryReporter.Watch"/>.
	/// </summary>
	public TelemetryReporter ReportTo(TelemetrySink sink)
	{
		var unusedDevices = _UnusedDevices;
		_UnusedDevices = [];
		return new((ITraceableRuntime)_Runtime, _Origins, sink)
		{
			IsWatch = typeof(TOutputDevice) == typeof(WatchOutputDevice),
			Aliases = _Aliases,
			UnusedDevices = unusedDevices,
			ComputedSources = ComputedSources,
		};
	}

	/// <summary>
	/// Starts in the mode that an earlier state of the profile was in, if there still is one with this id. Call it
	/// before <see cref="ReportTo"/>, after the other one has ended and before it is disposed.
	/// </summary>
	public void ContinueFrom(ProfileRuntime<TInputDevice, TOutputDevice> previous) =>
		((ITraceableRuntime)_Runtime).ContinueFrom((ITraceableRuntime)previous._Runtime);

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

	public void Dispose()
	{
		_Runtime.Dispose();
		foreach (var device in _UnusedDevices)
		{
			device.Dispose();
		}
	}
}

public static class ProfileRuntime
{
	/// <summary>
	/// Registers the profile's devices, opens them and builds the runtime. The registries are
	/// process-wide, so a process runs one profile.
	/// </summary>
	/// <param name="profile">The profile and its devices.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <exception cref="ProfileException">The profile has errors, or a device is not connected.</exception>
	public static ProfileRuntime<TInputDevice, TOutputDevice> Build<TInputDevice, TOutputDevice>(
		LoadedProfile profile, CustomKinds? customTypes = null)
		where TInputDevice : JoystickDevice, IJoystickDeviceWithFactory<TInputDevice>
		where TOutputDevice : OutputDevice, IOutputDeviceWithFactory<TOutputDevice>
	{
		Declare(profile);
		return Build(profile, TInputDevice.Factory, TOutputDevice.Factory, customTypes);
	}

	/// <summary>
	/// Like <see cref="Build{TInputDevice,TOutputDevice}(LoadedProfile,CustomKinds)"/>, but only to look
	/// at it: the inputs are read and everything is worked out, and nothing reaches an output device, the mouse
	/// or the keyboard.
	/// </summary>
	/// <inheritdoc cref="Build{TInputDevice,TOutputDevice}(LoadedProfile,CustomKinds)" path="/*[not(self::summary)]"/>
	public static ProfileRuntime<TInputDevice, WatchOutputDevice> Watch<TInputDevice>(LoadedProfile profile,
		CustomKinds? customTypes = null)
		where TInputDevice : JoystickDevice, IJoystickDeviceWithFactory<TInputDevice>
	{
		Declare(profile);
		return Build(profile, TInputDevice.Factory, WatchOutputDeviceFactory.Instance, customTypes);
	}

	private static void Declare(LoadedProfile profile)
	{
		var deviceIds = DeviceMatching.AssignIds(profile.Devices, DeviceMatching.CurrentPlatform);
		foreach (var device in DeviceMatching.Declare(profile.Devices, deviceIds, DeviceMatching.CurrentPlatform))
		{
			DeclaredInputDevices.Register(device.DeviceId, device.Identity.ProductName, device.Identity.ProductGuid,
				device.Identity.InstanceGuid);
		}

		foreach (var output in profile.Document.Outputs?.Values ?? [])
		{
			DeclaredOutputDevices.Register(output.DeviceId, (uint)(output.ButtonCount ?? 0), output.Axes.OrEmpty());
		}
	}

	/// <summary>Without the process-wide registries, so that tests can build more than one.</summary>
	internal static ProfileRuntime<TInputDevice, TOutputDevice> Build<TInputDevice, TOutputDevice>(
		LoadedProfile profile, IJoystickDeviceFactory<TInputDevice> inputs, IOutputDeviceFactory<TOutputDevice> outputs,
		CustomKinds? customTypes = null)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		var deviceIds = DeviceMatching.AssignIds(profile.Devices, DeviceMatching.CurrentPlatform);
		var compiled = ProfileCompiler.Compile(profile, deviceIds, customTypes);

		using var connected = inputs.EnumerateConnectedInputDevices();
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

		// Kept away from the runtime, which would close them. Its loop shouldn't wake up for them either.
		var usedIds = compiled.UsedDevices.Select(alias => deviceIds[alias]).ToHashSet();
		var isWatch = typeof(TOutputDevice) == typeof(WatchOutputDevice);
		var unusedStates = compiled.UnusedStates;
		if (isWatch)
		{
			// All it does is show values, so it reads everything that is there.
			unusedStates = [..unusedStates.Where(state => DevicesOf(state).IsSubsetOf(connectedIds))];
			usedIds.UnionWith(unusedStates.SelectMany(DevicesOf));
		}

		var aliases = deviceIds.ToImmutableDictionary(static device => device.Value, static device => device.Key);
		ImmutableArray<JoystickDevice> unused =
			[..connected.Where(device => aliases.ContainsKey(device.DeviceId) && !usedIds.Contains(device.DeviceId))];

		var heldInputs = outputs.InputSynthesizer is { } synthesizer ? new HeldInputTracker(synthesizer) : null;
		var runtime = RuntimeBuilder.Build(new RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice>
		{
			Name = compiled.Name,
			OutputDeviceFactory = outputs,
			InputSynthesizer = heldInputs,
			// Linux needs permissions for it, which not every profile should ask for.
			InitializeInputSynthesizer = compiled.SynthesizesInput,
			HostInput = inputs.HostInput,
			ConnectedDevices = [..connected.Where(device => !unused.Contains(device))],
			MainLayer = compiled.MainLayer,
			Layers = compiled.Layers,
			Routes = compiled.Routes,
			// They are among the problems of the profile already, with the names that it has for everything.
			PossibleCircles = PossibleCircles.Ignore,
			UnusedStates = unusedStates,
			ReadsUnusedStates = isWatch,
		});
		return new(runtime, heldInputs, compiled.Origins, aliases, unused) { ComputedSources = compiled.ComputedSources };

		static HashSet<int> DevicesOf(IButtonSource source)
		{
			var devices = new HashSet<int>();
			source.FillDevices(devices);
			return devices;
		}
	}
}
