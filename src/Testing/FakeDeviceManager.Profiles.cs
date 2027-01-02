using SharpSticks.Profiles;

namespace SharpSticks.Testing;

// Whole profiles.
public sealed partial class FakeDeviceManager
{
	/// <summary>
	/// The sounds, texts and programs that a profile from <see cref="BuildProfile"/> has asked for, see <see cref="FakeMacroHost.Started"/>. None
	/// of them is played, spoken or started. One that is given here is also that of <see cref="OutputDeviceFactory"/>.
	/// </summary>
	public FakeMacroHost MacroHost
	{
		get;
		init
		{
			field = value;
			_OutputDeviceFactory.MacroHost = value;
		}
	} = new();

	/// <summary>The keys and the mouse input that a profile from <see cref="BuildProfile"/> has sent. Nothing is really pressed.</summary>
	public FakeInputSynthesizer InputSynthesizer { get; } = new();

	/// <summary>
	/// Builds a whole profile on this manager's fakes: its routes, modes and shared settings run as they do in the app, and nothing of this PC is
	/// read or changed. Keys are in <see cref="InputSynthesizer"/>, and sounds, speech and programs in <see cref="MacroHost"/>. The devices stay
	/// open when the runtime is disposed, so the next profile can have them.
	/// </summary>
	/// <param name="profile">
	/// Each of its devices is the fake one with the same product name. One that nobody has assigned yet, as after an import, is the one that is
	/// called like the device in the profile, or like its alias. An output is the fake one with its number, and those count from 1.
	/// </param>
	/// <param name="customTypes">The classes of extensions that it needs, such as <c>CustomTypes.All</c>.</param>
	/// <remarks>
	/// Companions aren't started. A profile that starts in the last mode starts as if it ran for the first time, and a connection has to be in
	/// <see cref="LoadedProfile.Connections"/>.
	/// </remarks>
	/// <exception cref="ProfileException">The profile has errors.</exception>
	/// <exception cref="InvalidOperationException">It reads a device or uses an output that hasn't been added.</exception>
	public IFakesOutputRuntimeContext BuildProfile(LoadedProfile profile, CustomKinds? customTypes = null)
	{
		ThrowIfDisposed();
		var left = InputDevices.ToList();
		var ids = new Dictionary<string, int>();
		var notAdded = new Dictionary<string, string>();
		// The id of an instance tells two devices of the same kind apart, so those come first.
		foreach (var (alias, device) in profile.Devices.OrderBy(device => Find(device.Key, device.Value, byInstance: true) is null))
		{
			if ((Find(alias, device, byInstance: true) ?? Find(alias, device, byInstance: false)) is { } found)
			{
				left.Remove(found);
				ids[alias] = found.DeviceId;
				continue;
			}

			// A profile can have devices that no route reads.
			notAdded[alias] = NameOf(alias, device);
			ids[alias] = _NextInputDeviceId + notAdded.Count;
		}

		// Without this, it would be looked up in the connections of this PC.
		var compiled = ProfileCompiler.Compile(profile with { Connections = profile.Connections ?? StoredConnections.Empty }, ids, customTypes);
		if (compiled.UsedDevices.FirstOrDefault(notAdded.ContainsKey) is { } missing)
		{
			throw new InvalidOperationException($"The profile reads '{missing}', and there is no fake device for it. Add one with {nameof(AddInputDevice)}(\"{notAdded[missing]}\").");
		}

		return BuildRuntime(ProfileOptions.Of<FakeJoystickDevice, FakeOutputDevice>(compiled, InputDevices) with
		{
			DeviceOwnership = DeviceOwnership.Caller, InputSynthesizer = InputSynthesizer, MacroHost = MacroHost,
		});

		FakeJoystickDevice? Find(string alias, DeviceDto device, bool byInstance) => byInstance
			? DeviceMatching.FindIdentity(device, DeviceMatching.CurrentPlatform) is { } identity && identity.InstanceGuid != Guid.Empty ? left.Find(fake => fake.InstanceGuid == identity.InstanceGuid) : null
			: left.Find(fake => string.Equals(fake.Name, NameOf(alias, device), StringComparison.OrdinalIgnoreCase));

		static string NameOf(string alias, DeviceDto device) =>
			DeviceMatching.FindIdentity(device, DeviceMatching.CurrentPlatform) is { } identity ? identity.ProductName : string.IsNullOrEmpty(device.Name) ? alias : device.Name;
	}
}
