using SharpSticks.InputSynthesis.Mouse;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>How far one press scrolls: one number of notches for the two settings that a profile has for it.</summary>
public static class ScrollSteps
{
	private const double FinePerNotch = 120.0;

	/// <summary>In notches. Null if the profile says nothing, which is one notch.</summary>
	public static double? Read(int? amount, MouseScrollUnit? unit) => (amount, unit) switch
	{
		(null, null or MouseScrollUnit.Notch) => null,
		(_, MouseScrollUnit.HighResolution) => (amount ?? 1) / FinePerNotch,
		_ => amount,
	};

	/// <summary>Whole notches are stored as such, and with a part of one everything as fine steps. The usual notch stays out of the file.</summary>
	/// <param name="notches">More than 0.</param>
	public static (int? Amount, MouseScrollUnit? Unit) Write(double? notches) => notches switch
	{
		null or 1.0 => (null, null),
		{ } whole when whole == Math.Floor(whole) => ((int)whole, null),
		{ } part => (Math.Max(1, (int)Math.Round(part * FinePerNotch)), MouseScrollUnit.HighResolution),
	};

	/// <summary>A step that scrolls so far. Any other step stays as it is.</summary>
	public static ModeStep With(ModeStep step, int? amount, MouseScrollUnit? unit) =>
		step.Actions is [ScrollDto scroll] ? step with { Actions = [scroll with { Amount = amount, Unit = unit }] } : step;
}