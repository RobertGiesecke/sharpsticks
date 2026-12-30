using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A change of one setting of an axis of the mouse.</summary>
/// <param name="Source">The axis with the change.</param>
public sealed record MouseEdit(MouseAxisSourceDto Source)
{
	/// <summary>The setting that is typed. Changes of the same one in a row are one step for undo.</summary>
	public string? Typed { get; init; }

	/// <summary>What else has to change in the profile, such as the name of a new input.</summary>
	public Func<ProfileDocument, ProfileDocument>? Prepare { get; init; }

	/// <summary>Whether the axis has a position, which a button can center.</summary>
	/// <param name="needed">Which one the setting needs that has it. Null if it can have both.</param>
	public static bool IsStick(MouseAxisSourceDto source, MouseAxisMode? needed = null) => (needed ?? source.Mode ?? MouseAxisMode.VirtualStick) == MouseAxisMode.VirtualStick;
}