using System.Runtime.CompilerServices;

namespace SharpSticks.Config;

public sealed record BlendedAxisCurve :
	IAxisModifier,
	IMergeableObject<BlendedAxisCurve>,
	IComposedAxisModifier
{
	public required IAxisModifier NormalCurve { get; init; }
	public required IAxisModifier PrecisionCurve { get; init; }

	ImmutableArray<IAxisModifier?> IComposedAxisModifier.InnerModifiers => [NormalCurve, PrecisionCurve];

	/// <summary>
	/// Produces the blend factor each frame; the result is clamped to [0, 1]
	/// (0 = <see cref="NormalCurve"/>, 1 = fully engaged). Typically an
	/// <see cref="AxisBinding"/> — bind a lever that rests at the hardware
	/// minimum with <see cref="AxisMode.Unsigned"/> so rest reads 0 and fully
	/// engaged reads 1; a signed binding's negative half clamps to 0.
	/// </summary>
	public required ImmutableArray<IAxisModifier> ModifierAxes { get; init; }

	[AdvancedSetting]
	public double FactorLow { get; init; }

	[AdvancedSetting]
	public double FactorHigh { get; init; } = 1.0;

	/// <summary>
	/// Names the blend for <see cref="CurveTuning"/>. In a runtime that was built for live tuning, its numbers
	/// can then change while it runs: <see cref="FactorLow"/>, <see cref="FactorHigh"/>,
	/// <see cref="RestThreshold"/>, <see cref="OffsetFadeStart"/>, <see cref="OffsetFadeEnd"/>,
	/// <see cref="OffsetDecayTime"/> and <see cref="LeverSmoothingTimeConstant"/>. The last two not between
	/// zero and more, because that decides at build time whether the runtime keeps ticking. The curves inside
	/// have ids of their own. What a stateful blend holds belongs to the old numbers, so the output can move.
	/// </summary>
	public string? Id { get; init; }

	// When true, the output is integrated from input deltas through the
	// currently-active blended curve, so engaging or moving the modifier
	// axis no longer makes the output jump. Releasing the modifier axis
	// fades the integrated value back toward the normal curve; the fade is
	// one-way (folded into the latched state), so re-engaging holds the
	// output where it is instead of re-applying a previously faded offset.
	// Reaching the rest position resets the state so the normal curve fully
	// takes over again.
	public bool Stateful { get; init; }

	// Modifier-axis values whose normalized magnitude is at or below this
	// threshold are treated as fully at rest — the integrated state is
	// cleared and the output snaps to the normal curve. Tune up for noisy
	// axes that never quite reach 0.
	[AdvancedSetting]
	public double RestThreshold { get; init; } = 1e-3;

	/// <summary>
	/// Soft takeover for <see cref="Stateful"/>: while the modifier is engaged,
	/// the latched offset — the difference between the held output and what the
	/// currently blended curve says for the current input — relaxes toward zero
	/// exponentially with this time constant. Engaging still never jumps, but a
	/// held deflection stops being carried forever: within a few time constants
	/// the output converges to the blended curve, so a centered input means a
	/// centered output again. <see cref="TimeSpan.Zero"/> (default) keeps the
	/// offset until the modifier is released.
	/// </summary>
	[AdvancedSetting, ConfigName("offsetDecayMs")]
	public TimeSpan OffsetDecayTime { get; init; }

	/// <summary>
	/// Shapes the raw modifier factor (0 = rest, 1 = fully engaged) before it
	/// becomes the blend, e.g. <c>new AxisCurve { Exponent = 0.15 }</c> so the
	/// precision curve dominates early: the eye needs stick changes scaled by
	/// roughly 1/zoom, which a blend linear in the lever misses by an order of
	/// magnitude at half pull. <see cref="RestThreshold"/>,
	/// <see cref="OffsetFadeStart"/>/<see cref="OffsetFadeEnd"/> and the release
	/// fade keep working on the raw factor. <c>null</c> uses the raw factor.
	/// </summary>
	[AdvancedSetting, ConfigName("factorCurve")]
	public IAxisModifier? BlendFactorCurve { get; init; }

	/// <summary>
	/// For <see cref="Stateful"/>: raw modifier factor from which the held
	/// output fades toward zero, reaching it at <see cref="OffsetFadeEnd"/>.
	/// Fully engaged, the output is therefore zero wherever the input happens to
	/// sit — a springless axis included — and only changes from there apply,
	/// scaled by the blend; a partial engagement still holds the position it
	/// started from. One-way and folded into the state like the release fade.
	/// Disabled unless <c>OffsetFadeEnd &gt; OffsetFadeStart</c>.
	/// </summary>
	public double OffsetFadeStart { get; init; } = 1.0;

	/// <inheritdoc cref="OffsetFadeStart"/>
	public double OffsetFadeEnd { get; init; } = 1.0;

	/// <summary>
	/// Low-pass time constant applied to the modifier factor (0 = rest, 1 = fully
	/// engaged) over wall-clock time, before it drives the blend, the held offset,
	/// the release and the top-end fade. A hand-held lever jitters frame to frame;
	/// smoothing turns those micro-steps into a predictable ramp, so the held
	/// offset moves as a smooth function of time instead of reacting to every
	/// reading. This is the knob that replaces the old per-drop release
	/// hysteresis. <see cref="TimeSpan.Zero"/> (default) uses the raw factor
	/// unchanged. When set, the runtime keeps ticking through input gaps so the
	/// smoothed factor arrives: all the time with <see cref="Stateful"/>, only
	/// until then without.
	/// </summary>
	[AdvancedSetting, ConfigName("leverSmoothingMs")]
	public TimeSpan LeverSmoothingTimeConstant { get; init; }

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice
	{
		var inner = new RuntimeParts(
			BlendFactorCurve?.CreateModifierRuntimeContext(context),
			NormalCurve.CreateModifierRuntimeContext(context),
			PrecisionCurve.CreateModifierRuntimeContext(context),
			[..ModifierAxes.Select(axis => axis.CreateModifierRuntimeContext(context))]);
		var modifier = Stateful && (OffsetDecayTime > TimeSpan.Zero || LeverSmoothingTimeConstant > TimeSpan.Zero) || inner.IsContinuous
			// Decay and lever smoothing both move the output on a steady input, so
			// the runtime must keep ticking through input gaps to converge. So does
			// a curve or a lever that moves by itself.
			? new ContinuousRuntimeModifier<TInputDevice>(this, context, inner)
			: new RuntimeModifier<TInputDevice>(this, context, inner);
		if (Id is { } id)
		{
			// Each route keeps what its blend holds, so each has a modifier of its own.
			context.LiveTuning?.Add(id, modifier);
		}

		return modifier;
	}

	public void FillDevices(ICollection<int> deviceIds)
	{
		foreach (var axisModifier in ModifierAxes)
		{
			axisModifier.FillDevices(deviceIds);
		}

		BlendFactorCurve?.FillDevices(deviceIds);
		NormalCurve.FillDevices(deviceIds);
		PrecisionCurve.FillDevices(deviceIds);
	}

	/// <summary>What the blend is made of, built before it.</summary>
	private readonly record struct RuntimeParts(
		IRuntimeAxisModifier? BlendFactorCurve, IRuntimeAxisModifier NormalCurve, IRuntimeAxisModifier PrecisionCurve, ImmutableArray<IRuntimeAxisModifier> ModifierAxes)
	{
		public bool IsContinuous => BlendFactorCurve is IContinuousRuntimeModifier || NormalCurve is IContinuousRuntimeModifier
			|| PrecisionCurve is IContinuousRuntimeModifier || ModifierAxes.Any(static axis => axis is IContinuousRuntimeModifier);
	}

	private sealed record ContinuousRuntimeModifier<TInputDevice> :
		RuntimeModifier<TInputDevice>,
		IContinuousRuntimeModifier
		where TInputDevice : JoystickDevice
	{
		public ContinuousRuntimeModifier(BlendedAxisCurve source, IRuntimeContext<TInputDevice> runtimeContext, in RuntimeParts parts)
			: base(source, runtimeContext, parts)
		{
		}
	}

	private record RuntimeModifier<TInputDevice> :
		StatefulRuntimeInputModifier<double, RuntimeModifier<TInputDevice>.LatchState>,
		IRuntimeAxisModifier,
		ISuspendableRuntimeModifier,
		IBlendingRuntimeModifier,
		IHandsOverState,
		ITunableModifier
		where TInputDevice : JoystickDevice
	{
		internal struct LatchState
		{
			// Only for live values. Written once per frame, whether or not somebody watches.
			public double AppliedBlend;
			public bool HasState;
			public double Offset;
			public double LastFactorT;
			// Not a number: made by other settings, so it is worked out from LastFactorT when it is needed.
			public double LastBlend;
			public long LastTimestamp;
			public double SmoothedFactorT;
			public bool HasSmoothedFactorT;
			// Only with _Frames: the smoothed lever is where the lever is, so no time counts until that moves.
			public bool HasArrived;
		}

		// Closer than this, the smoothed lever has arrived. So small because a factor curve can be very steep at 0.
		private const double Arrived = 1e-12;

		private readonly ImmutableArray<IRuntimeAxisModifier> _ModifierAxisModifiers;
		private readonly IRuntimeAxisModifier _NormalCurve;
		private readonly IRuntimeAxisModifier _PrecisionCurve;
		// Only CurveTuning changes these three, between two frames.
		private BlendedAxisCurve _Source;
		private readonly ITimeSource _TimeSource;
		private double _DecaySeconds;
		private double _SmoothingSeconds;
		private readonly IRuntimeAxisModifier? _BlendFactorCurve;
		private long _SkippedTicks;

		// For a smoothed lever without an offset. With one, the runtime ticks all the time.
		private readonly FrameRequest? _Frames;

		public RuntimeModifier(BlendedAxisCurve source, IRuntimeContext<TInputDevice> runtimeContext, in RuntimeParts parts)
		{
			_Source = source;
			_TimeSource = runtimeContext.TimeSource;
			_DecaySeconds = source.OffsetDecayTime.TotalSeconds;
			_SmoothingSeconds = source.LeverSmoothingTimeConstant.TotalSeconds;
			_BlendFactorCurve = parts.BlendFactorCurve;
			_NormalCurve = parts.NormalCurve;
			_PrecisionCurve = parts.PrecisionCurve;
			_ModifierAxisModifiers = parts.ModifierAxes;
			_Frames = source.Stateful || _SmoothingSeconds <= 0.0 ? null : runtimeContext.FrameRequest;
		}

		public double? Blend => State.AppliedBlend;

		public object? Prepare(IAxisModifier parameters)
		{
			var source = _Source;
			if (parameters is not BlendedAxisCurve values
			    || values.Stateful != source.Stateful
			    || values.OffsetDecayTime > TimeSpan.Zero != source.OffsetDecayTime > TimeSpan.Zero
			    || values.LeverSmoothingTimeConstant > TimeSpan.Zero != source.LeverSmoothingTimeConstant > TimeSpan.Zero)
			{
				return null;
			}

			// The curves and levers stay those that were built.
			return source with
			{
				FactorLow = values.FactorLow,
				FactorHigh = values.FactorHigh,
				RestThreshold = values.RestThreshold,
				OffsetFadeStart = values.OffsetFadeStart,
				OffsetFadeEnd = values.OffsetFadeEnd,
				OffsetDecayTime = values.OffsetDecayTime,
				LeverSmoothingTimeConstant = values.LeverSmoothingTimeConstant,
			};
		}

		public void Take(object prepared)
		{
			var source = (BlendedAxisCurve)prepared;
			_Source = source;
			_DecaySeconds = source.OffsetDecayTime.TotalSeconds;
			_SmoothingSeconds = source.LeverSmoothingTimeConstant.TotalSeconds;
		}

		public void TakeStateOf(IRuntimeAxisModifier previous)
		{
			if (previous is not RuntimeModifier<TInputDevice> other)
			{
				return;
			}

			ref var state = ref ChangeableState;
			state = other.State;
			// Each of them has skipped other times.
			state.LastTimestamp += other._SkippedTicks - _SkippedTicks;
			state.LastBlend = double.NaN;
			// Without smoothing there were no frames while the lever stood still.
			state.HasArrived = other._Frames is null ? other._SmoothingSeconds <= 0.0 : state.HasArrived;
			if (!_Source.Stateful)
			{
				state.HasState = false;
				state.Offset = 0.0;
			}
			else if (!other._Source.Stateful)
			{
				// The lever may be pulled already. It would count as pulled just now, and hold the normal curve.
				state.HasState = state.HasSmoothedFactorT && state.SmoothedFactorT > _Source.RestThreshold;
				state.Offset = 0.0;
				state.LastFactorT = state.SmoothedFactorT;
			}
			else if (state.HasState)
			{
				// No more than the new top-end fade leaves at this factor. What the old one took doesn't come back.
				var before = other.OffsetScale(state.LastFactorT);
				var after = OffsetScale(state.LastFactorT);
				if (after < before)
				{
					state.Offset *= after / before;
				}
			}

			ModifierHandover.TakeState(_NormalCurve, other._NormalCurve);
			ModifierHandover.TakeState(_PrecisionCurve, other._PrecisionCurve);
			ModifierHandover.TakeState(_BlendFactorCurve, other._BlendFactorCurve);
			ModifierHandover.TakeStates(_ModifierAxisModifiers, other._ModifierAxisModifiers);
		}

		public void SkipInactiveTime(long elapsedTicks)
		{
			_SkippedTicks += elapsedTicks;
			if (_NormalCurve is ISuspendableRuntimeModifier normal)
			{
				normal.SkipInactiveTime(elapsedTicks);
			}

			if (_PrecisionCurve is ISuspendableRuntimeModifier precision)
			{
				precision.SkipInactiveTime(elapsedTicks);
			}

			if (_BlendFactorCurve is ISuspendableRuntimeModifier shaping)
			{
				shaping.SkipInactiveTime(elapsedTicks);
			}

			foreach (var modifier in _ModifierAxisModifiers)
			{
				if (modifier is ISuspendableRuntimeModifier suspendable)
				{
					suspendable.SkipInactiveTime(elapsedTicks);
				}
			}
		}

		protected override double Apply(double input, InputFrame frame, ref LatchState state, ApplyMode mode)
		{
			var now = _TimeSource.GetTimestamp() - _SkippedTicks;
			var rawFactorT = ReadRawFactor(frame, mode);

			// Low-pass the lever over wall-clock time so hand jitter becomes a
			// predictable ramp instead of a per-frame reaction. A steady lever
			// converges to its raw value and then holds exactly, so nothing drifts
			// once you stop moving. This replaces the old release hysteresis.
			var factorT = rawFactorT;
			if (_Frames is not null)
			{
				factorT = SmoothUntilArrived(rawFactorT, now, ref state, mode);
			}
			else if (_SmoothingSeconds > 0.0 && state.HasSmoothedFactorT)
			{
				var elapsed = (now - state.LastTimestamp) / (double)_TimeSource.Frequency;
				if (elapsed > 0.0)
				{
					factorT = rawFactorT + (state.SmoothedFactorT - rawFactorT) * Math.Exp(-elapsed / _SmoothingSeconds);
				}
			}

			state.SmoothedFactorT = factorT;
			state.HasSmoothedFactorT = true;

			// The shaped factor only drives the blend; rest, fades and thresholds
			// keep reading the (smoothed) lever directly.
			var blend = BlendAt(factorT, frame, mode);

			var normal = _NormalCurve.Apply(input, frame, mode);
			var precision = _PrecisionCurve.Apply(input, frame, mode);
			var blended = Mix(normal, precision, blend);

			if (!_Source.Stateful)
			{
				state.AppliedBlend = blend;
				state.LastTimestamp = now;
				return blended;
			}

			// Modifier at rest: the offset is zero and the normal curve applies.
			// Proportional release already brings the offset to zero as the lever
			// does, so this is just the clean terminal state, not a rule about rest.
			if (factorT <= _Source.RestThreshold)
			{
				// Not the blend: with a FactorLow that isn't zero, the two differ here.
				state.AppliedBlend = 0.0;
				state.HasState = false;
				state.Offset = 0.0;
				state.LastTimestamp = now;
				return normal;
			}

			// The output is always the mixed curve at the current input plus a
			// single held offset. Without an offset there is nothing to remember
			// about where the input has been: the mixed curve simply applies.
			if (!state.HasState)
			{
				// Engaging holds the current normal-curve output — minus whatever
				// share the top-end fade has already removed at this factor, so
				// engaging straight into the fade zone behaves like sliding into it.
				state.Offset = (normal - blended) * OffsetScale(factorT);
				state.LastFactorT = factorT;
				state.LastBlend = blend;
				state.HasState = true;
			}
			else
			{
				if (factorT > state.LastFactorT)
				{
					// Pulling further would sink the mixed output toward center at a
					// steady input; the offset absorbs that, so the output stays put
					// and only input changes move it, through the current mix.
					var lastBlend = double.IsNaN(state.LastBlend) ? LastBlendAnew(state.LastFactorT, frame) : state.LastBlend;
					state.Offset += Mix(normal, precision, lastBlend) - blended;

					// Approaching full engagement fades the offset out between
					// OffsetFadeStart and OffsetFadeEnd, so fully engaged the output
					// is the precision curve itself. One-way like the release fade;
					// beyond the fade end no offset can exist.
					var before = OffsetScale(state.LastFactorT);
					var after = OffsetScale(factorT);
					if (after <= 0.0)
					{
						state.Offset = 0.0;
					}
					else if (after < before)
					{
						state.Offset *= after / before;
					}

					state.LastFactorT = factorT;
					state.LastBlend = blend;
				}
				else if (factorT < state.LastFactorT)
				{
					// Releasing shrinks the offset in proportion to the drop of the
					// (smoothed) factor, so nothing is left at rest. Folded into the
					// state and run only on a drop, so pumping the lever with a
					// steady input cannot move the output further than the drop
					// warrants. The rest check above keeps LastFactorT above
					// RestThreshold, so the division never sees zero. Smoothing, not
					// a hysteresis band, is what keeps jitter from nibbling here.
					state.Offset *= factorT / state.LastFactorT;
					state.LastFactorT = factorT;
					state.LastBlend = blend;
				}

				// Soft takeover: the held offset relaxes toward zero over wall-clock
				// time, so a long engaged spell ends up on the blended curve itself.
				if (_DecaySeconds > 0.0)
				{
					var elapsed = (now - state.LastTimestamp) / (double)_TimeSource.Frequency;
					if (elapsed > 0.0)
					{
						state.Offset *= Math.Exp(-elapsed / _DecaySeconds);
					}
				}
			}

			state.AppliedBlend = blend;
			state.LastTimestamp = now;

			// Keep the sum within the axis limits by trimming the offset itself —
			// otherwise it winds up beyond what's representable and the user has
			// to "unwind" before the output moves again.
			state.Offset = Math.Clamp(state.Offset, -1.0 - blended, 1.0 - blended);
			return blended + state.Offset;
		}

		/// <summary>The smoothed lever for a runtime that waits for events, and only ticks for as long as this asks it to.</summary>
		private double SmoothUntilArrived(double raw, long now, ref LatchState state, ApplyMode mode)
		{
			var factorT = raw;
			if (state.HasSmoothedFactorT)
			{
				// After a rest, the lever has moved just now. The time before that would take it to its end at once.
				var elapsed = state.HasArrived ? 0.0 : (now - state.LastTimestamp) / (double)_TimeSource.Frequency;
				factorT = raw + (state.SmoothedFactorT - raw) * (elapsed > 0.0 ? Math.Exp(-elapsed / _SmoothingSeconds) : 1.0);
			}

			state.HasArrived = Math.Abs(factorT - raw) < Arrived;
			if (state.HasArrived)
			{
				return raw;
			}

			if (mode == ApplyMode.Update)
			{
				_Frames!.IsWanted = true;
			}

			return factorT;
		}

		// Once after a handover, so it stays out of the way of every other frame.
		[MethodImpl(MethodImplOptions.NoInlining)]
		private double LastBlendAnew(double lastFactorT, InputFrame frame) => BlendAt(lastFactorT, frame, ApplyMode.Peek);

		[MethodImpl(MethodImplOptions.AggressiveInlining)]
		private double BlendAt(double factorT, InputFrame frame, ApplyMode mode)
		{
			var shaped = _BlendFactorCurve is { } shaping
				? Math.Clamp(shaping.Apply(factorT, frame, mode), 0.0, 1.0)
				: factorT;
			return _Source.FactorLow + (_Source.FactorHigh - _Source.FactorLow) * shaped;
		}

		private static double Mix(double normal, double precision, double blend) =>
			normal * (1.0 - blend) + precision * blend;

		// Share of the latched offset that survives at this raw factor: 1 up to
		// OffsetFadeStart, 0 from OffsetFadeEnd, linear in between; 1 when disabled.
		private double OffsetScale(double factorT)
		{
			var start = _Source.OffsetFadeStart;
			var end = _Source.OffsetFadeEnd;
			if (end <= start || factorT <= start)
			{
				return 1.0;
			}

			return factorT >= end ? 0.0 : (end - factorT) / (end - start);
		}

		// The modifier source ignores its input (an AxisBinding reads the
		// bound axis; see AxisBinding's IAxisModifier implementation). A
		// missing device reads 0 → fully at rest → the normal curve. The
		// outer mode is forwarded — this is the source's one regular
		// evaluation per frame, and it may be stateful (e.g. smoothed).
		private double ReadRawFactor(InputFrame frame, ApplyMode mode)
		{
			// Max across all sources: whichever lever is engaged furthest
			// drives the blend. Every source still gets its one regular
			// evaluation per frame (no early exit) so stateful sources keep
			// advancing. Seeding at 0 doubles as the lower clamp and as the
			// rest value for an empty array.
			var maxValue = 0.0;
			foreach (var axisModifier in _ModifierAxisModifiers)
			{
				maxValue = Math.Max(maxValue, axisModifier.Apply(0.0, frame, mode));
			}

			return Math.Min(maxValue, 1.0);
		}
	}

	public BlendedAxisCurve Merge(MergeObjectContext context)
	{
		var hasChanged = false;
		var x1 = NormalCurve.MergeOrGet(context, ref hasChanged);
		var x2 = PrecisionCurve.MergeOrGet(context, ref hasChanged);
		var x3 = ModifierAxes.MergeOrGetAll(context, ref hasChanged, new()
		{
			ReturnUniqueItems = true,
		});
		var x4 = BlendFactorCurve?.MergeOrGet(context, ref hasChanged);

		return !hasChanged
			? this
			: this with
			{
				NormalCurve = x1,
				PrecisionCurve = x2,
				ModifierAxes = x3,
				BlendFactorCurve = x4,
			};
	}
}