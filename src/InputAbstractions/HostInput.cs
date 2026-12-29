namespace SharpSticks.InputAbstractions;

/// <summary>
/// Inputs the host system provides beside joysticks: the system mouse and keyboard, and
/// the state of other processes. The runtime opens each one only when a registered source
/// needs it, so a profile that never references the mouse never touches it. A member
/// returns null when the platform has no implementation; the runtime then fails at build.
/// </summary>
public interface IHostInputFactory
{
	MouseDevice? OpenMouse();

	KeyboardDevice? OpenKeyboard();

	IRuntimeCondition? OpenProcessCondition(ProcessCondition condition);

	/// <summary>
	/// The same for a runtime, which wants all of its conditions to signal one event: it can only wait for 64
	/// handles at once. The condition should set <paramref name="changed"/> and return it as
	/// <see cref="IRuntimeCondition.Changed"/>, and not dispose it. One with an event of its own works too.
	/// </summary>
	IRuntimeCondition? OpenProcessCondition(ProcessCondition condition, EventWaitHandle changed) => OpenProcessCondition(condition);

	/// <summary>
	/// False where the system doesn't say which window is in front, as a Linux session with Wayland. A
	/// <see cref="ProcessConditionKind.Focused"/> condition then holds while its program runs, so a profile with
	/// one still works there and only can't tell the windows apart.
	/// </summary>
	bool KnowsWindowInFront => true;

	/// <summary>
	/// The file names of the programs that run now, each once, such as "Game.exe": no paths and no window titles.
	/// Empty where the platform doesn't tell.
	/// </summary>
	IReadOnlyList<string> RunningPrograms() => [];
}

/// <summary>
/// A boolean input that is not a device button, opened once at build time. The runtime
/// samples <see cref="IsActive"/> once per frame into the condition's button slot.
/// </summary>
public interface IRuntimeCondition : IDisposable
{
	bool IsActive { get; }

	/// <summary>
	/// Signalled when <see cref="IsActive"/> may have changed, so the run loop wakes for it
	/// instead of only noticing on the next device event. Null if the condition only
	/// changes when something else already wakes the loop.
	/// </summary>
	WaitHandle? Changed { get; }
}

/// <summary>
/// A button source backed by an <see cref="IRuntimeCondition"/> rather than a device:
/// "pressed" while the condition holds. Works anywhere a button does (routes, layers,
/// macros, <c>WhenButtonPressed</c>).
/// </summary>
public interface IConditionSource : IButtonSource
{
	IRuntimeCondition OpenCondition(IHostInputFactory? hostInput);

	void IFillDevices.FillDevices(ICollection<int> deviceIds)
	{
	}
}