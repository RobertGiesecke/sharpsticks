namespace SharpSticks.Profiles;

// Hats as outputs, see OutputHatTargetDto.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		//TODO: the library's hat of an output device. It also has to be counted, as _UsedOutputButtons does for buttons.
		/// <returns>Null for everything else.</returns>
		private ButtonTargetDto? ToOutputHat(ButtonTarget target) => null;

		//TODO: the library's steps that press and release one.
		/// <inheritdoc cref="ToOutputHat"/>
		private MacroActionDto? ToHatStep(IMacroAction action) => null;

		//TODO: the hats that are used, declared or there, and their names.
		private OutputDto WithHats(OutputDto output, uint deviceId) => output;
	}
}
