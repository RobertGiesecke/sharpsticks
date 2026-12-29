namespace Globals.Extensions;

/// <summary>Makes an axis from two buttons, such as a rudder from two keys.</summary>
[DeriveConfig("globals.buttonAxis")]
public sealed record ButtonAxis : IComputedAxisSource
{
	/// <summary>Moves the axis towards -1.</summary>
	public required IButtonSource Left { get; init; }

	/// <summary>Moves the axis towards 1.</summary>
	public required IButtonSource Right { get; init; }

	/// <summary>How long it takes from the middle to an end.</summary>
	[Duration(Min = 0)]
	public TimeSpan Ramp { get; init; } = TimeSpan.FromMilliseconds(200);

	// Names every device that the settings use.
	public void FillDevices(ICollection<int> deviceIds)
	{
		Left.FillDevices(deviceIds);
		Right.FillDevices(deviceIds);
	}

	// Runs once, when the profile starts. What is registered here can be read in every frame.
	public IRuntimeAxisSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice =>
		new Runtime(context.RegisterButtonSource(Left), context.RegisterButtonSource(Right), context.TimeSource, Ramp.TotalSeconds);

	// IContinuousRuntimeModifier: the axis still moves while a button is just held, so frames must go on.
	// ISuspendableRuntimeModifier: it says how long the profile was paused.
	private sealed class Runtime(ButtonSourceSlot left, ButtonSourceSlot right, ITimeSource time, double rampSeconds)
		: IRuntimeAxisSource, IContinuousRuntimeModifier, ISuspendableRuntimeModifier
	{
		private double _Value;
		private long _LastTime = time.GetTimestamp();

		// The axis goes on where it was, as if no time had passed.
		public void SkipInactiveTime(long elapsedTicks) => _LastTime += elapsedTicks;

		// Runs once in every frame, however many routes use the axis.
		public double GetValue(InputFrame frame)
		{
			var now = time.GetTimestamp();
			var elapsed = (now - _LastTime) / (double)time.Frequency;
			_LastTime = now;

			// Both buttons together are the middle.
			var target = (frame.IsButtonPressed(right) ? 1.0 : 0.0) - (frame.IsButtonPressed(left) ? 1.0 : 0.0);
			var step = rampSeconds > 0 ? elapsed / rampSeconds : 2;
			_Value += Math.Clamp(target - _Value, -step, step);
			return _Value;
		}
	}
}
