namespace SharpSticks.OutputAbstractions;

public static partial class RuntimeBuilder
{
	private static SettingsSource? StartSettings<TInputDevice, TOutputDevice>(in BuildOptions<TInputDevice, TOutputDevice> options, IReadOnlyList<Layer> layers, LayerRoutingTable table)
		where TInputDevice : JoystickDevice
		where TOutputDevice : OutputDevice
	{
		var start = options.SettingsStart;
		foreach (var layer in layers)
		{
			start ??= layer.Settings.FirstOrDefault()?.Start;
		}

		return start?.Invoke(new() { Defaults = options.Defaults, ThisPc = options.DefaultsOfThisPc, Layers = [..layers], Ancestries = table.Ancestries });
	}
}
