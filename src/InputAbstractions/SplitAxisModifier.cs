namespace SharpSticks.InputAbstractions;

/// <summary>What one half of a <see cref="SplitAxisRoute"/> does with the whole input. It is between the route and the modifier of the half.</summary>
internal sealed record SplitAxisModifier : IAxisModifier, IMergeableObject<SplitAxisModifier>, IComposedAxisModifier
{
	// Only to know whether its device is there. The value comes from the route.
	private readonly IAxisSource? _Source;
	private readonly IAxisModifier? _Inner;
	private readonly double? _SplitAt;
	private readonly double _Gap;
	private readonly SplitTravel _Travel;
	private readonly bool _Invert;
	private readonly bool _IsUpper;
	private readonly string? _Id;

	ImmutableArray<IAxisModifier?> IComposedAxisModifier.InnerModifiers => [_Inner];

	public SplitAxisModifier(IAxisSource source, SplitAxisOptions options, SplitHalfOptions half, bool isUpper)
	{
		_Source = source;
		_Inner = half.Modifier;
		(_SplitAt, _Gap, _Travel, _Invert, _IsUpper, _Id) = (options.SplitAt, options.Gap, options.Travel, half.Invert, isUpper, options.Id);
	}

	/// <summary>Only the numbers, for <see cref="CurveTuning.TryTune"/>. Both halves take them.</summary>
	public SplitAxisModifier(double? splitAt, double gap) => (_SplitAt, _Gap) = (splitAt, gap);

	public void FillDevices(ICollection<int> deviceIds) => _Inner?.FillDevices(deviceIds);

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice
	{
		var source = _Source ?? throw new InvalidOperationException("These are only the numbers of a split axis.");
		var slot = context.RegisterAxisSource(source);
		var inner = _Inner?.CreateModifierRuntimeContext(context);
		var half = new HalfOf(_IsUpper, AxisArithmetic.Lowest(source), SplitMath.OutputOf(_Travel, _Invert));
		var modifier = inner is IContinuousRuntimeModifier
			? new ContinuousRuntimeModifier(slot, inner, half, this)
			: new RuntimeModifier(slot, inner, half, this);
		if (_Id is { } id)
		{
			context.LiveTuning?.Add(id, modifier);
		}

		return modifier;
	}

	public SplitAxisModifier Merge(MergeObjectContext context)
	{
		var hasChanged = false;
		var source = _Source?.MergeOrGet(context, ref hasChanged);
		var inner = _Inner?.MergeOrGet(context, ref hasChanged);
		return hasChanged ? new(this, source, inner) : this;
	}

	private SplitAxisModifier(SplitAxisModifier original, IAxisSource? source, IAxisModifier? inner) : this(original) =>
		(_Source, _Inner) = (source, inner);

	private readonly record struct HalfOf(bool IsUpper, double Lowest, (double Scale, double Offset) Output);

	/// <summary>Where the half begins and ends, as <see cref="SplitMath.LineOf"/> says.</summary>
	private sealed record Line(double Scale, double Offset);

	// What is kept is in the modifier of the half, so there is nothing here that a peek could change.
	private class RuntimeModifier(AxisSourceSlot slot, IRuntimeAxisModifier? inner, HalfOf half, SplitAxisModifier settings)
		: IRuntimeAxisModifier, ISuspendableRuntimeModifier, IBlendingRuntimeModifier, IHandsOverState, ISteppedRuntimeModifier, ILettingGoRuntimeModifier, ITunableModifier
	{
		private readonly IRuntimeAxisModifier? _Inner = inner;
		private readonly bool _IsUpper = half.IsUpper;
		private readonly double _Lowest = half.Lowest;
		private readonly double _OutputScale = half.Output.Scale;
		private readonly double _OutputOffset = half.Output.Offset;
		private Line _Line = LineOf(half.IsUpper, half.Lowest, settings) ?? new(0.0, 0.0);

		public double? Blend => (_Inner as IBlendingRuntimeModifier)?.Blend;

		StepRecorder? ISteppedRuntimeModifier.Steps => (_Inner as ISteppedRuntimeModifier)?.Steps;

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
		{
			var line = _Line;
			// A lost axis reads where it rests, and that can be at the end of a half. Nobody has pushed it there.
			var pushed = frame.IsAxisLost(slot) ? 0.0 : Math.Clamp(input * line.Scale + line.Offset, 0.0, 1.0);
			if (_Inner is { } modifier)
			{
				pushed = modifier.Apply(pushed, frame, applyMode);
			}

			return pushed * _OutputScale + _OutputOffset;
		}

		public void SkipInactiveTime(long elapsedTicks) => (_Inner as ISuspendableRuntimeModifier)?.SkipInactiveTime(elapsedTicks);

		public void LetGo() => (_Inner as ILettingGoRuntimeModifier)?.LetGo();

		public void TakeStateOf(IRuntimeAxisModifier previous)
		{
			// If the two halves have swapped their outputs, what the other one holds says nothing about this one.
			if (previous is RuntimeModifier other && other._IsUpper == _IsUpper)
			{
				ModifierHandover.TakeState(_Inner, other._Inner);
			}
		}

		public object? Prepare(IAxisModifier parameters) => parameters is SplitAxisModifier numbers ? LineOf(_IsUpper, _Lowest, numbers) : null;

		public void Take(object prepared) => _Line = (Line)prepared;

		private static Line? LineOf(bool isUpper, double lowest, SplitAxisModifier numbers) =>
			SplitMath.LineOf(isUpper, lowest, numbers._SplitAt, numbers._Gap) is var (scale, offset) ? new(scale, offset) : null;
	}

	// The modifier goes on moving while the input stands still, so the runtime must keep ticking.
	private sealed class ContinuousRuntimeModifier(AxisSourceSlot slot, IRuntimeAxisModifier? inner, HalfOf half, SplitAxisModifier settings)
		: RuntimeModifier(slot, inner, half, settings), IContinuousRuntimeModifier;
}
