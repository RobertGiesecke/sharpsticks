using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Which buttons were on before somebody was asked to press one, by what the page shows of the devices all the time. The app opens
/// them anew for each question, and some say nothing then until they have something to report
/// (<see cref="InputAbstractions.JoystickDevice.StartsSilent"/>).
/// </summary>
public sealed class PressedBefore(LiveValues values)
{
	private readonly HashSet<string> _On = [];
	private readonly HashSet<string> _Known = new(ProfileIds.Comparer);

	/// <summary>Before is now.</summary>
	public void Look()
	{
		_On.Clear();
		_Known.Clear();
		_Known.UnionWith(values.Controls.DeviceIds.Where(values.Controls.HasReported));
		_On.UnionWith(values.Controls.All.Where(static control => control is { Button: not null, Value: not null and not 0.0 } or { IsPushedTo: true }).Select(static control => control.Key));
	}

	/// <returns>Null if nobody knows.</returns>
	public bool? WasOn(ConnectedDevice device, RuntimeControl control)
	{
		if (values.Work is not { Document.Devices: { } devices } work || GroupAsking.InputOf(control) is not { } input
		    || devices.Keys.FirstOrDefault(alias => DevicesView.Of(work).Current(alias) is { } current && ListenClient.IsSame(current, device)) is not { } alias
		    || !_Known.Contains(alias))
		{
			return null;
		}

		return values.Controls.Of(ControlsModel.DeviceGroup(alias), InputNames.Word(input)) is { } live ? _On.Contains(live.Key) : null;
	}
}
