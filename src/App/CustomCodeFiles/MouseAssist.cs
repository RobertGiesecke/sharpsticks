namespace Globals.Extensions;

/// <summary>
/// Adds the mouse to a stick: moving the mouse pushes the axis away from where the stick holds it, and
/// it stays there.
/// </summary>
[DeriveConfig("globals.mouseAssist")]
public sealed record MouseAssist : IAxisModifier
{
	/// <summary>The mouse axis. Its counts per unit say how far the mouse moves for a full deflection.</summary>
	[AxisInput(MouseMode = MouseAxisMode.Delta)]
	public required MouseAxisBinding MouseDelta { get; init; }

	/// <summary>How far the mouse alone can push the axis. 1 is a full deflection.</summary>
	[Ratio]
	public double Limit { get; init; } = 1;

	/// <summary>Applied to the stick before the mouse is added.</summary>
	public IAxisModifier? StickCurve { get; init; }

	/// <summary>While it is pressed, only the stick counts.</summary>
	public IButtonSource? Reset { get; init; }

	// Names every device that the settings use.
	public void FillDevices(ICollection<int> deviceIds)
	{
		MouseDelta.FillDevices(deviceIds);
		StickCurve?.FillDevices(deviceIds);
		Reset?.FillDevices(deviceIds);
	}

	// Runs once, when the profile starts. What is registered here can be read in every frame.
	public IRuntimeAxisModifier CreateModifierRuntimeContext<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice =>
		new Runtime(
			context.RegisterAxisSource(MouseDelta.AsDelta(MouseDelta.CountsPerUnit)),
			Reset is null ? null : context.RegisterButtonSource(Reset),
			StickCurve?.CreateModifierRuntimeContext(context),
			Limit);

	// The state is one number: the offset that the mouse has added so far. The base class keeps it between frames.
	private sealed record Runtime(
		AxisSourceSlot MouseDelta,
		ButtonSourceSlot? Reset,
		IRuntimeAxisModifier? StickCurve,
		double Limit) : StatefulRuntimeInputModifier<double, double>, IRuntimeAxisModifier
	{
		// Runs in every frame.
		protected override double Apply(double input, InputFrame frame, ref double offset, ApplyMode applyMode)
		{
			// The curve is a modifier too, so it gets the same frame and mode.
			var stick = Math.Clamp(StickCurve?.Apply(input, frame, applyMode) ?? input, -1, 1);
			if (Reset is { } reset && frame.IsButtonPressed(reset))
			{
				offset = 0;
			}
			else if (frame.GetAxisValue(MouseDelta) is var moved and not 0)
			{
				// Not further than the stick leaves room for, so that moving the mouse back works at once.
				var low = Math.Max(-Limit, -1 - stick);
				var high = Math.Min(Limit, 1 - stick);
				offset = Math.Clamp(Math.Clamp(offset, low, high) + moved, low, high);
			}

			return Math.Clamp(stick + offset, -1, 1);
		}
	}
}
