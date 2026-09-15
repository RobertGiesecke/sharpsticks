using System.Runtime.CompilerServices;

namespace SharpSticks.InputAbstractions;

/// <summary>
/// The per-output-axis halves of a <see cref="FineAxisRoute"/>. Both halves
/// hold one <see cref="SharedStateClass"/>; per built runtime it owns a single
/// instance of the inner modifier and evaluates it once per frame — the first
/// half the runtime reaches computes, the second consumes — so route order and
/// stateful inner modifiers are both safe.
/// </summary>
internal sealed record FineAxisModifier : IAxisModifier, IMergeableObject<FineAxisModifier>
{
	private SharedStateClass SharedState { get; init; }
	private readonly FineAxisRole _Role;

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

	void IFillDevices.FillDevices(ICollection<int> deviceIds) =>
		SharedState.Options.Modifier?.FillDevices(deviceIds);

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

		public RuntimeSharedState GetRuntimeState<TInputDevice>(IRuntimeContext<TInputDevice> context)
			where TInputDevice : JoystickDevice
		{
			if (_RuntimeStates.TryGetValue(context, out var existing))
			{
				return existing;
			}

			var created = new RuntimeSharedState(Options, Options.Modifier?.CreateModifierRuntimeContext(context));
			_RuntimeStates.Add(context, created);
			return created;
		}

		public SharedStateClass Merge(MergeObjectContext context)
		{
			if (Options.Modifier is null)
			{
				return this;
			}

			var hasChanged = false;
			var merged = Options.Modifier.MergeOrGet(context, ref hasChanged);
			return !hasChanged ? this : new(Options with { Modifier = merged });
		}
	}

	private sealed class RuntimeSharedState
	{
		private readonly IRuntimeAxisModifier? _Inner;
		private readonly double _EnterFineBelow;
		private readonly double _SwitchReach;
		private readonly double _ReleaseGateAbove;
		private bool _Pending;
		private double _Value;
		private double _Range;
		private bool _GateOpen;
		private bool _UseFine;
		private bool _HasBranch;

		public RuntimeSharedState(FineAxisOptions options, IRuntimeAxisModifier? inner)
		{
			_Inner = inner;
			FineScale = options.FineAxisScale;
			_EnterFineBelow = options.FineAxisScale * (1.0 - options.Hysteresis);
			_SwitchReach = options.SwitchReach;
			_ReleaseGateAbove = options.SwitchReach * (1.0 + options.Hysteresis);
			// Nothing that could shrink the output: the gate stays open and the
			// value alone decides.
			_GateOpen = inner is null;
			_Range = 1.0;
		}

		public double FineScale { get; }
		public bool IsContinuous => _Inner is IContinuousRuntimeModifier;
		public double LastValue => _Value;
		public double LastRange => _Range;
		public bool LastUseFine => _UseFine;

		public (double Value, bool UseFine) Evaluate(double input, JoystickState?[] states, ApplyMode mode)
		{
			if (mode == ApplyMode.Peek)
			{
				var peekedValue = _Inner?.Apply(input, states, ApplyMode.Peek) ?? input;
				var peekedGateOpen = _Inner is null || DecideGate(ProbeRange(states), _GateOpen);
				return (peekedValue,
					DecideBranch(peekedValue, peekedGateOpen, _HasBranch && peekedGateOpen == _GateOpen, _UseFine));
			}

			// Both halves receive the identical scaled input each frame; the
			// first Update runs the inner modifier, the second reuses the result.
			if (_Pending)
			{
				_Pending = false;
				return (_Value, _UseFine);
			}

			_Value = _Inner?.Apply(input, states, ApplyMode.Update) ?? input;
			var wasOpen = _GateOpen;
			if (_Inner is not null)
			{
				_Range = ProbeRange(states);
				_GateOpen = DecideGate(_Range, wasOpen);
			}

			// A gate that just changed state judges the value against the full
			// band again, as on the very first frame.
			_UseFine = DecideBranch(_Value, _GateOpen, _HasBranch && _GateOpen == wasOpen, _UseFine);
			_HasBranch = true;
			_Pending = true;
			return (_Value, _UseFine);
		}

		// The output the stick can reach right now: the inner modifier peeked at
		// both full deflections, after its regular update so a latched (stateful)
		// value is included. Peeks run on a copy of the modifier's state.
		private double ProbeRange(JoystickState?[] states) =>
			Math.Max(
				Math.Abs(_Inner!.Apply(1.0, states, ApplyMode.Peek)),
				Math.Abs(_Inner.Apply(-1.0, states, ApplyMode.Peek)));

		// Open once the zoom has shrunk what the stick can produce to a few
		// percent; tolerate a little growth before closing again (hysteresis).
		private bool DecideGate(double range, bool wasOpen) =>
			wasOpen ? range <= _ReleaseGateAbove : range <= _SwitchReach;

		// Leave the fine axis as soon as it would saturate; re-enter only once
		// the magnitude is clearly inside its range again (hysteresis).
		private bool DecideBranch(double value, bool gateOpen, bool hasBranch, bool wasFine)
		{
			if (!gateOpen)
			{
				return false;
			}

			var magnitude = Math.Abs(value);
			if (!hasBranch || wasFine)
			{
				return magnitude <= FineScale;
			}

			return magnitude <= _EnterFineBelow;
		}
	}

	private class RuntimeModifier : IRuntimeAxisModifier, IRuntimeAxisDebugView
	{
		private readonly RuntimeSharedState _Shared;
		private readonly FineAxisRole _Role;

		public RuntimeModifier(RuntimeSharedState shared, FineAxisRole role)
		{
			_Shared = shared;
			_Role = role;
		}

		public double Apply(double input, JoystickState?[] states, ApplyMode applyMode = ApplyMode.Update)
		{
			var (value, useFine) = _Shared.Evaluate(input, states, applyMode);
			return _Role switch
			{
				FineAxisRole.Fine => useFine ? Math.Clamp(value / _Shared.FineScale, -1.0, 1.0) : 0.0,
				_ => useFine ? 0.0 : Math.Clamp(value, -1.0, 1.0),
			};
		}

		public NumberFormattingDebugInterpolatedStringHandler GetDebugView() =>
			$"fineaxis value={_Shared.LastValue} " +
			$"range={_Shared.LastRange} " +
			$"active={(_Shared.LastUseFine ? "fine" : "coarse")} " +
			$"scale={_Shared.FineScale}";
	}

	// Mirrors an inner modifier that keeps moving on a steady input, so the
	// runtime keeps ticking both halves through input gaps.
	private sealed class ContinuousRuntimeModifier : RuntimeModifier, IContinuousRuntimeModifier
	{
		public ContinuousRuntimeModifier(RuntimeSharedState shared, FineAxisRole role)
			: base(shared, role)
		{
		}
	}
}
