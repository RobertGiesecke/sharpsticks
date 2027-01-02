using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Where a mode says when it is active, for an expression of its own, or the profile what pauses it.</summary>
/// <param name="Mode">The id of the mode. Empty for the profile.</param>
/// <param name="Control">The id of the entry. Null as long as there is none: nothing is stored before the expression is complete.</param>
public sealed record ConditionPlace(string Mode, string? Control)
{
	/// <summary>What pauses the profile.</summary>
	public static readonly ConditionPlace Pause = new(string.Empty, null);

	/// <summary>It is about the profile and not about a mode.</summary>
	public bool IsPause => Mode.Length == 0;

	/// <summary>What was typed before the expression was opened. Null if an existing one is only shown.</summary>
	public string? Typed { get; init; }

	/// <summary>Where it is after a change. Null if the mode is gone.</summary>
	public static ConditionPlace? Follow(ProfileDocument before, ProfileDocument after, ConditionPlace place)
	{
		if (place.IsPause)
		{
			return place;
		}

		if (ModeTree.Find(after.Layers.OrEmpty(), place.Mode) is null)
		{
			return null;
		}

		if (place.Control is not null)
		{
			// Undo can take the entry away again. The mode is then as it was when the expression was begun.
			return Find(after, place.Control) is null ? place with { Control = null } : place;
		}

		return place with { Control = Of(after, place.Mode).FirstOrDefault(control => Find(before, control.Id) is null)?.Id };
	}

	public static HoldLayerDto? Find(ProfileDocument document, string? control) =>
		control is null ? null : document.LayerControls.OrEmpty().OfType<HoldLayerDto>().FirstOrDefault(other => ProfileIds.Comparer.Equals(other.Id, control));

	private static IEnumerable<HoldLayerDto> Of(ProfileDocument document, string mode) =>
		document.LayerControls.OrEmpty().OfType<HoldLayerDto>().Where(hold => ProfileIds.Comparer.Equals(hold.Layer, mode));

	/// <summary>Where the profile has it, for its problems.</summary>
	public string Path(ProfileDocument document) => IsPause
		? document.PausedWhile is null ? "-" : "pausedWhile"
		: Find(document, Control) is { } hold ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"layerControls[{document.LayerControls.OrEmpty().IndexOf(hold)}].source") : "-";
}