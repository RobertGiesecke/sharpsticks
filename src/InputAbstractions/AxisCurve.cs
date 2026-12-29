namespace SharpSticks.InputAbstractions;

public sealed record AxisCurve : IAxisModifier
{
	public double Max { get; init; } = 1.0;

	/// <summary>
	/// Names the curve for <see cref="CurveTuning"/>. In a runtime that was built for live tuning, a curve
	/// with an id is one modifier that reads its numbers each frame, and all routes that use the id share it.
	/// Without an id, or in any other runtime, the curve builds the fastest modifier for its numbers.
	/// </summary>
	public string? Id { get; init; }
	private const double Tolerance = 0.000001;
	private const double InitialExponent = 1.0;

	/// <summary>
	/// Power-curve exponent: output = <see cref="Max"/> · sign(input) · |input|^Exponent.
	/// 1.0 is linear; above 1 damps the center response (ease-out, e.g. a
	/// game's "curve 2.4" setting); between 0 and 1 boosts it (ease-in).
	/// Must be positive.
	/// </summary>
	public double Exponent
	{
		get;
		init
		{
			ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value, nameof(Exponent));
			field = value;
			IsLinear = Math.Abs(value - 1.0) < Tolerance;
		}
	} = InitialExponent;

	/// <summary>
	/// Share [0, 1] of a straight line mixed into the power curve:
	/// output = <see cref="Max"/> · sign(x) · (LinearShare · |x| + (1 − LinearShare) · |x|^Exponent).
	/// Keeps some response near the centre while the ends stay steep, like the "curvature"
	/// setting of 3D-mouse drivers (curvature 60 % = LinearShare 0.4). 0 (the default) is the
	/// plain power curve; ignored when <see cref="Exponent"/> is 1.
	/// </summary>
	public double LinearShare
	{
		get;
		init
		{
			ArgumentOutOfRangeException.ThrowIfNegative(value, nameof(LinearShare));
			ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1.0, nameof(LinearShare));
			field = value;
		}
	}

	/// <summary>
	/// Fraction of the travel (0, 1] at which the curve reaches <see cref="Max"/>; beyond it
	/// the output stays pinned. The curve is evaluated over the saturated travel, so 0.8 puts
	/// the whole response into the first 80% of the deflection. 1.0 (the default) leaves the
	/// input untouched.
	/// </summary>
	public double Saturation
	{
		get;
		init
		{
			ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value, nameof(Saturation));
			ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1.0, nameof(Saturation));
			field = value;
		}
	} = 1.0;

	[System.Text.Json.Serialization.JsonIgnore]
	public bool IsSaturating => Saturation < 1.0 - Tolerance;

	[System.Text.Json.Serialization.JsonIgnore]
	public bool IsLinear { get; private init; } = Math.Abs(InitialExponent - 1.0) < Tolerance;

	/// <summary>A curve with <see cref="Max"/> 0 outputs 0 for every input.</summary>
	[System.Text.Json.Serialization.JsonIgnore]
	public bool IsFlat => Math.Abs(Max) < Tolerance;

	public void FillDevices(ICollection<int> deviceIds)
	{
	}

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice
	{
		if (Id is { } id && context.LiveTuning is { } tuning)
		{
			return tuning.GetOrAdd(id, () => new TunableRuntimeModifier(this));
		}

		return this switch
		{
			{ IsFlat: true } => FlatRuntimeModifier.Instance,
			{ IsLinear: true } => new LinearRuntimeModifier(this),
			_ => new NonLinearRuntimeModifier(this)
		};
	}

	// 0 means "not saturating": the input passes through untouched, so a curve without
	// Saturation behaves exactly as it did before the option existed (over-range inputs
	// from a scaled route are still passed on rather than clamped here).
	private static double InverseSaturationOf(AxisCurve curve) =>
		curve.IsSaturating ? 1.0 / curve.Saturation : 0.0;

	private static double Saturate(double input, double inverseSaturation) =>
		inverseSaturation > 0.0
			? Math.Sign(input) * Math.Min(Math.Abs(input) * inverseSaturation, 1.0)
			: input;

	/// <summary>Any curve, with numbers that can change between two frames. Gives what the modifier made for those numbers gives.</summary>
	private sealed class TunableRuntimeModifier : IRuntimeAxisModifier, ITunableModifier
	{
		private double _Max;
		private double _Exponent;
		private double _InverseSaturation;
		private double _LinearShare;
		private double _PowerShare;
		private bool _IsLinear;

		public TunableRuntimeModifier(AxisCurve curve) => Take(curve);

		public object? Prepare(IAxisModifier parameters) => parameters as AxisCurve;

		public void Take(object prepared)
		{
			var curve = (AxisCurve)prepared;
			_Max = curve.IsFlat ? 0.0 : curve.Max;
			_Exponent = curve.Exponent;
			_InverseSaturation = InverseSaturationOf(curve);
			_LinearShare = curve.LinearShare;
			_PowerShare = 1.0 - curve.LinearShare;
			_IsLinear = curve.IsLinear || curve.IsFlat;
		}

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
		{
			var saturated = Saturate(input, _InverseSaturation);
			if (_IsLinear)
			{
				return _Max * saturated;
			}

			var magnitude = Math.Abs(saturated);
			return _Max * Math.Sign(saturated) * (_LinearShare * magnitude + _PowerShare * Math.Pow(magnitude, _Exponent));
		}
	}

	private sealed record FlatRuntimeModifier : IRuntimeAxisModifier
	{
		public static FlatRuntimeModifier Instance { get; } = new();

		private FlatRuntimeModifier()
		{
		}

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
		{
			return 0.0;
		}
	}

	private sealed record NonLinearRuntimeModifier : IRuntimeAxisModifier
	{
		private readonly AxisCurve _Curve;
		private readonly double _InverseSaturation;
		private readonly double _LinearShare;
		private readonly double _PowerShare;

		public NonLinearRuntimeModifier(AxisCurve axisCurve)
		{
			if (axisCurve.IsLinear)
			{
				throw new ArgumentException($"Axis curve must not be linear for {nameof(NonLinearRuntimeModifier)}",
					nameof(axisCurve));
			}

			_Curve = axisCurve;
			_InverseSaturation = InverseSaturationOf(axisCurve);
			_LinearShare = axisCurve.LinearShare;
			_PowerShare = 1.0 - axisCurve.LinearShare;
		}

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update)
		{
			var saturated = Saturate(input, _InverseSaturation);
			if (_Curve.IsLinear)
			{
				return _Curve.Max * saturated;
			}

			// With LinearShare 0 this is exactly Max · sign · |x|^Exponent (0·a + 1·p == p).
			var magnitude = Math.Abs(saturated);
			return _Curve.Max * Math.Sign(saturated)
				* (_LinearShare * magnitude + _PowerShare * Math.Pow(magnitude, _Curve.Exponent));
		}
	}

	private sealed record LinearRuntimeModifier : IRuntimeAxisModifier
	{
		private readonly double _Max;
		private readonly double _InverseSaturation;

		public LinearRuntimeModifier(AxisCurve axisCurve)
		{
			if (!axisCurve.IsLinear)
			{
				throw new ArgumentException($"Axis curve must be linear for {nameof(LinearRuntimeModifier)}",
					nameof(axisCurve));
			}

			_Max = axisCurve.Max;
			_InverseSaturation = InverseSaturationOf(axisCurve);
		}

		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update) =>
			_Max * Saturate(input, _InverseSaturation);
	}
}
