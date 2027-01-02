namespace SharpSticks.InputAbstractions;

/// <summary>A runtime modifier that brings a second input into its route, which goes on with the one of the two that is still there.</summary>
internal interface ITwoInputsRuntimeModifier
{
	/// <summary>Null if there is none after all.</summary>
	AxisSourceSlot? SecondInput { get; }
}
