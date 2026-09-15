namespace SharpSticks.Config;

public sealed record BlendedAxisCurve :
	IAxisModifier,
	IMergeableObject<BlendedAxisCurve>
{
	public required IAxisModifier NormalCurve { get; init; }
	public required IAxisModifier PrecisionCurve { get; init; }

	/// <summary>
	/// Produces the blend factor each frame; the result is clamped to [0, 1]
	/// (0 = <see cref="NormalCurve"/>, 1 = fully engaged). Typically an
	/// <see cref="AxisBinding"/> — bind a lever that rests at the hardware
	/// minimum with <see cref="AxisMode.Unsigned"/> so rest reads 0 and fully
	/// engaged reads 1; a signed binding's negative half clamps to 0.
	/// </summary>
	public required ImmutableArray<IAxisModifier> ModifierAxes { get; init; }

	public double FactorLow { get; init; }
	public double FactorHigh { get; init; } = 1.0;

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
	/// Drop of the raw modifier factor below its last fade point that is
	/// ignored by the release fade. A hand-held lever jitters by a fraction of a
	/// percent, and without this every dip folded a slice of the normal curve
	/// back into the held output. Larger drops fade by the accumulated ratio, so
	/// a slow release still clears the offset completely.
	/// </summary>
	public double ReleaseFadeHysteresis { get; init; } = 0.01;

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice =>
		Stateful && OffsetDecayTime > TimeSpan.Zero
			// Decay moves the output on a steady input, so the runtime must keep
			// ticking it through input gaps.
			? new ContinuousRuntimeModifier<TInputDevice>(this, context)
			: new RuntimeModifier<TInputDevice>(this, context);

	public void FillDevices(ICollection<int> deviceIds)
	{
		foreach (var axisModifier in ModifierAxes)
		{
			axisModifier.FillDevices(deviceIds);
		}

		BlendFactorCurve?.FillDevices(deviceIds);
	}

	private sealed record ContinuousRuntimeModifier<TInputDevice> :
		RuntimeModifier<TInputDevice>,
		IContinuousRuntimeModifier
		where TInputDevice : JoystickDevice
	{
		public ContinuousRuntimeModifier(BlendedAxisCurve source, IRuntimeContext<TInputDevice> runtimeContext)
			: base(source, runtimeContext)
		{
		}
	}

	private record RuntimeModifier<TInputDevice> :
		StatefulRuntimeInputModifier<double, RuntimeModifier<TInputDevice>.LatchState>,
		IRuntimeAxisModifier
		where TInputDevice : JoystickDevice
	{
		internal struct LatchState
		{
			public bool HasState;
			public double LastInput;
			public double LastOutput;
			public double LastFactorT;
			public long LastTimestamp;
		}

		private readonly ImmutableArray<IRuntimeAxisModifier> _ModifierAxisModifiers;
		private readonly IRuntimeAxisModifier _NormalCurve;
		private readonly IRuntimeAxisModifier _PrecisionCurve;
		private readonly BlendedAxisCurve _Source;
		private readonly ITimeSource _TimeSource;
		private readonly double _DecaySeconds;
		private readonly IRuntimeAxisModifier? _BlendFactorCurve;

		public RuntimeModifier(BlendedAxisCurve source, IRuntimeContext<TInputDevice> runtimeContext)
		{
			_Source = source;
			_TimeSource = runtimeContext.TimeSource;
			_DecaySeconds = source.OffsetDecayTime.TotalSeconds;
			_BlendFactorCurve = source.BlendFactorCurve?.CreateModifierRuntimeContext(runtimeContext);
			_NormalCurve = _Source.NormalCurve.CreateModifierRuntimeContext(runtimeContext);
			_PrecisionCurve = _Source.PrecisionCurve.CreateModifierRuntimeContext(runtimeContext);
			using var modifiers = new PooledList<IRuntimeAxisModifier>(source.ModifierAxes.Length);
			foreach (var axisModifier in source.ModifierAxes)
			{
				modifiers.Add(axisModifier.CreateModifierRuntimeContext(runtimeContext));
			}

			_ModifierAxisModifiers = [..modifiers.Span];
		}

		protected override double Apply(double input, JoystickState?[] states, ref LatchState state, ApplyMode mode)
		{
			var (blend, factorT) = ReadBlend(states, mode);
			var normal = _NormalCurve.Apply(input, states, mode);
			var blended = normal * (1.0 - blend) + _PrecisionCurve.Apply(input, states, mode) * blend;

			if (!_Source.Stateful)
			{
				return blended;
			}

			// Modifier at rest fully restores the normal curve and clears any
			// latched state so the next engagement starts fresh.
			if (factorT <= _Source.RestThreshold)
			{
				state.HasState = false;
				return normal;
			}

			var now = _TimeSource.GetTimestamp();
			if (!state.HasState)
			{
				// Latch the normal-curve output — minus whatever share the top-end
				// fade has already removed at this factor, so engaging straight into
				// the fade zone behaves like sliding into it.
				state.LastInput = input;
				state.LastOutput = normal * OffsetScale(factorT);
				state.LastTimestamp = now;
				state.LastFactorT = factorT;
				state.HasState = true;
			}
			else
			{
				// Integrate: only the input delta under the current blended
				// curve moves the latched value.
				state.LastOutput += blended - BlendAt(state.LastInput, blend, states);
				state.LastInput = input;

				// Releasing fades the latched offset toward the normal curve in
				// proportion to the drop of the raw modifier factor. The fade is
				// folded into the state and only runs on a drop, so re-engaging
				// never re-applies a faded offset — pumping the modifier axis
				// with a steady input must not move the output. Drops within the
				// hysteresis are deferred (LastFactorT stays put) so lever jitter
				// cannot creep the output toward the normal curve; a slow release
				// still fades by the accumulated ratio once the drop exceeds it.
				// LastFactorT is always above RestThreshold (the reset above),
				// keeping the division safe.
				if (factorT < state.LastFactorT - _Source.ReleaseFadeHysteresis)
				{
					state.LastOutput = normal + (state.LastOutput - normal) * (factorT / state.LastFactorT);
					state.LastFactorT = factorT;
				}
				else if (factorT > state.LastFactorT)
				{
					// Approaching full engagement fades the held output toward zero
					// between OffsetFadeStart and OffsetFadeEnd: fully engaged the
					// output is zero wherever the input sits and only changes from
					// there apply. One-way like the release fade.
					var before = OffsetScale(state.LastFactorT);
					var after = OffsetScale(factorT);
					if (after < before)
					{
						state.LastOutput *= after / before;
					}

					state.LastFactorT = factorT;
				}

				// Soft takeover: the held offset above the blended curve relaxes
				// toward zero over wall-clock time, so a long engaged spell ends up
				// on the blended curve itself and a centered input centers the output.
				if (_DecaySeconds > 0.0)
				{
					var elapsedSeconds = (now - state.LastTimestamp) / (double)_TimeSource.Frequency;
					if (elapsedSeconds > 0.0)
					{
						var offset = state.LastOutput - blended;
						state.LastOutput = blended + offset * Math.Exp(-elapsedSeconds / _DecaySeconds);
					}
				}

				state.LastTimestamp = now;
			}

			// Clamp to the axis limits directly on the latched value —
			// otherwise the integrator winds up beyond what's representable
			// and the user has to "unwind" before the output moves again.
			state.LastOutput = Math.Clamp(state.LastOutput, -1.0, 1.0);
			return state.LastOutput;
		}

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

		// Probes the curves at a hypothetical (previous) input — always a peek:
		// the regular per-frame Update call for the child curves already
		// happened at the current input above.
		private double BlendAt(double input, double blend, JoystickState?[] states) =>
			_NormalCurve.Apply(input, states, ApplyMode.Peek) * (1.0 - blend) +
			_PrecisionCurve.Apply(input, states, ApplyMode.Peek) * blend;

		// The modifier source ignores its input (an AxisBinding reads the
		// bound axis; see AxisBinding's IAxisModifier implementation). A
		// missing device reads 0 → fully at rest → the normal curve. The
		// outer mode is forwarded — this is the source's one regular
		// evaluation per frame, and it may be stateful (e.g. smoothed).
		private (double Blend, double FactorT) ReadBlend(JoystickState?[] states, ApplyMode mode)
		{
			// Max across all sources: whichever lever is engaged furthest
			// drives the blend. Every source still gets its one regular
			// evaluation per frame (no early exit) so stateful sources keep
			// advancing. Seeding at 0 doubles as the lower clamp and as the
			// rest value for an empty array.
			var maxValue = 0.0;
			foreach (var axisModifier in _ModifierAxisModifiers)
			{
				maxValue = Math.Max(maxValue, axisModifier.Apply(0.0, states, mode));
			}

			var factorT = Math.Min(maxValue, 1.0);
			// The shaped factor only drives the blend; rest, fades and thresholds
			// keep reading the raw lever.
			var shaped = _BlendFactorCurve is { } shaping
				? Math.Clamp(shaping.Apply(factorT, states, mode), 0.0, 1.0)
				: factorT;
			var blend = _Source.FactorLow + (_Source.FactorHigh - _Source.FactorLow) * shaped;
			return (blend, factorT);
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