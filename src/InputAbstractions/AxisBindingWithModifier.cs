namespace SharpSticks.InputAbstractions;

/// <summary>
/// The value of an axis in place of what comes in, with a modifier of its own. Any <see cref="IAxisSource"/> works,
/// also one that is calculated. Without a modifier it makes such a source usable where a modifier is asked for,
/// such as a lever of a blended curve.
/// </summary>
public sealed record AxisBindingWithModifier : IAxisModifier, IMergeableObject<AxisBindingWithModifier>, IComposedAxisModifier
{
	public required IAxisSource SourceAxis { get; init; }
	public required IAxisModifier? Modifier { get; init; }

	ImmutableArray<IAxisModifier?> IComposedAxisModifier.InnerModifiers => [Modifier];

	IRuntimeAxisModifier IModifier<IRuntimeAxisModifier>.CreateModifierRuntimeContext<TInputDevice>(
		IRuntimeContext<TInputDevice> context)
	{
		var slot = context.RegisterAxisSource(SourceAxis);
		return Modifier?.CreateModifierRuntimeContext(context) switch
		{
			null => new PlainReader(slot),
			IContinuousRuntimeModifier and IRuntimeAxisModifier modifier => new ContinuousAxisValueReader(SourceAxis, slot, modifier),
			var modifier => new AxisValueReader(SourceAxis, slot, modifier),
		};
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

	// The modifier goes on moving while the axis stands still, so the runtime must keep ticking.
	private sealed class ContinuousAxisValueReader(IAxisSource source, AxisSourceSlot slot, IRuntimeAxisModifier modifier)
		: AxisValueReader(source, slot, modifier), IContinuousRuntimeModifier;

	private class AxisValueReader(IAxisSource source, AxisSourceSlot slot, IRuntimeAxisModifier modifier)
		: IRuntimeAxisModifier, ISuspendableRuntimeModifier, IBlendingRuntimeModifier, IHandsOverState
	{
		private readonly IAxisSource _Source = source;
		private readonly IRuntimeAxisModifier _Modifier = modifier;

		public double? Blend => (_Modifier as IBlendingRuntimeModifier)?.Blend;

		public void SkipInactiveTime(long elapsedTicks) => (_Modifier as ISuspendableRuntimeModifier)?.SkipInactiveTime(elapsedTicks);

		// What is held belongs to the axis that it came from.
		public void TakeStateOf(IRuntimeAxisModifier previous)
		{
			if (previous is AxisValueReader other && ModifierHandover.IsSameInput(_Source, other._Source))
			{
				ModifierHandover.TakeState(_Modifier, other._Modifier);
			}
		}

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update) =>
			_Modifier.Apply(frame.GetAxisValue(slot), frame, applyMode);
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