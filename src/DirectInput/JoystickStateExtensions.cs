namespace SharpSticks.DirectInput;

public static class JoystickStateExtensions
{
	extension(JoystickState)
	{
		/// <param name="state">What DirectInput has filled in.</param>
		/// <param name="hats">How many hats the device has. The others are not looked at.</param>
		internal static unsafe JoystickState FromNative(DirectInputJoyState2 state, int hats = 0)
		{
			ulong buttonBitsLow = 0;
			ulong buttonBitsHigh = 0;

			for (var index = 0; index < 64; index++)
				if ((state.Buttons[index] & 0x80) != 0)
				{
					buttonBitsLow |= 1UL << index;
				}

			for (var index = 0; index < 64; index++)
				if ((state.Buttons[index + 64] & 0x80) != 0)
				{
					buttonBitsHigh |= 1UL << index;
				}

			var hatStates = default(HatStates);
			for (var index = 0; index < hats; index++)
			{
				hatStates = hatStates.With(index + 1, HatStates.FromAngle(state.Povs[index]));
			}

			return new(
				state.X,
				state.Y,
				state.Z,
				state.Rx,
				state.Ry,
				state.Rz,
				state.Sliders[0],
				state.Sliders[1],
				buttonBitsLow,
				buttonBitsHigh) { Hats = hatStates };
		}
	}
}