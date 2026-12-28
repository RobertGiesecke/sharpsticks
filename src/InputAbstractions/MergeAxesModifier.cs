namespace SharpSticks.InputAbstractions;

internal sealed record MergeAxesModifier : IAxisModifier,
	IMergeableObject<MergeAxesModifier>
{
	internal IAxisSource Second { get; private init; }
	private readonly double _SecondScale;
	private readonly double _SecondOffset;
	internal IAxisModifier? SecondModifier { get; private init; }
	internal IAxisModifier? FirstModifier { get; private init; }
	private readonly MergeMode _Mode;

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
	}

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice =>
		new RuntimeModifier(
			context.RegisterAxisSource(Second),
			_SecondScale,
			_SecondOffset,
			SecondModifier?.CreateModifierRuntimeContext(context),
			FirstModifier?.CreateModifierRuntimeContext(context),
			_Mode);

	private sealed class RuntimeModifier(
		AxisSourceSlot secondSlot,
		double secondScale,
		double secondOffset,
		IRuntimeAxisModifier? secondModifier,
		IRuntimeAxisModifier? firstModifier,
		MergeMode mode) : IRuntimeAxisModifier, IBlendingRuntimeModifier
	{
		// Of the first input, like the raw and normalized values of the route.
		public double? Blend => (firstModifier as IBlendingRuntimeModifier)?.Blend;

		// No state of its own, but the child modifiers may be stateful — so
		// the mode is forwarded to every child evaluation.
		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
		{
			var first = firstModifier is { } fm ? fm.Apply(input, frame, applyMode) : input;

			// An unavailable source reads 0, so it contributes just the offset.
			var second = frame.GetAxisValue(secondSlot) * secondScale + secondOffset;
			if (secondModifier is { } sm)
			{
				second = sm.Apply(second, frame, applyMode);
			}

			return mode switch
			{
				MergeMode.Sum => first + second,
				MergeMode.Average => (first + second) * 0.5,
				MergeMode.Min => Math.Min(first, second),
				MergeMode.Max => Math.Max(first, second),
				MergeMode.Multiply => first * second,
				_ => first + second,
			};
		}
	}

	public MergeAxesModifier Merge(MergeObjectContext context)
	{
		var hasChanged = false;
		var x1 = FirstModifier?.MergeOrGet(context, ref hasChanged);
		var x2 = SecondModifier?.MergeOrGet(context, ref hasChanged);
		var x3 = Second.MergeOrGet(context, ref hasChanged);

		return !hasChanged
			? this
			: this with
			{
				FirstModifier = x1,
				SecondModifier = x2,
				Second = x3,
			};
	}
}