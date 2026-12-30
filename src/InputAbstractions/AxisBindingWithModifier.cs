namespace SharpSticks.InputAbstractions;

/// <summary>
/// The value of an axis in place of what comes in, with a modifier of its own. Any <see cref="IAxisSource"/> works,
/// also one that is calculated. Without a modifier it makes such a source usable where a modifier is asked for,
/// such as a lever of a blended curve.
/// </summary>
public sealed record AxisBindingWithModifier : IAxisModifier, IMergeableObject<AxisBindingWithModifier>
{
	public required IAxisSource SourceAxis { get; init; }
	public required IAxisModifier? Modifier { get; init; }

	IRuntimeAxisModifier IModifier<IRuntimeAxisModifier>.CreateModifierRuntimeContext<TInputDevice>(
		IRuntimeContext<TInputDevice> context)
	{
		var slot = context.RegisterAxisSource(SourceAxis);
		return Modifier is null
			? new PlainReader(slot)
			: new AxisValueReader(slot, Modifier.CreateModifierRuntimeContext(context));
	}

	void IFillDevices.FillDevices(ICollection<int> deviceIds)
	{
		SourceAxis.FillDevices(deviceIds);
		Modifier?.FillDevices(deviceIds);
	}

	private sealed class PlainReader(AxisSourceSlot slot) : IRuntimeAxisModifier
	{
		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update) => frame.GetAxisValue(slot);
	}

	private sealed class AxisValueReader(AxisSourceSlot slot, IRuntimeAxisModifier modifier) : IRuntimeAxisModifier, IBlendingRuntimeModifier
	{
		public double? Blend => (modifier as IBlendingRuntimeModifier)?.Blend;

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update) =>
			modifier.Apply(frame.GetAxisValue(slot), frame, applyMode);
	}

	public AxisBindingWithModifier Merge(MergeObjectContext context)
	{
		var hasChanges = false;
		var x1 = this.SourceAxis.MergeOrGet(context, ref hasChanges);
		var x2 = Modifier?.MergeOrGet(context, ref hasChanges);

		return !hasChanges
			? this
			// ReSharper disable once WithExpressionModifiesAllMembers
			: this with
			{
				SourceAxis = x1,
				Modifier = x2,
			};
	}
}