namespace SharpSticks.OutputAbstractions;

/// <summary>
/// A declared output device, carried to runtime so a device is materialized with its full declared capability rather than
/// just the buttons/axes that happen to be routed. It comes from an [OutputDevice] attribute or from
/// <see cref="DeclaredOutputDevices.Register"/>. Outputs can be bound on it: <c>vJoy.BindAxis(Axis.X)</c>, <c>vJoy.BindButton(1)</c>.
/// </summary>
/// <param name="DeviceId">The number of the device, such as that of a vJoy device, from 1.</param>
/// <param name="ButtonCount">How many buttons it has.</param>
/// <param name="Axes">The axes it has.</param>
public readonly record struct DeclaredOutputDevice(uint DeviceId, uint ButtonCount, ImmutableArray<Axis> Axes) : IOutputDevice;

/// Registry of [OutputDevice] declarations. The source generator emits a module initializer that
/// registers each declaration here as the consumer assembly loads; the runtime then merges these
/// with the routed capabilities when it creates a device (see RuntimeBuilder). Registration all
/// happens at module-init time (before any device is built), but the lock keeps it safe against a
/// caller that registers late.
public static class DeclaredOutputDevices
{
	private static readonly Dictionary<uint, DeclaredOutputDevice> ByDeviceId = new();
	private static readonly Lock Gate = new();

	/// <summary>
	/// Declares an output device with all that it has. Call it before the profile is built. The generated code does it for
	/// each [OutputDevice] attribute; a script without those calls it itself.
	/// </summary>
	/// <param name="deviceId">The number of the device, such as that of a vJoy device, from 1. Declaring it again replaces the device.</param>
	/// <param name="buttonCount">How many buttons it has.</param>
	/// <param name="axes">The axes it has.</param>
	/// <returns>The device, to bind its outputs on.</returns>
	/// <example>
	/// <code>
	/// var vJoy1 = DeclaredOutputDevices.Register(1, 128, [Axis.X, Axis.Y]);
	/// var fire = vJoy1.BindButton(1);
	/// </code>
	/// </example>
	public static DeclaredOutputDevice Register(uint deviceId, uint buttonCount, ImmutableArray<Axis> axes)
	{
		lock (Gate)
		{
			return ByDeviceId[deviceId] = new(deviceId, buttonCount, axes);
		}
	}

	/// <summary>The numbers of all declared devices, in their order.</summary>
	public static ImmutableArray<uint> Ids
	{
		get
		{
			lock (Gate)
			{
				return [..ByDeviceId.Keys.Order()];
			}
		}
	}

	public static bool TryGet(uint deviceId, out DeclaredOutputDevice device)
	{
		lock (Gate)
		{
			return ByDeviceId.TryGetValue(deviceId, out device);
		}
	}
}
