namespace SharpSticks.InputAbstractions;

public interface IRuntimeButtonModifier
{
	bool? Apply(bool input, InputFrame frame);
}