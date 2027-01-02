namespace SharpSticks.Profiles;

// Hats as outputs, see OutputHatTargetDto.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		private readonly HashSet<OutputHatBinding> _UsedOutputHats = [];

		/// <returns>Null for everything else.</returns>
		private ButtonTargetDto? ToOutputHat(ButtonTarget target) =>
			target is OutputHatBinding hat ? new OutputHatTargetDto { Output = Output(hat), Hat = hat.HatNumber, Direction = hat.Direction } : null;

		/// <inheritdoc cref="ToOutputHat"/>
		private MacroActionDto? ToHatStep(Macros.TargetAction step) => step switch
		{
			{ Target: OutputHatBinding hat, Down: true } => new PressHatDto { Output = Output(hat), Hat = hat.HatNumber, Direction = hat.Direction },
			{ Target: OutputHatBinding hat } => new ReleaseHatDto { Output = Output(hat), Hat = hat.HatNumber, Direction = hat.Direction },
			_ => null,
		};

		private string Output(OutputHatBinding hat)
		{
			_UsedOutputHats.Add(hat);
			return Output(hat.OutputDeviceId);
		}

		/// <summary>Declared and connected devices can have more hats than the routes use, never less. A script has no names for them.</summary>
		private OutputDto WithHats(OutputDto output, uint deviceId)
		{
			var count = _UsedOutputHats.Where(hat => hat.OutputDeviceId == deviceId).Select(static hat => hat.HatNumber).DefaultIfEmpty().Max();
			if (DeclaredOutputDevices.TryGet(deviceId, out var declared))
			{
				count = Math.Max(count, (int)declared.HatCount);
			}

			foreach (var connected in source.ConnectedOutputs.OrEmpty().Where(device => device.DeviceId == deviceId))
			{
				count = Math.Max(count, (int)connected.HatCount);
			}

			return count > 0 ? output with { HatCount = count } : output;
		}
	}
}
