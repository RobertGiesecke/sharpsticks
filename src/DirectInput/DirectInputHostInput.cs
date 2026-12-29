namespace SharpSticks.DirectInput;

/// <summary>
/// Windows host input: the DirectInput system mouse and keyboard (background, non-exclusive,
/// so the focused application still gets every event) and a foreground/process watcher.
/// </summary>
public sealed class DirectInputHostInput : IHostInputFactory
{
	public static DirectInputHostInput Instance { get; } = new();

	private DirectInputHostInput()
	{
	}

	public MouseDevice OpenMouse() => DirectInputMouseDevice.Open();

	public KeyboardDevice OpenKeyboard() => DirectInputKeyboardDevice.Open();

	public IRuntimeCondition OpenProcessCondition(ProcessCondition condition) =>
		WindowsProcessWatcher.Instance.Open(condition);

	public IRuntimeCondition OpenProcessCondition(ProcessCondition condition, EventWaitHandle changed) =>
		WindowsProcessWatcher.Instance.Open(condition, changed);

	public IReadOnlyList<string> RunningPrograms() => WindowsProcessWatcher.RunningPrograms();
}