namespace SharpSticks.LinuxInput;

/// <summary>
/// Linux host input: which programs run, from /proc, and which one is in front where the session tells. The system
/// mouse and keyboard as inputs are not there yet.
/// </summary>
public sealed class LinuxHostInput : IHostInputFactory
{
	public static LinuxHostInput Instance { get; } = new();

	private LinuxHostInput()
	{
	}

	//TODO: the system mouse and keyboard as inputs on Linux (evdev). A profile that reads them fails at build until then.
	public MouseDevice? OpenMouse() => null;

	public KeyboardDevice? OpenKeyboard() => null;

	public IRuntimeCondition OpenProcessCondition(ProcessCondition condition) => LinuxProcessWatcher.Instance.Open(condition);

	public IRuntimeCondition OpenProcessCondition(ProcessCondition condition, EventWaitHandle changed) =>
		LinuxProcessWatcher.Instance.Open(condition, changed);

	public bool KnowsWindowInFront => LinuxProcessWatcher.Instance.FocusKnown;

	public IReadOnlyList<string> RunningPrograms() => LinuxProcessWatcher.Instance.RunningPrograms();
}
