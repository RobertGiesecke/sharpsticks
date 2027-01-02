namespace SharpSticks.Profiles;

// What is in MacroMore.cs.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		//TODO: how it repeats, and whether others wait.
		private MacroRouteDto WithMore(MacroRouteDto macro, ButtonMacroRoute route) => macro;

		//TODO: the library's new steps.
		/// <returns>Null for everything else.</returns>
		private MacroActionDto? ToMacroStep(IMacroAction action) => null;

		//TODO: the library's steady movement of the mouse.
		/// <inheritdoc cref="ToMacroStep"/>
		private ButtonTargetDto? ToMouseMove(ButtonTarget target) => null;
	}
}
