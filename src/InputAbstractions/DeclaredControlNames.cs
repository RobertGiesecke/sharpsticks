namespace SharpSticks.InputAbstractions;

/// <summary>What a script calls a device and its controls, from the rename attributes.</summary>
public sealed record DeclaredDeviceNames
{
	public required string Name { get; init; }

	/// <summary>Only the renamed axes.</summary>
	public ImmutableArray<(Axis Axis, string Name)> Axes { get; init; } = [];

	/// <summary>Only the renamed buttons.</summary>
	public ImmutableArray<(int Button, string Name)> Buttons { get; init; } = [];
}

/// <summary>
/// The names of a script's devices and controls. They exist only at compile time otherwise, and
/// exporting the script as a profile needs them. The source generator registers a callback per
/// device, so a script that just runs never creates the names.
/// </summary>
public static class DeclaredControlNames
{
	private static readonly Dictionary<int, Func<DeclaredDeviceNames>> Inputs = new();
	private static readonly Dictionary<uint, Func<DeclaredDeviceNames>> Outputs = new();
	private static readonly Lock Gate = new();

	public static void RegisterInput(int deviceId, Func<DeclaredDeviceNames> names)
	{
		lock (Gate)
		{
			Inputs[deviceId] = names;
		}
	}

	public static void RegisterOutput(uint deviceId, Func<DeclaredDeviceNames> names)
	{
		lock (Gate)
		{
			Outputs[deviceId] = names;
		}
	}

	public static DeclaredDeviceNames? FindInput(int deviceId)
	{
		lock (Gate)
		{
			return Inputs.GetValueOrDefault(deviceId)?.Invoke();
		}
	}

	public static DeclaredDeviceNames? FindOutput(uint deviceId)
	{
		lock (Gate)
		{
			return Outputs.GetValueOrDefault(deviceId)?.Invoke();
		}
	}
}
