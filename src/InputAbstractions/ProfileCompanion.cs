namespace SharpSticks.InputAbstractions;

/// <summary>
/// Does something for as long as a profile runs, such as hiding the real sticks from the game. The class is a record with
/// <see cref="DeriveConfigAttribute"/> and <see cref="ProfileSwitchAttribute"/>, and its properties are its settings. A profile has a switch
/// for it, which is off at first. A profile in pure code has it in its options.
/// </summary>
/// <remarks>
/// It runs in the program of the profile, and ends with it if that crashes. So what it does should undo itself then. What goes in and out is
/// only data, so that a companion can also be a library with exported functions one day. A setting can't be a modifier, a macro, a button or
/// an axis, because nobody reads inputs for a companion.
/// </remarks>
public interface IProfileCompanion
{
	/// <summary>
	/// Called before the devices of the profile are opened, and not by the frame loop. The profile waits for the answer, but not longer than
	/// ten seconds. Say what is wrong with <see cref="CompanionAnswer.Failed"/>. The message of an exception is shown too.
	/// </summary>
	/// <remarks>
	/// While the profile is edited, the same one goes on as long as its settings and the devices stay the same. Otherwise it ends, and a new
	/// one starts. Two can overlap if two programs run a profile.
	/// </remarks>
	CompanionAnswer Start(CompanionRequest request);

	/// <summary>
	/// True: the profile doesn't run without it. Otherwise it runs all the same if this fails, and shows the sentence as a problem. The editor
	/// says so at the switch, so it must be the same for all settings.
	/// </summary>
	bool IsNeeded => false;
}

/// <summary>On an <see cref="IProfileCompanion"/>: what its switch in the profile says.</summary>
/// <param name="text">What happens while it is on: "Hide the real sticks while this profile runs".</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class ProfileSwitchAttribute(string text) : Attribute
{
	public string Text { get; } = text;
}

/// <summary>What a companion is told when its profile starts.</summary>
public sealed record CompanionRequest
{
	/// <summary>Null if it has none.</summary>
	public string? ProfileName { get; init; }

	/// <summary>
	/// The input devices that the profile reads, also those that aren't connected. One that is only in the profile and has no use there is left
	/// out. For one that is plugged in later, see <see cref="ConnectedInputDevices.Changed"/>.
	/// </summary>
	public ImmutableArray<DeviceFacts> Devices { get; init; } = [];
}

/// <summary>What a companion says when its profile starts: ready, or a sentence.</summary>
public sealed record CompanionAnswer
{
	/// <summary>What is wrong, as a sentence for the user: "HidHide isn't installed." Null if it is ready.</summary>
	public string? Problem { get; init; }

	/// <summary>
	/// Disposed after the devices are closed, on any thread, also if there is a <see cref="Problem"/>. Null if there is nothing to end. If it
	/// is an <see cref="IReportsProblem"/>, the editor shows what goes wrong later.
	/// </summary>
	public IDisposable? Running { get; init; }

	/// <param name="running">See <see cref="Running"/>.</param>
	public static CompanionAnswer Ready(IDisposable? running = null) => new() { Running = running };

	/// <param name="problem">See <see cref="Problem"/>.</param>
	public static CompanionAnswer Failed(string problem) => new() { Problem = problem };
}
