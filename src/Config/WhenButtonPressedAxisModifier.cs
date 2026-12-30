namespace SharpSticks.Config;

public enum WhenButtonPressedStateful
{
	None,
	WhenPressed,
	WhenNotPressed,
	Both,
}

public sealed record WhenButtonPressedAxisModifier :
	IAxisModifier,
	IMergeableObject<WhenButtonPressedAxisModifier>,
	IComposedAxisModifier
{
	public required ImmutableArray<IButtonSource> Buttons { get; init; }
	public IAxisModifier? WhenPressed { get; init; }
	public IAxisModifier? WhenNotPressed { get; init; }

	ImmutableArray<IAxisModifier?> IComposedAxisModifier.InnerModifiers => [WhenPressed, WhenNotPressed];

	// Controls which branch(es) integrate input deltas so toggling the
	// modifier buttons doesn't make the output jump. The output is held
	// continuous while the chosen branch is active; switching out of a
	// stateful branch drops the latched state.
	public WhenButtonPressedStateful Stateful { get; init; } = WhenButtonPressedStateful.None;

	// A branch goes on moving while the input stands still, so the runtime must keep ticking.
	private sealed record ContinuousRuntimeModifier<TInputDevice> : RuntimeModifier<TInputDevice>, IContinuousRuntimeModifier
		where TInputDevice : JoystickDevice
	{
		public ContinuousRuntimeModifier(
			IRuntimeContext<TInputDevice> context, WhenButtonPressedAxisModifier source, IRuntimeAxisModifier? whenPressed, IRuntimeAxisModifier? whenNotPressed)
			: base(context, source, whenPressed, whenNotPressed)
		{
		}
	}

	private record RuntimeModifier<TInputDevice> :
		StatefulRuntimeInputModifier<double, RuntimeModifier<TInputDevice>.BranchState>,
		IRuntimeAxisModifier,
		ISuspendableRuntimeModifier,
		IBlendingRuntimeModifier,
		IHandsOverState
		where TInputDevice : JoystickDevice
	{
		internal struct BranchState
		{
			public bool HasPrevious;
			public double LastInput;
			public double LastOutput;
			public double LastBranchOutput;
			public IRuntimeAxisModifier? LastActive;
		}

		private readonly IRuntimeAxisModifier? _WhenPressed;
		private readonly IRuntimeAxisModifier? _WhenNotPressed;
		private readonly ImmutableArray<ButtonSourceSlot> _Buttons;
		private readonly WhenButtonPressedStateful _Stateful;

		public RuntimeModifier(
			IRuntimeContext<TInputDevice> context, WhenButtonPressedAxisModifier source, IRuntimeAxisModifier? whenPressed, IRuntimeAxisModifier? whenNotPressed)
		{
			_WhenPressed = whenPressed;
			_WhenNotPressed = whenNotPressed;
			_Stateful = source.Stateful;
			_Buttons = [..source.Buttons.Select(context.RegisterButtonSource)];
		}

		public double? Blend => (State.LastActive as IBlendingRuntimeModifier)?.Blend;

		public void TakeStateOf(IRuntimeAxisModifier previous)
		{
			if (previous is not RuntimeModifier<TInputDevice> other)
			{
				return;
			}

			ref var state = ref ChangeableState;
			state = other.State;
			// The branch of this one, not the one that belongs to the old runtime.
			state.LastActive = state.LastActive is { } active && ReferenceEquals(active, other._WhenPressed) ? _WhenPressed : _WhenNotPressed;
			ModifierHandover.TakeState(_WhenPressed, other._WhenPressed);
			ModifierHandover.TakeState(_WhenNotPressed, other._WhenNotPressed);
		}

		public void SkipInactiveTime(long elapsedTicks)
		{
			if (_WhenPressed is ISuspendableRuntimeModifier pressed)
			{
				pressed.SkipInactiveTime(elapsedTicks);
			}

			if (_WhenNotPressed is ISuspendableRuntimeModifier notPressed)
			{
				notPressed.SkipInactiveTime(elapsedTicks);
			}
		}

		protected override double Apply(double input, InputFrame frame, ref BranchState state, ApplyMode mode)
		{
			var isPressed = IsAnyButtonPressed(frame);
			var active = isPressed && _WhenPressed is not null ? _WhenPressed : _WhenNotPressed;
			var atInput = ApplyActive(active, input, frame, mode);

			var statefulNow = _Stateful switch
			{
				WhenButtonPressedStateful.Both => true,
				WhenButtonPressedStateful.WhenPressed => isPressed && _WhenPressed is not null,
				WhenButtonPressedStateful.WhenNotPressed => !isPressed || _WhenPressed is null,
				_ => false,
			};

			double output;
			if (statefulNow && state.HasPrevious)
			{
				// Integrate branch-output deltas onto the previous output.
				// The subtrahend is where the active branch "was" last frame:
				// - same branch: its actual previous output, so the branch's
				//   own evolution (e.g. a stateful child's fade toward its
				//   normal curve) flows through unchanged;
				// - branch just switched: probe the now-active branch at the
				//   previous input — as a Peek, so a stateful child is not
				//   mutated twice per frame — which holds the output where
				//   it was. Only further input changes move it, evaluated
				//   against the now-active curve.
				var previousBranchOutput = ReferenceEquals(active, state.LastActive)
					? state.LastBranchOutput
					: ApplyActive(active, state.LastInput, frame, ApplyMode.Peek);
				output = state.LastOutput + (atInput - previousBranchOutput);
			}
			else
			{
				output = atInput;
			}

			// Track every frame, not just stateful ones, so the next entry
			// into a stateful branch can seed from the actual previous output.
			state.LastActive = active;
			state.LastBranchOutput = atInput;
			state.LastInput = input;
			state.LastOutput = output;
			state.HasPrevious = true;

			return output;
		}

		private bool IsAnyButtonPressed(InputFrame frame)
		{
			// An unavailable button reads as released, like a missing device did before.
			foreach (var button in _Buttons)
			{
				if (frame.IsButtonPressed(button))
				{
					return true;
				}
			}

			return false;
		}

		private static double ApplyActive(
			IRuntimeAxisModifier? modifier,
			double input,
			InputFrame frame,
			ApplyMode mode) =>
			modifier?.Apply(input, frame, mode) ?? input;
	}

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice
	{
		var whenPressed = WhenPressed?.CreateModifierRuntimeContext(context);
		var whenNotPressed = WhenNotPressed?.CreateModifierRuntimeContext(context);
		return whenPressed is IContinuousRuntimeModifier || whenNotPressed is IContinuousRuntimeModifier
			? new ContinuousRuntimeModifier<TInputDevice>(context, this, whenPressed, whenNotPressed)
			: new RuntimeModifier<TInputDevice>(context, this, whenPressed, whenNotPressed);
	}

	public void FillDevices(ICollection<int> deviceIds)
	{
		foreach (var button in Buttons)
		{
			button.FillDevices(deviceIds);
		}

		WhenPressed?.FillDevices(deviceIds);
		WhenNotPressed?.FillDevices(deviceIds);
	}

	public WhenButtonPressedAxisModifier Merge(MergeObjectContext context)
	{
		var hasChanged = false;
		var x1 = WhenNotPressed?.MergeOrGet(context, ref hasChanged);
		var x2 = WhenPressed?.MergeOrGet(context, ref hasChanged);

		if (!hasChanged)
		{
			return this;
		}

		return this with
		{
			WhenNotPressed = x1,
			WhenPressed = x2,
		};
	}
}