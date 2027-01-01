namespace SharpSticks.InputAbstractions;

/// <summary>A value among the inputs of an <see cref="AxisSimulator"/>. It gives the number that the simulator was told, in its own unit.</summary>
public sealed record SimulatedValue(IComputedValueSource Source) : IAxisSource
{
	public void FillDevices(ICollection<int> deviceIds) => Source.FillDevices(deviceIds);
}
