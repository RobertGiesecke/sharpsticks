namespace Globals.Extensions;

/// <summary>Lets the axis move in steps only.</summary>
[DeriveConfig("globals.steps")]
public sealed record Steps : IAxisModifier
{
	/// <summary>The number of steps from the centre to each end.</summary>
	public int Count { get; init; } = 10;

	// It reads nothing but its own axis.
	public void FillDevices(ICollection<int> deviceIds)
	{
	}

	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice =>
		new Runtime(Math.Max(Count, 1));

	private sealed class Runtime(int count) : IRuntimeAxisModifier
	{
		public double Apply(double input, InputFrame frame, ApplyMode applyMode = ApplyMode.Update) =>
			Math.Round(input * count) / count;
	}
}
