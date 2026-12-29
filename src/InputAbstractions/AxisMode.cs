namespace SharpSticks.InputAbstractions;

/// <summary>The range in which an axis is read.</summary>
public enum AxisMode
{
	/// <summary>From -1 to 1, with 0 in the middle: a stick, a twist, a rudder.</summary>
	Signed,

	/// <summary>From 0 to 1, with 0 at the start of the travel: a throttle, a brake lever.</summary>
	Unsigned,
}