namespace Globals.Extensions;

/// <summary>How long a blinking button is pressed and let go.</summary>
[DeriveConfig("globals.blinkTimes")]
public sealed record BlinkTimes : SharedSettings<BlinkTimes>
{
	/// <summary>How long the button is pressed each time.</summary>
	[Duration(Min = 1)]
	public double PressedMs { get; init; } = 200;

	/// <summary>How long it is let go in between.</summary>
	[Duration(Min = 1)]
	public double PauseMs { get; init; } = 300;
}

/// <summary>A button that is pressed again and again while another one is held.</summary>
[DeriveConfig("globals.blinking")]
public sealed record Blinking : IComputedButtonSource
{
	public required IButtonSource Button { get; init; }

	/// <summary>Other times than those of the profile.</summary>
	public BlinkTimes? Times { get; init; }

	/// <summary>How long it is let go in between, only here.</summary>
	[Duration(Min = 1), InPlaceOf(nameof(Times), nameof(BlinkTimes.PauseMs))]
	public double? PauseMs { get; init; }

	public void FillDevices(ICollection<int> deviceIds) => Button.FillDevices(deviceIds);

	public IRuntimeButtonSource CreateRuntimeSource<TInputDevice>(IRuntimeContext<TInputDevice> context)
		where TInputDevice : JoystickDevice =>
		new Runtime(context.RegisterButtonSource(Button), context.Follow(Times), PauseMs, context.TimeSource);

	private sealed class Runtime(ButtonSourceSlot button, FollowedSettings<BlinkTimes> times, double? pauseMs, ITimeSource time)
		: IRuntimeButtonSource, IContinuousRuntimeModifier
	{
		private bool _IsPressed;
		private long _Until;

		public bool IsPressed(InputFrame frame)
		{
			if (!frame.IsButtonPressed(button))
			{
				_Until = 0;
				return _IsPressed = false;
			}

			var now = time.GetTimestamp();
			if (now >= _Until)
			{
				// Read once for each press and each pause. Both keep their length when the mode changes in the middle.
				_IsPressed = !_IsPressed;
				var milliseconds = _IsPressed ? times.Current.PressedMs : pauseMs ?? times.Current.PauseMs;
				_Until = now + (long)(milliseconds / 1000 * time.Frequency);
			}

			return _IsPressed;
		}
	}
}
