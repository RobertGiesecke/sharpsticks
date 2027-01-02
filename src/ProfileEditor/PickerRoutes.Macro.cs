namespace SharpSticks.ProfileEditor;

public static partial class PickerRoutes
{
	/// <summary>A route with several steps, which only needs its input.</summary>
	/// <inheritdoc cref="Add"/>
	public static PickerPage NewMacro(Workspace work, Action? added = null) =>
		PickerControls.InputOfRoute(work, "New macro: choose its input", PickerControls.IsButton, source => Make(work, source, new(new Macro()), added));
}
