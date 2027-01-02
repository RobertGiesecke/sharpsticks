namespace SharpSticks.VJoy;

/// <summary>The hats of a vJoy device. Only continuous ones can be used: one with four directions has no diagonals.</summary>
internal static class VJoyHats
{
	/// <summary>What the driver takes for a hat at rest.</summary>
	public const int AtRest = -1;

	/// <summary>In hundredths of a degree, clockwise from up.</summary>
	public static int ToAngle(HatDirection? direction) => direction is { } pushed ? (int)pushed * 4500 : AtRest;

	/// <summary>Why a hat can't be used, and what to do about it. Null if it can.</summary>
	/// <param name="deviceId">The slot.</param>
	/// <param name="wanted">The highest hat that is used, or 0.</param>
	/// <param name="continuous">How many continuous hats the slot has.</param>
	/// <param name="fourWay">How many hats with four directions it has.</param>
	public static string? ProblemOf(uint deviceId, uint wanted, int continuous, int fourWay)
	{
		if (wanted == 0 || wanted <= continuous)
		{
			return null;
		}

		var has = continuous > 0 ? $"has only {continuous} {(continuous == 1 ? "hat" : "hats")}, and hat {wanted} is used"
			: fourWay > 0 ? "only has hats with four directions, which can't go to the diagonals"
			: $"has no hats, and hat {wanted} is used";
		return $"vJoy device {deviceId} {has}. Start “Configure vJoy”, choose device {deviceId}, set “POV Hat Switch” to “Continuous” and “POVs” to {wanted} or more, and click “Apply”.";
	}
}
