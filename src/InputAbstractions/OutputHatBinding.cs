namespace SharpSticks.InputAbstractions;

/// <summary>
/// One direction of a hat of an output device, as the target of a route or in a macro. What is held on one hat counts together:
/// up and right give up-right, and opposite directions give nothing.
/// </summary>
/// <param name="OutputDeviceId">The number of the output device, from 1.</param>
/// <param name="HatNumber">From 1 to <see cref="HatStates.MaxHats"/>.</param>
/// <param name="Direction">Where the hat is pushed while this is held.</param>
public sealed record OutputHatBinding(uint OutputDeviceId, int HatNumber, HatDirection Direction) : ButtonTarget<OutputHatBinding>
{
	internal override bool IsOfExtension => false;

	public override IButtonStateSink CreateRuntimeSink(IButtonSinkContext context) => context.CreateOutputHatSink(this);

	protected override OutputHatBinding Merge(MergeObjectContext context) => this;
}
