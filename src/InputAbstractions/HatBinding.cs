namespace SharpSticks.InputAbstractions;

/// <summary>
/// One direction of a hat switch as a button. Up, right, down and left are also pressed on the two diagonals beside them;
/// a diagonal is pressed only there.
/// </summary>
/// <param name="DeviceId">The joystick.</param>
/// <param name="HatNumber">From 1 to <see cref="HatStates.MaxHats"/>.</param>
/// <param name="Direction">Which direction counts as pressed.</param>
public sealed record HatBinding(int DeviceId, int HatNumber, HatDirection Direction) : InputBinding(DeviceId),
	IButtonSource,
	IMergeableObject<HatBinding>
{
	public void FillDevices(ICollection<int> deviceIds) => deviceIds.Add(DeviceId);

	public HatBinding Merge(MergeObjectContext context) => this;
}
