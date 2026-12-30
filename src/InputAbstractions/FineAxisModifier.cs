using System.Runtime.CompilerServices;

namespace SharpSticks.InputAbstractions;

/// <summary>
/// The per-output-axis halves of a <see cref="FineAxisRoute"/>. Both halves
/// hold one <see cref="SharedStateClass"/>; per built runtime it owns a single
/// instance of the inner modifier and of the switch axes and evaluates them
/// once per frame — the first half the runtime reaches computes, the second
/// consumes — so route order and stateful modifiers are both safe.
/// </summary>
internal sealed record FineAxisModifier : IAxisModifier, IMergeableObject<FineAxisModifier>, IComposedAxisModifier
{
	private SharedStateClass SharedState { get; init; }
	private readonly FineAxisRole _Role;

	ImmutableArray<IAxisModifier?> IComposedAxisModifier.InnerModifiers => [SharedState.Options.Modifier];

	public static (FineAxisModifier Coarse, FineAxisModifier Fine) Create(FineAxisOptions options)
	{
		var sharedState = new SharedStateClass(options);
		return (new(sharedState, FineAxisRole.Coarse), new(sharedState, FineAxisRole.Fine));
	}

	private FineAxisModifier(SharedStateClass sharedState, FineAxisRole role)
	{
		SharedState = sharedState;
		_Role = role;
	}

	void IFillDevices.FillDevices(ICollection<int> deviceIds)
	{
		SharedState.Options.Modifier?.FillDevices(deviceIds);
		foreach (var switchAxis in SharedState.SwitchAxes)
		{
			switchAxis.FillDevices(deviceIds);
		}
	}

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice
	{
		var shared = SharedState.GetRuntimeState(context);
		return shared.IsContinuous
			? new ContinuousRuntimeModifier(shared, _Role)
			: new RuntimeModifier(shared, _Role);
	}

	public FineAxisModifier Merge(MergeObjectContext context)
	{
		var hasChanged = false;
		var x1 = SharedState.MergeOrGet(context, ref hasChanged);

		return !hasChanged
			? this
			: this with
			{
				SharedState = x1,
			};
	}

	private enum FineAxisRole
	{
		Coarse,
		Fine,
	}

	private sealed class SharedStateClass : IMergeableObject<SharedStateClass>
	{
		// The runtime hands the same context to every modifier of one build, so
		// keying on it gives the two halves one runtime state while separate
		// builds from the same route (tests) stay independent.
		private readonly ConditionalWeakTable<IRuntimeContext, RuntimeSharedState> _RuntimeStates = new();

		public SharedStateClass(FineAxisOptions options)
		{
			Options = options;
		}

		public FineAxisOptions Options { get; }

		public ImmutableArray<IAxisModifier> SwitchAxes =>
			Options.SwitchAxes.IsDefault ? [] : Options.SwitchAxes;

		public RuntimeSharedState GetRuntimeState<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice
		{
			if (_RuntimeStates.TryGetValue(context, out var existing))
			{
				return existing;
			}

			var created = new RuntimeSharedState(
				Options,
				Options.Modifier?.CreateModifierRuntimeContext(context),
				[..SwitchAxes.Select(switchAxis => switchAxis.CreateModifierRuntimeContext(context))]);
			_RuntimeStates.Add(context, created);
			return created;
		}

		public SharedStateClass Merge(MergeObjectContext context)
		{
			var hasChanged = false;
			var modifier = Options.Modifier?.MergeOrGet(context, ref hasChanged);
			var switchAxes = SwitchAxes.MergeOrGetAll(context, ref hasChanged, new() { ReturnUniqueItems = true });
			return !hasChanged
				? this
				: new(Options with { Modifier = modifier, SwitchAxes = switchAxes });
		}
	}

	private sealed class RuntimeSharedState
	{
		private readonly IRuntimeAxisModifier? _Inner;
		private readonly ImmutableArray<IRuntimeAxisModifier> _SwitchAxes;
		private readonly double _EnterFineBelow;
		private readonly double _SwitchThreshold;
		private readonly double _ReleaseGateBelow;
		private readonly bool _StopsAtEnd;
		// The half that has worked the value out, while the other one can still take it.
		private FineAxisRole? _Pending;
		private double _Value;
		private double _Gate;
		private bool _GateOpen;
		private bool _UseFine;
		private bool _HasBranch;

		public RuntimeSharedState(
			FineAxisOptions options, IRuntimeAxisModifier? inner, ImmutableArray<IRuntimeAxisModifier> switchAxes)
		{
			_Inner = inner;
			_SwitchAxes = switchAxes;
			FineScale = options.FineAxisScale;
			FineDeadzone = options.FineDeadzone;
			_EnterFineBelow = options.FineAxisScale * (1.0 - options.Hysteresis);
			_SwitchThreshold = options.SwitchThreshold;
			_ReleaseGateBelow = options.SwitchThreshold * (1.0 - options.Hysteresis);
			// No switch axes: the gate is permanently open and the value alone decides.
			_GateOpen = switchAxes.IsEmpty;
			_StopsAtEnd = options.Overflow == FineAxisOverflow.StopAtEnd && !switchAxes.IsEmpty;
		}

		public double FineScale { get; }
		public double FineDeadzone { get; }

		public bool IsContinuous =>
			_Inner is IContinuousRuntimeModifier || _SwitchAxes.Any(static axis => axis is IContinuousRuntimeModifier);

		public double? Blend => (_Inner as IBlendingRuntimeModifier)?.Blend;

		/// <summary>The half that comes first works them out, for both.</summary>
		public StepRecorder? Steps => (_Inner as ISteppedRuntimeModifier)?.Steps;

		public void BeginFrame() => _Pending = null;

		/// <summary>Not for each half, see <see cref="ISharingRuntimeModifier"/>.</summary>
		public void SkipInactiveTime(long elapsedTicks)
		{
			(_Inner as ISuspendableRuntimeModifier)?.SkipInactiveTime(elapsedTicks);
			foreach (var switchAxis in _SwitchAxes)
			{
				(switchAxis as ISuspendableRuntimeModifier)?.SkipInactiveTime(elapsedTicks);
			}
		}

		/// <summary>Both halves ask for it, and get the same.</summary>
		public void TakeStateOf(RuntimeSharedState previous)
		{
			ModifierHandover.TakeState(_Inner, previous._Inner);
			ModifierHandover.TakeStates(_SwitchAxes, previous._SwitchAxes);
			_UseFine = previous._UseFine;
			_HasBranch = previous._HasBranch;
			// Without a lever it was always open, which says nothing about a lever that is new.
			if (!_SwitchAxes.IsEmpty)
			{
				_GateOpen = !previous._SwitchAxes.IsEmpty && previous._GateOpen;
			}
		}

		public double LastValue => _Value;
		public double LastGate => _Gate;
		public bool LastUseFine => _UseFine;

		public (double Value, bool UseFine) Evaluate(FineAxisRole role, double input, InputFrame frame, ApplyMode mode)
		{
			if (mode == ApplyMode.Peek)
			{
				var peekedValue = _Inner?.Apply(input, frame, ApplyMode.Peek) ?? input;
				var peekedGateOpen = DecideGate(ReadGate(frame, ApplyMode.Peek), _GateOpen);
				return (peekedValue,
					DecideBranch(peekedValue, peekedGateOpen, _HasBranch && peekedGateOpen == _GateOpen, _UseFine));
			}

			// Both halves receive the identical scaled input each frame; the
			// first Update runs the inner modifier and the switch axes, the
			// second reuses the result. If the same half comes again, the other one
			// doesn't work in this layer, and this is the next frame.
			if (_Pending is { } first && first != role)
			{
				_Pending = null;
				return (_Value, _UseFine);
			}

			_Value = _Inner?.Apply(input, frame, ApplyMode.Update) ?? input;
			_Gate = ReadGate(frame, ApplyMode.Update);
			var wasOpen = _GateOpen;
			_GateOpen = DecideGate(_Gate, wasOpen);
			// A gate that just changed state judges the value against the full
			// band again, as on the very first frame.
			_UseFine = DecideBranch(_Value, _GateOpen, _HasBranch && _GateOpen == wasOpen, _UseFine);
			_HasBranch = true;
			_Pending = role;
			return (_Value, _UseFine);
		}

		// Max across the switch axes: whichever lever is engaged furthest gates.
		// Every source gets its one regular evaluation per frame so stateful
		// sources keep advancing; the sources ignore the 0.0 input.
		private double ReadGate(InputFrame frame, ApplyMode mode)
		{
			var maxValue = 0.0;
			foreach (var switchAxis in _SwitchAxes)
			{
				maxValue = Math.Max(maxValue, switchAxis.Apply(0.0, frame, mode));
			}

			return Math.Min(maxValue, 1.0);
		}

		private bool DecideGate(double gate, bool wasOpen)
		{
			if (_SwitchAxes.IsEmpty)
			{
				return true;
			}

			return wasOpen ? gate >= _ReleaseGateBelow : gate >= _SwitchThreshold;
		}

		// Leave the fine axis as soon as it would saturate; re-enter only once
		// the magnitude is clearly inside its range again (hysteresis).
		private bool DecideBranch(double value, bool gateOpen, bool hasBranch, bool wasFine)
		{
			if (!gateOpen)
			{
				return false;
			}

			// The lever alone decides. The fine output is limited to its range where it is written.
			if (_StopsAtEnd)
			{
				return true;
			}

			var magnitude = Math.Abs(value);
			if (!hasBranch || wasFine)
			{
				return magnitude <= FineScale;
			}

			return magnitude <= _EnterFineBelow;
		}
	}

	private class RuntimeModifier : IRuntimeAxisModifier, IRuntimeAxisDebugView, IBlendingRuntimeModifier, IHandsOverState, ISharingRuntimeModifier, ISteppedRuntimeModifier
	{
		private readonly RuntimeSharedState _Shared;
		private readonly FineAxisRole _Role;

		public double? Blend => _Shared.Blend;

		StepRecorder? ISteppedRuntimeModifier.Steps => _Shared.Steps;

		public RuntimeModifier(RuntimeSharedState shared, FineAxisRole role)
		{
			_Shared = shared;
			_Role = role;
		}

		object ISharingRuntimeModifier.SharedState => _Shared;

		void ISharingRuntimeModifier.BeginFrame() => _Shared.BeginFrame();

		public void SkipInactiveTime(long elapsedTicks) => _Shared.SkipInactiveTime(elapsedTicks);

		public void TakeStateOf(IRuntimeAxisModifier previous)
		{
			if (previous is RuntimeModifier other)
			{
				_Shared.TakeStateOf(other._Shared);
			}
		}

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
		{
			var (value, useFine) = _Shared.Evaluate(_Role, input, frame, applyMode);
			return _Role switch
			{
				FineAxisRole.Fine => useFine ? FineOutput(value) : 0.0,
				_ => useFine ? 0.0 : Math.Clamp(value, -1.0, 1.0),
			};
		}

		private double FineOutput(double value)
		{
			var fine = Math.Clamp(value / _Shared.FineScale, -1.0, 1.0);
			return Math.Abs(fine) < _Shared.FineDeadzone ? 0.0 : fine;
		}

		public NumberFormattingDebugInterpolatedStringHandler GetDebugView() =>
			$"fineaxis value={_Shared.LastValue} " +
			$"gate={_Shared.LastGate} " +
			$"active={(_Shared.LastUseFine ? "fine" : "coarse")} " +
			$"scale={_Shared.FineScale}";
	}

	// Mirrors an inner modifier or switch axis that keeps moving on a steady
	// input, so the runtime keeps ticking both halves through input gaps.
	private sealed class ContinuousRuntimeModifier : RuntimeModifier, IContinuousRuntimeModifier
	{
		public ContinuousRuntimeModifier(RuntimeSharedState shared, FineAxisRole role)
			: base(shared, role)
		{
		}
	}
}
