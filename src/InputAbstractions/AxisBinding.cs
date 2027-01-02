namespace SharpSticks.InputAbstractions;

/// <summary>
/// Identifies an input axis plus how to normalize it. As an
/// <see cref="IAxisModifier"/>, a binding ignores the incoming value and
/// yields the bound axis's current normalized value (per <see cref="Mode"/>) —
/// the building block for modifiers that are driven by another axis, e.g.
/// <c>BlendedAxisCurve.ModifierAxis</c>. Yields 0 while the device state is
/// unavailable.
/// </summary>
public sealed record AxisBinding(
	int DeviceId,
	Axis Axis,
	AxisMode Mode = AxisMode.Signed,
	bool Invert = false,
	double Deadzone = 0.0) : InputBinding(DeviceId),
	IAxisSource,
	IAxisModifier,
	IMergeableObject<AxisBinding>
{
	public void FillDevices(ICollection<int> deviceIds) => deviceIds.Add(DeviceId);

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice =>
		new AxisValueReader(context.RegisterAxisSource(this));

	private sealed class AxisValueReader(AxisSourceSlot slot) : IRuntimeAxisModifier
	{
		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update) =>
			frame.GetAxisValue(slot);
	}

	public AxisBinding Merge(MergeObjectContext context) => this;

	/// <summary>
	/// Where the axis is when nobody touches it, from -1 (start of the travel) to 1 (end), before
	/// <see cref="Mode"/>, <see cref="Invert"/> and <see cref="Deadzone"/>. It is what the binding reads while
	/// its device is not connected. Null: the start for a slider and the middle for every other axis, which is a
	/// guess, because no system says whether an axis has a center.
	/// </summary>
	/// <remarks>
	/// Not part of what makes two bindings equal: it is a fact about the axis and not about how it is read. Of two
	/// bindings that read the same and say different things here, the runtime takes the first one's.
	/// </remarks>
	public double? Neutral { get; init; }

	/// <summary>
	/// Where the axis really ends and rests, if it no longer gets all the way. Its travel is stretched to that before everything else here, so
	/// <see cref="Neutral"/> counts in the stretched travel too. Null: it gets from one end to the other.
	/// </summary>
	public AxisEnds? Ends { get; init; }

	public bool Equals(AxisBinding? other) =>
		other is not null && base.Equals(other) && Axis == other.Axis && Mode == other.Mode && Invert == other.Invert && Deadzone.Equals(other.Deadzone)
		&& Ends == other.Ends;

	public override int GetHashCode() => HashCode.Combine(base.GetHashCode(), Axis, Mode, Invert, Deadzone, Ends);

	/// <summary>What the binding reads while its device is not connected: <see cref="Neutral"/> as it would be read.</summary>
	public double NeutralValue
	{
		get
		{
			var position = Math.Clamp(Neutral ?? (Ends is { Rest: { } rest } ? Ends.Stretch(rest) : (double?)null) ?? (Axis is Axis.Slider1 or Axis.Slider2 ? -1.0 : 0.0), -1.0, 1.0);
			var deadzone = Math.Clamp(Deadzone, 0.0, 0.99);
			if (Mode == AxisMode.Unsigned)
			{
				var value = (position + 1.0) / 2.0;
				value = Invert ? 1.0 - value : value;
				return value <= deadzone ? 0.0 : (value - deadzone) / (1.0 - deadzone);
			}

			var signed = Invert ? -position : position;
			var magnitude = Math.Abs(signed);
			return magnitude <= deadzone ? 0.0 : Math.CopySign((magnitude - deadzone) / (1.0 - deadzone), signed);
		}
	}
}

/// <summary>Where an axis rests. See <see cref="AxisBinding.Neutral"/>.</summary>
public enum AxisDefault
{
	/// <summary>The middle of the travel: a stick, a twist, a rudder.</summary>
	Center,

	/// <summary>The start of the travel: a throttle, a brake lever, a toe brake.</summary>
	Min,

	/// <summary>The end of the travel.</summary>
	Max,
}