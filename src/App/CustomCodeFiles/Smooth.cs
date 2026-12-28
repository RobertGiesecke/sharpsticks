namespace Globals.Extensions;

/// <summary>Follows the axis with a delay, so that quick movements become softer.</summary>
[DeriveConfig("globals.smooth")]
public sealed record Smooth : IAxisModifier
{
	/// <summary>After this time, about two thirds of a movement have arrived.</summary>
	public TimeSpan Delay { get; init; } = TimeSpan.FromMilliseconds(100);

	public void FillDevices(ICollection<int> deviceIds)
	{
	}

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice =>
		new Runtime(context.TimeSource, Delay.TotalSeconds);

	private struct State
	{
		public bool HasStarted;
		public double Value;
		public long LastTime;
	}

	// IContinuousRuntimeModifier: the value still changes after the stick has stopped, so frames must go on.
	private sealed record Runtime(ITimeSource Time, double DelaySeconds)
		: StatefulRuntimeInputModifier<double, State>, IRuntimeAxisModifier, IContinuousRuntimeModifier
	{
		protected override double Apply(double input, InputFrame frame, ref State state, ApplyMode applyMode)
		{
			var now = Time.GetTimestamp();
			if (!state.HasStarted || DelaySeconds <= 0)
			{
				state.HasStarted = true;
				state.Value = input;
			}
			else
			{
				// From the time that has passed and not per frame, because frames don't come evenly.
				var elapsed = (now - state.LastTime) / (double)Time.Frequency;
				state.Value += (input - state.Value) * (1 - Math.Exp(-elapsed / DelaySeconds));
			}

			state.LastTime = now;
			return state.Value;
		}
	}
}
