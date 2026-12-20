namespace SharpSticks.InputAbstractions;

public interface IBoundRoute : IConfigurableRoute, IMergeableObject
{
	/// <summary>The route's input: an <see cref="IAxisSource"/> or <see cref="IButtonSource"/>.</summary>
	IFillDevices InputSource { get; }
}