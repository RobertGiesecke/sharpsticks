namespace SharpSticks.OutputAbstractions;

/// <summary>
/// What a runtime gives to its condition sources, so that all of their processes signal the same event. A source
/// asks for a condition without knowing about that.
/// </summary>
internal sealed class SharedConditionHostInput(IHostInputFactory hostInput, EventWaitHandle changed) : IHostInputFactory
{
	public MouseDevice? OpenMouse() => hostInput.OpenMouse();

	public KeyboardDevice? OpenKeyboard() => hostInput.OpenKeyboard();

	public IRuntimeCondition? OpenProcessCondition(ProcessCondition condition) => hostInput.OpenProcessCondition(condition, changed);

	public bool KnowsWindowInFront => hostInput.KnowsWindowInFront;
}
