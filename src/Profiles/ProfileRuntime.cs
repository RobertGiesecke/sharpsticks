using System.Globalization;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>A device of a running profile is lost, back, or can't be told from another one.</summary>
public sealed record ProfileDeviceEvent
{
	public required DeviceEventKind Kind { get; init; }

	/// <summary>The devices of the profile that it is about. More than one only for <see cref="DeviceEventKind.NeedsChoice"/>.</summary>
	public required ImmutableArray<string> Aliases { get; init; }

	/// <summary>What the user calls them, in the same order, to say something to a person. See <see cref="ProfileRuntime{TInputDevice,TOutputDevice}.NameOf"/>.</summary>
	public ImmutableArray<string> Names { get; init; } = [];

	/// <summary>Only for <see cref="DeviceEventKind.Reconnected"/>.</summary>
	public DeviceRebind? Match { get; init; }

	/// <summary>Only for <see cref="DeviceEventKind.NeedsChoice"/>: the connected devices that could be meant.</summary>
	public ImmutableArray<InputDeviceIdentity> Candidates { get; init; } = [];
}

/// <summary>A profile that is ready to run in this process.</summary>
public sealed partial class ProfileRuntime<TInputDevice, TOutputDevice> : IDisposable
	where TInputDevice : JoystickDevice
	where TOutputDevice : OutputDevice
{
	private readonly IOutputRuntimeContext<TInputDevice, TOutputDevice> _Runtime;
	private readonly HeldInputSynthesizer? _HeldInputs;
	private readonly ImmutableArray<RouteOrigin> _Origins;
	private readonly ImmutableDictionary<int, string> _Aliases;
	private DeviceSupervisor<TInputDevice, TOutputDevice>? _Supervisor;

	/// <summary>Empty once a reporter owns them.</summary>
	private readonly UnusedDevices? _Unused;

	/// <summary>The reporter has <see cref="_Unused"/> now, and closes them.</summary>
	private bool _IsUnusedTaken;

	/// <summary>The input devices of a runtime that doesn't close them itself, see <see cref="ProfileOutputs{TOutputDevice}"/>.</summary>
	internal ImmutableArray<JoystickDevice> OwnedInputs { get; init; } = [];

	/// <summary>The outputs outlive this state of the profile.</summary>
	internal bool KeepsOutputs { get; init; }

	/// <summary>Makes a curve of the profile with other numbers. Null if the profile wasn't built for live tuning.</summary>
	internal Func<string, ModifierDto, IAxisModifier>? CompileTuned { get; init; }

	/// <summary>The profile as it was built. Only with <see cref="CompileTuned"/>.</summary>
	internal ProfileDocument? Document { get; init; }

	/// <summary>What it was built from. Only for a profile that is replaced by its next state while it runs.</summary>
	internal LoadedProfile? Source { get; init; }

	/// <summary>
	/// Whether this state of a profile does just what <paramref name="other"/> does, because only names have changed. Then the
	/// other one can go on: nothing that is held or waits in it is lost. Can be called while it runs.
	/// </summary>
	public bool RunsLike(ProfileRuntime<TInputDevice, TOutputDevice> other)
	{
		if (Source is not { } mine || other.Source is not { } its || IsTunable != other.IsTunable)
		{
			return false;
		}

		lock (other._Tuned)
		{
			if (other._Tuned.Count > 0 || other._TunedSettings is not null)
			{
				return false;
			}
		}

		// Connections are in no profile, so with another passphrase it looks the same.
		return NamelessProfile.Of(mine) == NamelessProfile.Of(its) && Connections.Count == other.Connections.Count
			&& Connections.All(connection => other.Connections.TryGetValue(connection.Key, out var key) && key == connection.Value);
	}

	/// <summary>The curves that were tuned, as they are now. Guarded by itself.</summary>
	private readonly Dictionary<string, ModifierDto> _Tuned = new(StringComparer.Ordinal);

	/// <summary>One frame, for tests.</summary>
	internal void ProcessFrame() => _Runtime.ProcessFrame();

	/// <summary>Whether <see cref="TryTune"/> can do anything, see <see cref="ProfileBuildSettings.EnableLiveTuning"/>.</summary>
	public bool IsTunable => CompileTuned is not null;

	/// <summary>
	/// Gives a curve of the running profile other numbers, from the next frame on. The profile's file stays as it
	/// is. Can be called from any thread.
	/// </summary>
	/// <param name="curveId">The curve's name, see <see cref="CurveTunes"/>.</param>
	/// <param name="values">The numbers that change, by the names they have in a profile. The others stay.</param>
	/// <returns>False if the profile wasn't built for it, has no such curve, or the numbers can't be taken without building it again.</returns>
	public bool TryTune(string curveId, IReadOnlyDictionary<string, double> values)
	{
		if (CompileTuned is not { } compile || Document is not { } document || _Runtime is not ITunableRuntime tunable)
		{
			return false;
		}

		if (SettingTunes.IsFor(curveId))
		{
			return TryTuneSettings(tunable, curveId, values);
		}

		lock (_Tuned)
		{
			if ((_Tuned.GetValueOrDefault(curveId) ?? CurveTunes.Find(document, curveId)) is not { } current
			    || CurveTunes.With(current, values, out _) is not { } changed)
			{
				return false;
			}

			IAxisModifier modifier;
			try
			{
				modifier = compile(curveId, changed);
			}
			catch (Exception exception) when (exception is ProfileException or InvalidOperationException or ArgumentException or KeyNotFoundException)
			{
				return false;
			}

			if (!tunable.TryTune(curveId, modifier))
			{
				return false;
			}

			_Tuned[curveId] = changed;
			return true;
		}
	}

	/// <summary>Null for a profile that is only watched, and for one whose program has no such outputs.</summary>
	internal Func<ValueOutputDto, JsonNode, OutputRules>? CompileTest { get; init; }

	/// <summary>Makes what these extensions offer. Null for a profile whose program has no extension.</summary>
	internal Func<ImmutableArray<string>, ImmutableArray<OfferedType>>? CompileOffers { get; init; }

	/// <param name="Output">Its id in the editor.</param>
	/// <param name="Failure">Why it couldn't be opened.</param>
	private sealed record TestedOutput(string Output, string? Failure);

	private volatile TestedOutput? _TestedOutput;

	/// <summary>Why the output that is tested can't show it.</summary>
	private PartProblem? ReadTestProblem() => _TestedOutput is { } tested && (tested.Failure ?? ((IOutputTestRuntime)_Runtime).TestProblem) is { } text && !string.IsNullOrWhiteSpace(text)
		? new(new TestedPart(tested.Output), text)
		: null;

	/// <summary>
	/// Shows a value at an output with values of its own, whatever its rules say, also if the profile that runs doesn't have this output.
	/// See <see cref="IOutputTestRuntime.TestOutput"/>. Can be called from any thread but the one of the profile.
	/// </summary>
	/// <param name="test">Null ends the test.</param>
	/// <returns>False if the profile is paused or only watched, or if the output can't be opened, such as for a device that the running profile doesn't know.</returns>
	public bool TestOutput(OutputTest? test)
	{
		if (CompileTest is not { } compile || _Runtime is not IOutputTestRuntime runtime)
		{
			return false;
		}

		try
		{
			var isShown = runtime.TestOutput(test is null ? null : compile(test.Output, test.Value));
			_TestedOutput = test is not null && isShown ? new(test.Output.Id, null) : null;
			return isShown;
		}
		// Settings that are still being typed, or whatever the code of the extension throws. The profile goes on without the test.
		catch (Exception exception)
		{
			runtime.TestOutput(null);
			_TestedOutput = new(test!.Output.Id, exception.Message);
			return false;
		}
	}

	/// <param name="runtime">What runs.</param>
	/// <param name="heldInputs">What it holds down.</param>
	/// <param name="origins">Which profile routes the runtime's routes come from.</param>
	/// <param name="aliases">The profile's devices by device id.</param>
	/// <param name="unused">The devices of the profile that no route reads. Only live values show them.</param>
	internal ProfileRuntime(IOutputRuntimeContext<TInputDevice, TOutputDevice> runtime, HeldInputSynthesizer? heldInputs,
		ImmutableArray<RouteOrigin> origins, ImmutableDictionary<int, string>? aliases = null,
		UnusedDevices? unused = null)
	{
		_Runtime = runtime;
		_HeldInputs = heldInputs;
		_Origins = origins;
		_Aliases = aliases ?? ImmutableDictionary<int, string>.Empty;
		_Unused = unused;
	}

	/// <summary>The computed sources of the profile. Only live values need them.</summary>
	internal ImmutableArray<ComputedOrigin> ComputedSources { get; init; } = [];

	/// <summary>The ids of the profile's outputs by the number of their device. Only live values need them.</summary>
	internal ImmutableDictionary<uint, string> OutputIds { get; init; } = ImmutableDictionary<uint, string>.Empty;

	/// <inheritdoc cref="CompiledProfile.Connections"/>
	internal ImmutableDictionary<Connection, string> Connections { get; init; } = ImmutableDictionary<Connection, string>.Empty;

	/// <inheritdoc cref="CompiledProfile.ExtensionTargets"/>
	internal ImmutableDictionary<ButtonTarget, CustomButtonTargetDto> ExtensionTargets { get; init; } = ImmutableDictionary<ButtonTarget, CustomButtonTargetDto>.Empty;

	/// <inheritdoc cref="CompiledProfile.ValueOutputs"/>
	internal ImmutableDictionary<OutputTarget, string> ValueOutputs { get; init; } = ImmutableDictionary<OutputTarget, string>.Empty;

	/// <inheritdoc cref="CompiledProfile.HandoverNames"/>
	internal HandoverNames? HandoverNames { get; init; }

	/// <summary>Finds and opens the devices. Without it, a device that is lost stays lost.</summary>
	internal IJoystickDeviceFactory<TInputDevice>? Inputs { get; init; }

	/// <summary>What each device id stands for, as the profile says it.</summary>
	internal IReadOnlyDictionary<int, InputDeviceIdentity>? Identities { get; init; }

	/// <summary>What stands for devices of the profile that no route reads, connected or not, so that it is never taken for a missing one.</summary>
	internal ImmutableArray<InputDeviceIdentity> Reserved { get; init; } = [];

	/// <summary>
	/// The devices that routes read and that were not connected when the profile was built. Their inputs count as let
	/// go until they appear (library design, section 6b).
	/// </summary>
	public ImmutableArray<string> MissingDevices { get; internal init; } = [];

	/// <summary>What runs beside the profile.</summary>
	internal RunningCompanions? Companions { get; init; }

	/// <summary>What is wrong with what runs beside the profile, as sentences for a person.</summary>
	public ImmutableArray<string> FindCompanionProblems()
	{
		if (Companions is null)
		{
			return [];
		}

		var problems = new List<PartProblem>();
		Companions.ReadProblems(problems);
		return [..problems.Select(static problem => problem.Text)];
	}

	/// <summary>The names of the devices by their alias.</summary>
	internal ImmutableDictionary<string, string> Names { get; init; } = ImmutableDictionary<string, string>.Empty;

	/// <summary>What a person calls a device of the profile: its name there, or what the device calls itself.</summary>
	public string NameOf(string alias) => Names.GetValueOrDefault(alias, alias);

	/// <summary>
	/// A device is lost or back, or the user has to say which one it is. Raised on a thread of its own while
	/// the profile runs. "Back" is only said after a frame has read the device.
	/// </summary>
	public event Action<ProfileDeviceEvent>? DeviceChanged;

	/// <summary>The user's answer to <see cref="DeviceEventKind.NeedsChoice"/>. Does nothing for a device that no route reads.</summary>
	public void AssignDevice(string alias, Guid instanceGuid)
	{
		foreach (var (id, known) in _Aliases)
		{
			if (known == alias && _Runtime.DeviceSlotIds.Contains(id))
			{
				_Supervisor?.Assign(id, instanceGuid);
			}
		}
	}

	private void WatchDevices()
	{
		if (_Supervisor is not null || Inputs is not { } inputs)
		{
			return;
		}

		var reserved = Reserved;
		var watcher = inputs.WatchDevices();
		if (watcher is not null && _Unused is { } unused)
		{
			watcher.DevicesMayHaveChanged += unused.Hint;
			if (unused.Devices.Length < unused.Ids.Length)
			{
				// It may have been plugged in since the devices were opened.
				unused.Hint();
			}
		}

		_Supervisor = new(_Runtime, inputs, watcher, new()
		{
			Identities = Identities,
			// A virtual stick of another program is a device like any other. What this profile sends is none.
			IsIgnored = device => VirtualOutputProducts.CanMirror(device.ProductGuid, OutputIds.Keys)
				|| (device.InstanceGuid != Guid.Empty
				    && reserved.Any(other => other.ProductGuid == device.ProductGuid && other.InstanceGuid == device.InstanceGuid)),
		});
		_Supervisor.Changed += change =>
		{
			ImmutableArray<string> aliases = [..change.Slots.Select(id => _Aliases.GetValueOrDefault(id, id.ToString(CultureInfo.InvariantCulture)))];
			DeviceChanged?.Invoke(new()
			{
				Kind = change.Kind,
				Aliases = aliases,
				Names = [..aliases.Select(NameOf)],
				Match = change.Match,
				Candidates = change.Candidates,
			});
		};
	}

	/// <summary>
	/// Makes the profile's live values available. Call it once and before <see cref="Run"/>. Nothing is
	/// recorded until <see cref="TelemetryReporter.Watch"/>.
	/// </summary>
	public TelemetryReporter ReportTo(TelemetrySink sink)
	{
		_IsUnusedTaken = true;
		return new((ITraceableRuntime)_Runtime, _Origins, sink)
		{
			IsWatch = typeof(TOutputDevice) == typeof(WatchOutputDevice),
			Aliases = _Aliases,
			Unused = _Unused,
			ComputedSources = ComputedSources,
			Outputs = OutputIds,
			ExtensionTargets = ExtensionTargets,
			Connections = Connections,
			ValueOutputs = ValueOutputs,
			TestProblem = CompileTest is null ? null : ReadTestProblem,
			CompileOffers = CompileOffers,
		};
	}

	/// <summary>
	/// Starts in the mode that an earlier state of the profile was in, if there still is one with this id. Call it
	/// before <see cref="ReportTo"/>, after the other one has ended and before it is disposed.
	/// </summary>
	public void ContinueFrom(ProfileRuntime<TInputDevice, TOutputDevice> previous) =>
		((ITraceableRuntime)_Runtime).ContinueFrom((ITraceableRuntime)previous._Runtime);

	/// <summary>
	/// Takes the place of an earlier state of the profile on the same outputs, see <see cref="IHandoverRuntime.TakeOverFrom"/>:
	/// what the other one holds and this one holds too is never let go. Both need the same <see cref="ProfileOutputs{TOutputDevice}"/>.
	/// Call it before <see cref="ReportTo"/>, after the other one has stopped running and before it is disposed.
	/// </summary>
	public void TakeOverFrom(ProfileRuntime<TInputDevice, TOutputDevice> previous) =>
		((IHandoverRuntime)_Runtime).TakeOverFrom((IHandoverRuntime)previous._Runtime);

	/// <summary>Gives the output devices to another process for a while. See <see cref="IHandoverRuntime.ReleaseOutputs()"/>.</summary>
	public void ReleaseOutputs() => ((IHandoverRuntime)_Runtime).ReleaseOutputs();

	/// <inheritdoc cref="IHandoverRuntime.ReclaimOutputs()"/>
	public void ReclaimOutputs() => ((IHandoverRuntime)_Runtime).ReclaimOutputs();

	/// <summary>The id of the mode that stays without a button being held. From any thread, also while a frame hangs.</summary>
	public string? ChosenMode => ((ITraceableRuntime)_Runtime).ChosenLayer;

	/// <summary>Pauses the profile now, while it doesn't run. The switch in <see cref="ProfileRunOptions.Pause"/> has to be on, or it goes on with its next frame.</summary>
	public void PauseNow() => _Runtime.Pause();

	/// <inheritdoc cref="IHandoverRuntime.ReleaseOutputs(IReadOnlySet{uint})"/>
	public void ReleaseOutputs(IReadOnlySet<uint> deviceIds) => ((IHandoverRuntime)_Runtime).ReleaseOutputs(deviceIds);

	/// <inheritdoc cref="IHandoverRuntime.ReclaimOutputs(IReadOnlySet{uint})"/>
	public void ReclaimOutputs(IReadOnlySet<uint> deviceIds) => ((IHandoverRuntime)_Runtime).ReclaimOutputs(deviceIds);

	/// <inheritdoc cref="IHandoverRuntime.ReclaimOutputsAndResume"/>
	public void ReclaimOutputsAndResume(IReadOnlySet<uint> deviceIds) => ((IHandoverRuntime)_Runtime).ReclaimOutputsAndResume(deviceIds);

	public bool IsPaused => _Runtime.IsPaused;

	/// <inheritdoc cref="IOutputRuntimeContext{TInputDevice,TOutputDevice}.PauseButtonChanged"/>
	public event Action<bool>? PauseButtonChanged
	{
		add => _Runtime.PauseButtonChanged += value;
		remove => _Runtime.PauseButtonChanged -= value;
	}

	/// <inheritdoc cref="IHandoverRuntime.CaptureHandover"/>
	public RuntimeHandover CaptureHandover() => ((IHandoverRuntime)_Runtime).CaptureHandover(HandoverNames);

	/// <summary>
	/// Takes the place of the profile's process before this one, which has given its outputs up. Build this one with
	/// <see cref="ProfileBuildSettings.KeepOutputValues"/>. See <see cref="IHandoverRuntime.TakeOver"/>.
	/// </summary>
	public void TakeOver(RuntimeHandover handover) => ((IHandoverRuntime)_Runtime).TakeOver(handover, HandoverNames);

	/// <summary>
	/// Shows what a paused profile would do where it was paused: in the mode of <paramref name="handover"/>, which no button changes.
	/// For a profile that is only watched. Call it before the first frame. <see cref="ContinueFrom"/> keeps it so.
	/// </summary>
	public void ShowPaused(RuntimeHandover handover)
	{
		((IHandoverRuntime)_Runtime).KeepLayer();
		TakeOver(handover);
	}

	/// <summary>
	/// While true, keys and mouse actions are worked out and shown to an editor, and not sent. Output devices still
	/// get everything. From any thread. Give <see cref="ProfileRunOptions.Pause"/> too, so that it takes effect at once.
	/// </summary>
	public bool HoldsInputBack
	{
		get => Gate?.HoldBack == true;
		set
		{
			if (Gate is { } held && held.HoldBack != value)
			{
				held.HoldBack = value;
				Pause?.Wake();
			}
		}
	}

	private HeldBackInput? Gate => _HeldInputs?.Inner as HeldBackInput;

	internal PauseSwitch? Pause { get; init; }

	/// <summary>
	/// Runs until cancelled. Then releases every key and mouse button that is still held, unless the outputs are kept
	/// for the next state: then whoever keeps them releases at the very end.
	/// </summary>
	public void Run(CancellationToken cancellationToken)
	{
		try
		{
			WatchDevices();
			_Runtime.Run(cancellationToken);
		}
		finally
		{
			if (!KeepsOutputs)
			{
				_HeldInputs?.ReleaseAll();
			}
		}
	}

	public void Dispose() => DisposeAllButExtensions().Dispose();

	/// <inheritdoc cref="IOutputRuntimeContext{TInputDevice, TOutputDevice}.DisposeAllButExtensions"/>
	public IDisposable DisposeAllButExtensions()
	{
		_Supervisor?.Dispose();
		var rest = _Runtime.DisposeAllButExtensions();
		foreach (var device in OwnedInputs)
		{
			device.Dispose();
		}

		if (!_IsUnusedTaken)
		{
			_Unused?.Dispose();
		}

		return rest;
	}
}

/// <summary>How a program steers the profile that it runs.</summary>
public sealed record ProfileRunOptions
{
	/// <summary>
	/// Pauses the profile while it is on: everything is let go without doing anything, and the mode stays. A profile
	/// that starts with it on opens its devices and waits.
	/// </summary>
	public PauseSwitch? Pause { get; init; }

	/// <summary>
	/// Keeps the mode for a profile that starts in the last one, see <see cref="StartsInDto.LastUsed"/>. Not set: a file in the data of the user.
	/// </summary>
	public ILastLayer? LastMode { get; init; }

	/// <summary>With the file for the last mode, if the profile needs one and has none.</summary>
	internal static ProfileRunOptions? WithLastMode(ProfileRunOptions? options, LoadedProfile profile) =>
		options?.LastMode is null && LastModes.For(profile.Document) is { } kept ? (options ?? new()) with { LastMode = kept } : options;

	/// <summary>Ends the profile, for a step that does that. Called on any thread. Null: the runtime ends by itself.</summary>
	public Action? Stop { get; init; }

	/// <summary>Ends the profile and starts the one with this id. Called on any thread. Null: a step that wants it says that this needs the app.</summary>
	public Action<string>? StartProfile { get; init; }

	/// <summary>Which programs the steps may start. Null: what the user of this PC has allowed.</summary>
	public IProgramPermissions? Permissions { get; init; }
}

public static class ProfileRuntime
{
	/// <summary>
	/// Registers the profile's devices, opens them and builds the runtime. The registries are
	/// process-wide, so a process runs one profile.
	/// </summary>
	/// <param name="profile">The profile and its devices.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	/// <param name="options">How whoever runs it steers it.</param>
	/// <exception cref="ProfileException">The profile has errors.</exception>
	public static ProfileRuntime<TInputDevice, TOutputDevice> Build<TInputDevice, TOutputDevice>(
		LoadedProfile profile, CustomKinds? customTypes = null, ProfileRunOptions? options = null)
		where TInputDevice : JoystickDevice, IJoystickDeviceWithFactory<TInputDevice>
		where TOutputDevice : OutputDevice, IOutputDeviceWithFactory<TOutputDevice>
	{
		ConnectedInputDevices.Source = TInputDevice.Factory;
		Declare(profile);
		return Build(profile, TInputDevice.Factory, TOutputDevice.Factory, customTypes, options: ProfileRunOptions.WithLastMode(options, profile));
	}

	/// <summary>
	/// Like <see cref="Build{TInputDevice,TOutputDevice}(LoadedProfile,CustomKinds,ProfileRunOptions)"/>, but only to look
	/// at it: the inputs are read and everything is worked out, and nothing reaches an output device, the mouse
	/// or the keyboard.
	/// </summary>
	/// <inheritdoc cref="Build{TInputDevice,TOutputDevice}(LoadedProfile,CustomKinds,ProfileRunOptions)" path="/*[not(self::summary)]"/>
	public static ProfileRuntime<TInputDevice, WatchOutputDevice> Watch<TInputDevice>(LoadedProfile profile,
		CustomKinds? customTypes = null)
		where TInputDevice : JoystickDevice, IJoystickDeviceWithFactory<TInputDevice>
	{
		ConnectedInputDevices.Source = TInputDevice.Factory;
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
			DeclaredOutputDevices.Register(output.DeviceId, (uint)(output.ButtonCount ?? 0), output.Axes.OrEmpty(), (uint)(output.HatCount ?? 0));
		}
	}

	/// <summary>
	/// Like <see cref="Build{TInputDevice,TOutputDevice}(LoadedProfile,CustomKinds,ProfileRunOptions)"/>, for a profile that is replaced
	/// by its next state while it runs: the output devices stay open in <paramref name="outputs"/>, and the next
	/// state takes them over with <see cref="ProfileRuntime{TInputDevice,TOutputDevice}.TakeOverFrom"/>.
	/// </summary>
	/// <param name="outputs">From <see cref="KeepOutputs{TOutputDevice}"/>, the same for every state.</param>
	/// <inheritdoc cref="Build{TInputDevice,TOutputDevice}(LoadedProfile,CustomKinds,ProfileRunOptions)" path="/*[not(self::summary)]"/>
	public static ProfileRuntime<TInputDevice, TOutputDevice> Build<TInputDevice, TOutputDevice>(
		LoadedProfile profile, ProfileOutputs<TOutputDevice> outputs, CustomKinds? customTypes = null, ProfileBuildSettings? settings = null,
		ProfileRunOptions? options = null)
		where TInputDevice : JoystickDevice, IJoystickDeviceWithFactory<TInputDevice>
		where TOutputDevice : OutputDevice
	{
		ConnectedInputDevices.Source = TInputDevice.Factory;
		Declare(profile);
		return Build(profile, TInputDevice.Factory, outputs.Devices, customTypes, outputs, settings, ProfileRunOptions.WithLastMode(options, profile));
	}

	/// <summary>The output devices of this platform, kept open over the states of a profile. Dispose it when the process ends.</summary>
	public static ProfileOutputs<TOutputDevice> KeepOutputs<TOutputDevice>()
		where TOutputDevice : OutputDevice, IOutputDeviceWithFactory<TOutputDevice> => new(TOutputDevice.Factory);

	/// <summary>Without the process-wide registries, so that tests can build more than one.</summary>
	internal static ProfileRuntime<TInputDevice, TOutputDevice> Build<TInputDevice, TOutputDevice>(
		LoadedProfile profile, IJoystickDeviceFactory<TInputDevice> inputs, IOutputDeviceFactory<TOutputDevice> outputs,
		CustomKinds? customTypes = null, ProfileOutputs<TOutputDevice>? kept = null, ProfileBuildSettings? settings = null,
		ProfileRunOptions? options = null)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		var deviceIds = DeviceMatching.AssignIds(profile.Devices, DeviceMatching.CurrentPlatform);
		var isTunable = settings?.EnableLiveTuning ?? false;
		var isWatch = typeof(TOutputDevice) == typeof(WatchOutputDevice);
		var compiled = ProfileCompiler.Compile(profile, deviceIds, customTypes, isTunable, isWatch);
		// Whoever only watches must not change anything on this PC.
		return isWatch || compiled.Companions.IsEmpty && kept?.Companions is null
			? OpenWith(null)
			: ProfileCompanions.Build(profile, compiled, deviceIds, inputs.EnumerateAvailableInputs, kept is null ? null : kept.Companions ??= new(), OpenWith);

		ProfileRuntime<TInputDevice, TOutputDevice> OpenWith(RunningCompanions? companions) =>
			Open(profile, deviceIds, compiled, companions, inputs, outputs, customTypes, kept, settings, options);
	}

	private static ProfileRuntime<TInputDevice, TOutputDevice> Open<TInputDevice, TOutputDevice>(
		LoadedProfile profile, ImmutableSortedDictionary<string, int> deviceIds, CompiledProfile compiled, RunningCompanions? companions,
		IJoystickDeviceFactory<TInputDevice> inputs, IOutputDeviceFactory<TOutputDevice> outputs, CustomKinds? customTypes,
		ProfileOutputs<TOutputDevice>? kept, ProfileBuildSettings? settings, ProfileRunOptions? options)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		var isTunable = settings?.EnableLiveTuning ?? false;
		var isWatch = typeof(TOutputDevice) == typeof(WatchOutputDevice);
		using var connected = inputs.EnumerateConnectedInputDevices();
		var connectedIds = connected.Select(static device => device.DeviceId).ToHashSet();
		// A device that isn't there is no reason not to start: the others work, and it is bound when it appears.
		ImmutableArray<string> missing = [..compiled.UsedDevices.Where(alias => !connectedIds.Contains(deviceIds[alias]))];

		// Kept away from the runtime, which would close them. Its loop shouldn't wake up for them either.
		var usedIds = compiled.UsedDevices.Select(alias => deviceIds[alias]).ToHashSet();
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

		var heldInputs = kept is not null ? kept.HeldInputs
			: outputs.InputSynthesizer is { } synthesizer ? new HeldInputSynthesizer(new HeldBackInput(synthesizer)) : null;
		ImmutableArray<TInputDevice> used = [..connected.Where(device => !unused.Contains(device))];
		IOutputRuntimeContext<TInputDevice, TOutputDevice> runtime;
		try
		{
			runtime = RuntimeBuilder.Build(WithDefaults(Options()));
		}
		catch when (kept is not null)
		{
			// With devices that are kept, the build closes none, so the inputs that were opened for it are closed here.
			foreach (var device in connected)
			{
				device.Dispose();
			}

			throw;
		}

		var identities = DeviceMatching.Declare(profile.Devices, deviceIds, DeviceMatching.CurrentPlatform)
			.ToDictionary(static device => device.DeviceId, static device => device.Identity);
		ImmutableArray<int> unusedIds = [..aliases.Keys.Where(id => !usedIds.Contains(id)).Order()];
		return new(runtime, heldInputs, compiled.Origins, aliases, new(unused)
		{
			Ids = unusedIds,
			List = inputs.EnumerateAvailableInputs,
			Open = isWanted =>
			{
				using var opened = inputs.OpenInputDevices(isWanted);
				return [..opened];
			},
		})
		{
			ComputedSources = compiled.ComputedSources,
			ExtensionTargets = compiled.ExtensionTargets,
			Connections = compiled.Connections,
			ValueOutputs = compiled.ValueOutputs,
			// Two outputs can't have the same device.
			OutputIds = (profile.Document.Outputs ?? ImmutableSortedDictionary<string, OutputDto>.Empty)
				.DistinctBy(static output => output.Value.DeviceId).ToImmutableDictionary(static output => output.Value.DeviceId, static output => output.Key),
			HandoverNames = compiled.HandoverNames,
			KeepsOutputs = kept is not null,
			Pause = options?.Pause,
			Document = isTunable ? profile.Document : null,
			Source = kept is not null ? profile : null,
			CompileTest = isWatch || customTypes?.Any(static kind => kind.Schema.Category == CustomCategories.ValueOutput) != true ? null : (output, value) => ProfileCompiler.CompileTest(profile, deviceIds, customTypes, output, value),
			CompileOffers = customTypes?.Any(OfferedEntries.HasAny) != true ? null : packages => ProfileCompiler.CompileOffers(profile, deviceIds, customTypes, packages),
			CompileSettings = isTunable ? changed => ProfileCompiler.CompileSettings(changed, deviceIds, customTypes) : null,
			Settings = isTunable ? profile : null,
			KnownTypes = customTypes ?? CustomKinds.Empty,
			CompileTuned = isTunable ? (id, modifier) => ProfileCompiler.CompileTuned(profile, deviceIds, customTypes, id, modifier) : null,
			Companions = companions,
			OwnedInputs = kept is not null ? [..used] : [],
			Inputs = inputs,
			Identities = identities,
			Reserved =
			[
				..unused.Select(static device => new InputDeviceIdentity { ProductName = device.Name, ProductGuid = device.ProductGuid, InstanceGuid = device.InstanceGuid }),
				..unusedIds.Where(id => unused.All(device => device.DeviceId != id)).Select(id => identities[id]),
			],
			MissingDevices = missing,
			Names = deviceIds.ToImmutableDictionary(static device => device.Key,
				device => profile.Devices[device.Key].Name is { Length: > 0 } name ? name : identities[device.Value].ProductName),
		};

		RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice> Options() => new()
		{
			Name = compiled.Name,
			OutputDeviceFactory = kept?.Devices ?? outputs,
			DeviceOwnership = kept is not null ? DeviceOwnership.Caller : DeviceOwnership.Runtime,
			KeepOutputValues = settings?.KeepOutputValues ?? false,
			// Whoever only watches must not touch their devices.
			OpensExtensionOutputs = !isWatch,
			EnableLiveTuning = isTunable,
			InputSynthesizer = heldInputs,
			// Never the one of the system itself, which would start any program.
			MacroHost = new ProfileMacroHost(profile.Document.Id, () => (kept?.Devices ?? outputs).CreateMacroHost(), options),
			// Linux needs permissions for it, which not every profile should ask for.
			InitializeInputSynthesizer = compiled.SynthesizesInput,
			HostInput = inputs.HostInput,
			ConnectedDevices = used,
			MissingDevices = OutputAbstractions.MissingDevices.Unavailable,
			MainLayer = compiled.MainLayer,
			Layers = compiled.Layers,
			Routes = compiled.Routes,
			Outputs = compiled.Outputs,
			// They are among the problems of the profile already, with the names that it has for everything.
			PossibleCircles = PossibleCircles.Ignore,
			UnusedStates = unusedStates,
			ReadsUnusedStates = isWatch,
			WhilePaused = compiled.WhilePaused,
			SmoothedOutputs = compiled.SmoothedOutputs,
			AtStart = compiled.AtStart,
			// Whoever turns the switch has waited already for a focus that only flickers.
			PauseWhen = options?.Pause,
			PauseDelay = TimeSpan.Zero,
			StartLayer = compiled.StartLayer,
			// Whoever only watches says nothing about where the profile ended, and goes on showing what the inputs do.
			LastLayer = compiled.StartsInLastLayer && !isWatch ? options?.LastMode : null,
			PauseWhilePressed = isWatch ? null : compiled.PausedWhile,
			Companions = companions,
		};

		// The levels of a profile without any are only made if they can change while it runs.
		RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice> WithDefaults(RuntimeBuilder.BuildOptions<TInputDevice, TOutputDevice> options) =>
			isTunable || !compiled.Defaults.IsEmpty || compiled.DefaultsOfThisPc is not null ? options with { Defaults = compiled.Defaults, DefaultsOfThisPc = compiled.DefaultsOfThisPc } : options;

		static HashSet<int> DevicesOf(IButtonSource source)
		{
			var devices = new HashSet<int>();
			source.FillDevices(devices);
			return devices;
		}
	}
}
