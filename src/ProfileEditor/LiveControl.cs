using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>One button, axis or key as its device reports it, before any route.</summary>
/// <param name="Group">The device, as the Inputs list names it.</param>
/// <param name="Origin">The control, as the Inputs list names it.</param>
public sealed record LiveControl(string Group, string Origin)
{
	/// <summary>Followed by the parts that show this control.</summary>
	public string Key { get; } = KeyOf(Group, Origin);

	/// <summary>Set for an axis of a joystick.</summary>
	public Axis? Axis { get; init; }

	/// <summary>Set for a button of a joystick.</summary>
	public int? Button { get; init; }

	/// <summary>Set for a hat of a joystick and for each of its directions: the number of the hat.</summary>
	public int? Hat { get; init; }

	/// <summary>Set for one direction of a hat, which is pressed or not. Null for the hat as a whole.</summary>
	public HatDirection? Direction { get; init; }

	/// <summary>Where a whole hat is pushed now. Null at rest, and for everything that is no whole hat.</summary>
	public HatDirection? Pushed { get; internal set; }

	/// <summary>For one direction of a hat: the hat is pushed exactly there, and not only to a diagonal beside it.</summary>
	public bool IsPushedTo { get; internal set; }

	/// <summary>Pressed or not, and no axis: a button or one direction of a hat.</summary>
	public bool IsSwitch => Button is not null || Direction is not null;

	/// <summary>
	/// An axis from -1 to 1 over its travel, a button 1 or 0. Null while the device can't be read. A computed
	/// axis can go from 0 to 1 instead, which its type says. For an axis of the mouse it is how fast it moved last.
	/// </summary>
	public double? Value { get; internal set; }

	/// <summary>For an axis that was measured: what it really reaches. <see cref="Value"/> is stretched with it.</summary>
	internal AxisEnds? Ends { get; set; }

	/// <summary>Where an axis is as the device reports it, from -1 to 1. Null while the device can't be read.</summary>
	public double? Reported { get; internal set; }

	/// <summary>How far <see cref="Reported"/> has been since the last <see cref="ForgetReported"/>.</summary>
	public (double Min, double Max)? ReportedTravel { get; internal set; }

	/// <summary>From now on <see cref="ReportedTravel"/> starts at where the axis is.</summary>
	internal void ForgetReported() => ReportedTravel = Reported is { } now ? (now, now) : null;

	/// <summary>How far an axis has been since <c>LiveControls.ForgetTravel</c>. Null before the first value.</summary>
	public (double Min, double Max)? Travel { get; internal set; }

	/// <summary>
	/// Where an axis seemed to rest when it was read first, before anybody moved it. Null if it was somewhere in between.
	/// For one whose range the profile doesn't say: a toe brake that rests at its end isn't in use all the time.
	/// </summary>
	public NeutralKind? SeenAtRest { get; internal set; }

	/// <summary>It was on in the first report of its device, so it may have been on before. Until it is let go.</summary>
	public bool IsUnsure { get; internal set; }

	/// <summary>It is a computed input, and one that it reads can't be read.</summary>
	public bool IsUnavailable { get; internal set; }

	/// <summary>All counts of an axis of the mouse so far.</summary>
	internal double Counts { get; set; }

	/// <summary>When an axis of the mouse moved last. Null if it hasn't yet.</summary>
	internal long? MovedAt { get; set; }

	/// <summary>Where the axis was when the control that moved last was found.</summary>
	internal double Baseline { get; set; }

	// No route has an id that starts like this. The app has the states among the computed inputs.
	internal static string KeyOf(string group, string origin) => $"\0{(group == States.Group ? ComputedInputs.Group : group)}\n{origin}";
}
