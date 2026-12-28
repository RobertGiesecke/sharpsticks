namespace SharpSticks.Profiles;

/// <summary>
/// What the host offers an editor connection beyond the profile files. Every part is optional: the
/// editor without the tray has no running profile, and tests have only what they test.
/// </summary>
public sealed record EditorServices
{
	/// <summary>Live values of the running profile.</summary>
	public IProfileTelemetry? Telemetry { get; init; }

	/// <summary>Imports the setup of a C# script. Needs the .NET SDK.</summary>
	public IScriptImporter? Scripts { get; init; }

	/// <summary>What is connected to this PC. Without it, the editor shows only what the profile knows.</summary>
	public IDeviceSource? Devices { get; init; }

	/// <summary>Says when a profile starts or stops.</summary>
	public IProfileStatus? Status { get; init; }
}

/// <summary>
/// Live values of the running profile, for the editor. What it sends are whole protocol messages
/// (library design, section 7: <c>telemetry</c> and <c>layer.changed</c>), so the host passes them on
/// without reading them.
/// </summary>
public interface IProfileTelemetry
{
	/// <summary>
	/// Replaces what <paramref name="receiver"/> gets: the values of these routes of this profile, at
	/// most <paramref name="maxHz"/> times a second, and every change of the mode. An empty list ends
	/// it. While the profile doesn't run, the values come from a watcher, which only reads the inputs. When
	/// the profile starts or stops, and after an Apply, the values go on by themselves.
	/// </summary>
	/// <param name="send">Called on any thread. It must not block.</param>
	/// <param name="controls">
	/// Also what every axis and button of the profile's devices reports (<c>controls</c> messages). An empty
	/// list of routes doesn't end the subscription then.
	/// </param>
	void Subscribe(object receiver, string profileId, ImmutableArray<string> routes, int maxHz, Action<string> send, bool controls = false);

	/// <summary>The receiver is gone.</summary>
	void Unsubscribe(object receiver);
}
