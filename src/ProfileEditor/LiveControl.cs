using SharpSticks.InputAbstractions;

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

	/// <summary>
	/// An axis from -1 to 1 over its travel, a button 1 or 0. Null while the device can't be read. A computed
	/// axis can go from 0 to 1 instead, which its type says. For an axis of the mouse it is how fast it moved last.
	/// </summary>
	public double? Value { get; internal set; }

	/// <summary>How far an axis has been since <see cref="LiveControls.ForgetTravel"/>. Null before the first value.</summary>
	public (double Min, double Max)? Travel { get; internal set; }

	/// <summary>It is a computed input, and one that it reads can't be read.</summary>
	public bool IsUnavailable { get; internal set; }

	/// <summary>All counts of an axis of the mouse so far.</summary>
	internal double Counts { get; set; }

	/// <summary>When an axis of the mouse moved last. Null if it hasn't yet.</summary>
	internal long? MovedAt { get; set; }

	/// <summary>Where the axis was when the control that moved last was found.</summary>
	internal double Baseline { get; set; }

	// No route has an id that starts like this.
	internal static string KeyOf(string group, string origin) => $"\0{group}\n{origin}";
}
