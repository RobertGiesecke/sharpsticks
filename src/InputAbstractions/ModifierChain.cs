namespace SharpSticks.InputAbstractions;

/// <summary>
/// Several modifiers one after the other: each one gets what the one before it gives. It can stand wherever a modifier
/// can, also inside another one, and every modifier can be a step. <see cref="ModifierChainExtensions.Then"/> makes one.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is limited between two steps: a curve with a <see cref="AxisCurve.Max"/> above 1 gives the next step more
/// than 1. Only what reaches the output is limited, as with a single modifier.
/// </para>
/// <para>
/// A step that doesn't look at its input, such as an <see cref="AxisBinding"/>, makes the steps before it pointless.
/// </para>
/// <para>
/// When the runtime is built, a chain with one step becomes that step, and the steps of a chain inside a chain become
/// steps of the outer one. Without a step, the input stays as it is.
/// </para>
/// </remarks>
public sealed record ModifierChain : IAxisModifier, IMergeableObject<ModifierChain>
{
	/// <summary>In the order in which they apply.</summary>
	public required ImmutableArray<IAxisModifier> Steps { get; init; }

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice
	{
		using var steps = new PooledList<IRuntimeAxisModifier>();
		AddTo(steps, context);
		return steps.Count switch
		{
			0 => UnchangedRuntimeModifier.Instance,
			1 => steps[0],
			_ when HasContinuous(steps) => new ContinuousRuntimeModifier([..steps.Span]),
			_ => new RuntimeModifier([..steps.Span]),
		};
	}

	private void AddTo<TInputDevice>(PooledList<IRuntimeAxisModifier> steps, IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice
	{
		if (Steps.IsDefault)
		{
			return;
		}

		foreach (var step in Steps)
		{
			if (step is ModifierChain inner)
			{
				inner.AddTo(steps, context);
			}
			else
			{
				steps.Add(step.CreateModifierRuntimeContext(context));
			}
		}
	}

	/// <summary>The steps as they are built, so without chains among them. A modifier that is no chain is one step, and none is no step.</summary>
	internal static void AddSteps(IAxisModifier? modifier, PooledList<IAxisModifier> steps)
	{
		if (modifier is not ModifierChain chain)
		{
			if (modifier is not null)
			{
				steps.Add(modifier);
			}

			return;
		}

		if (chain.Steps.IsDefault)
		{
			return;
		}

		foreach (var step in chain.Steps)
		{
			AddSteps(step, steps);
		}
	}

	private static bool HasContinuous(PooledList<IRuntimeAxisModifier> steps)
	{
		foreach (var step in steps.Span)
		{
			if (step is IContinuousRuntimeModifier)
			{
				return true;
			}
		}

		return false;
	}

	public void FillDevices(ICollection<int> deviceIds)
	{
		if (Steps.IsDefault)
		{
			return;
		}

		foreach (var step in Steps)
		{
			step.FillDevices(deviceIds);
		}
	}

	public ModifierChain Merge(MergeObjectContext context)
	{
		var hasChanged = false;
		// The same step twice in a row is no mistake.
		var steps = Steps.MergeOrGetAll(context, ref hasChanged);
		return hasChanged ? this with { Steps = steps } : this;
	}

	// The array itself only compares as equal if it is the same one.
	public bool Equals(ModifierChain? other) =>
		ReferenceEquals(this, other)
		|| other is not null && (Steps.IsDefault || other.Steps.IsDefault ? Steps.IsDefault == other.Steps.IsDefault : Steps.SequenceEqual(other.Steps));

	public override int GetHashCode()
	{
		var hash = new HashCode();
		if (!Steps.IsDefault)
		{
			foreach (var step in Steps)
			{
				hash.Add(step);
			}
		}

		return hash.ToHashCode();
	}

	private sealed class UnchangedRuntimeModifier : IRuntimeAxisModifier
	{
		public static UnchangedRuntimeModifier Instance { get; } = new();

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update) => input;
	}

	// What the steps keep is in the steps, so there is nothing here that a peek could change.
	private class RuntimeModifier(IRuntimeAxisModifier[] steps) : IRuntimeAxisModifier, ISuspendableRuntimeModifier, IBlendingRuntimeModifier, IHandsOverState, ISteppedRuntimeModifier, ILettingGoRuntimeModifier, ITwoInputsRuntimeModifier
	{
		private readonly IRuntimeAxisModifier[] _Steps = steps;
		private StepRecorder? _Recorder;
		private readonly IBlendingRuntimeModifier? _Blending = OnlyBlending(steps);

		/// <summary>Null as well if several steps can blend: nobody could tell whose share it is.</summary>
		public double? Blend => _Blending?.Blend;

		StepRecorder? ISteppedRuntimeModifier.Steps => _Recorder ??= new(_Steps);

		// Merged axes are always the first step, in front of what both go through.
		AxisSourceSlot? ITwoInputsRuntimeModifier.SecondInput => (_Steps[0] as ITwoInputsRuntimeModifier)?.SecondInput;

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
		{
			if (_Recorder is { IsOn: true } && applyMode == ApplyMode.Update)
			{
				return _Recorder.Apply(input, frame, applyMode);
			}

			var value = input;
			foreach (var step in _Steps)
			{
				value = step.Apply(value, frame, applyMode);
			}

			return value;
		}

		public void SkipInactiveTime(long elapsedTicks)
		{
			foreach (var step in _Steps)
			{
				if (step is ISuspendableRuntimeModifier suspendable)
				{
					suspendable.SkipInactiveTime(elapsedTicks);
				}
			}
		}

		public void LetGo()
		{
			foreach (var step in _Steps)
			{
				(step as ILettingGoRuntimeModifier)?.LetGo();
			}
		}

		public void TakeStateOf(IRuntimeAxisModifier previous)
		{
			if (previous is not RuntimeModifier other || other._Steps.Length != _Steps.Length)
			{
				return;
			}

			for (var index = 0; index < _Steps.Length; index++)
			{
				ModifierHandover.TakeState(_Steps[index], other._Steps[index]);
			}
		}

		private static IBlendingRuntimeModifier? OnlyBlending(IRuntimeAxisModifier[] steps)
		{
			IBlendingRuntimeModifier? found = null;
			foreach (var step in steps)
			{
				if (step is not IBlendingRuntimeModifier blending)
				{
					continue;
				}

				if (found is not null)
				{
					return null;
				}

				found = blending;
			}

			return found;
		}
	}

	// A step goes on moving while the input stands still, so the runtime must keep ticking.
	private sealed class ContinuousRuntimeModifier(IRuntimeAxisModifier[] steps) : RuntimeModifier(steps), IContinuousRuntimeModifier;
}

public static class ModifierChainExtensions
{
	/// <summary>
	/// First this modifier, then the next one with what this one gives, as in <c>curve.Then(blend).Then(other)</c>. A chain
	/// gets one more step. A chain as <paramref name="next"/> stays together as one step, and works the same.
	/// </summary>
	public static ModifierChain Then(this IAxisModifier first, IAxisModifier next) => first is ModifierChain { Steps.IsDefault: false } chain
		? chain with { Steps = chain.Steps.Add(next) }
		: new() { Steps = [first, next] };

}