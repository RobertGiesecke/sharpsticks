namespace SharpSticks.InputAbstractions;

public sealed record ButtonBinding(int DeviceId, int ButtonNumber) : InputBinding(DeviceId),
	IButtonSource,
	IMergeableObject<ButtonBinding>
{
	public void FillDevices(ICollection<int> deviceIds) => deviceIds.Add(DeviceId);

	public ButtonBinding Merge(MergeObjectContext context) => this;
}