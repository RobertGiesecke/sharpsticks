namespace SharpSticks.InputAbstractions;

internal sealed record MergeAxesModifier : IAxisModifier,
	IMergeableObject<MergeAxesModifier>,
	IComposedAxisModifier
{
	internal IAxisSource Second { get; private init; }
	private readonly double _SecondScale;
	private readonly double _SecondOffset;
	internal IAxisModifier? SecondModifier { get; private init; }
	internal IAxisModifier? FirstModifier { get; private init; }
	private readonly MergeMode _Mode;

	/// <summary>What the two go through together. Kept here and not as a step after this one, so that the route can still be told apart as a merged one.</summary>
	internal IAxisModifier? OutputModifier { get; init; }

	ImmutableArray<IAxisModifier?> IComposedAxisModifier.InnerModifiers => [FirstModifier, SecondModifier, OutputModifier];

	internal double SecondScale => _SecondScale;
	internal double SecondOffset => _SecondOffset;
	internal MergeMode Mode => _Mode;

	public MergeAxesModifier(
		IAxisSource second,
		double secondScale,
		double secondOffset,
		IAxisModifier? secondModifier,
		IAxisModifier? firstModifier,
		MergeMode mode)
	{
		Second = second;
		_SecondScale = secondScale;
		_SecondOffset = secondOffset;
		SecondModifier = secondModifier;
		FirstModifier = firstModifier;
		_Mode = mode;
	}

	public void FillDevices(ICollection<int> deviceIds)
	{
		Second.FillDevices(deviceIds);
		SecondModifier?.FillDevices(deviceIds);
		FirstModifier?.FillDevices(deviceIds);
		OutputModifier?.FillDevices(deviceIds);
	}

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice
	{
		if (OutputModifier is { } output)
		{
			return new ModifierChain { Steps = [this with { OutputModifier = null }, output] }.CreateModifierRuntimeContext(context);
		}

		var slot = context.RegisterAxisSource(Second);
		var second = SecondModifier?.CreateModifierRuntimeContext(context);
		var first = FirstModifier?.CreateModifierRuntimeContext(context);
		return first is IContinuousRuntimeModifier || second is IContinuousRuntimeModifier
			? new ContinuousRuntimeModifier(Second, slot, _SecondScale, _SecondOffset, second, first, _Mode)
			: new RuntimeModifier(Second, slot, _SecondScale, _SecondOffset, second, first, _Mode);
	}

	// One of the two goes on moving while the inputs stand still, so the runtime must keep ticking.
	private sealed class ContinuousRuntimeModifier(
		IAxisSource secondSource,
		AxisSourceSlot secondSlot,
		double secondScale,
		double secondOffset,
		IRuntimeAxisModifier? secondModifier,
		IRuntimeAxisModifier? firstModifier,
		MergeMode mode) : RuntimeModifier(secondSource, secondSlot, secondScale, secondOffset, secondModifier, firstModifier, mode),
		IContinuousRuntimeModifier;

	private class RuntimeModifier(
		IAxisSource secondSource,
		AxisSourceSlot secondSlot,
		double secondScale,
		double secondOffset,
		IRuntimeAxisModifier? secondModifier,
		IRuntimeAxisModifier? firstModifier,
		MergeMode mode) : IRuntimeAxisModifier, ISuspendableRuntimeModifier, IBlendingRuntimeModifier, IHandsOverState, ITwoInputsRuntimeModifier
	{
		public AxisSourceSlot? SecondInput => secondSlot;

		private readonly IAxisSource _SecondSource = secondSource;
		private readonly IRuntimeAxisModifier? _FirstModifier = firstModifier;
		private readonly IRuntimeAxisModifier? _SecondModifier = secondModifier;

		// Of the first input, like the raw and normalized values of the route.
		public double? Blend => (_FirstModifier as IBlendingRuntimeModifier)?.Blend;

		public void SkipInactiveTime(long elapsedTicks)
		{
			(_FirstModifier as ISuspendableRuntimeModifier)?.SkipInactiveTime(elapsedTicks);
			(_SecondModifier as ISuspendableRuntimeModifier)?.SkipInactiveTime(elapsedTicks);
		}

		public void TakeStateOf(IRuntimeAxisModifier previous)
		{
			if (previous is not RuntimeModifier other)
			{
				return;
			}

			ModifierHandover.TakeState(_FirstModifier, other._FirstModifier);
			// The route has only told that its first input is the same one.
			if (ModifierHandover.IsSameInput(_SecondSource, other._SecondSource))
			{
				ModifierHandover.TakeState(_SecondModifier, other._SecondModifier);
			}
		}

		// No state of its own, but the child modifiers may be stateful — so
		// the mode is forwarded to every child evaluation.
		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
		{
			var first = _FirstModifier is { } fm ? fm.Apply(input, frame, applyMode) : input;

			// An unavailable source reads 0, so it contributes just the offset.
			var second = frame.GetAxisValue(secondSlot) * secondScale + secondOffset;
			if (_SecondModifier is { } sm)
			{
				second = sm.Apply(second, frame, applyMode);
			}

			return MergeMath.Combine(mode, first, second);
		}
	}

	public MergeAxesModifier Merge(MergeObjectContext context)
	{
		var hasChanged = false;
		var x1 = FirstModifier?.MergeOrGet(context, ref hasChanged);
		var x2 = SecondModifier?.MergeOrGet(context, ref hasChanged);
		var x3 = Second.MergeOrGet(context, ref hasChanged);
		var x4 = OutputModifier?.MergeOrGet(context, ref hasChanged);

		return !hasChanged
			? this
			: this with
			{
				FirstModifier = x1,
				SecondModifier = x2,
				Second = x3,
				OutputModifier = x4,
			};
	}
}