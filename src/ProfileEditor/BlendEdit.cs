using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A change of the settings of a blend.</summary>
/// <param name="Blend">All of it, as it is now.</param>
public sealed record BlendEdit(BlendedCurveDto Blend)
{
	/// <summary>The number that was changed, by its name in a profile. Changes of the same one are one step of undo. Null for a choice, which is a step of its own.</summary>
	public string? Setting { get; init; }

	/// <summary>What it is now, also if the profile leaves it out.</summary>
	public double? Value { get; init; }

	/// <summary>Set if a number of its own lever curve was changed: the same text for all changes of one drag or field.</summary>
	public string? LeverCurve { get; init; }

	/// <param name="blend">Which blend it is.</param>
	public string? UndoKey(string blend) => Setting is not null ? $"blend.{Setting}:{blend}" : LeverCurve is not null ? $"lever.{LeverCurve}:{blend}" : null;
}