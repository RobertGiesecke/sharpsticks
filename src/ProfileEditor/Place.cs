using System.Text.Json.Serialization;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the middle of the page shows.</summary>
public enum EditorTab
{
	Routes,
	Inputs,
	Outputs,
	Modifiers,
	Devices,
	Profile,
}

/// <summary>What the page shows: everything needed to come back to it.</summary>
public sealed record Place
{
	public required string Profile { get; init; }

	/// <summary>Null for the branch that runs. It is no part of <see cref="IsSame"/>: another branch is the same place in another state.</summary>
	public string? Branch { get; init; }

	public EditorTab Tab { get; init; }
	public string Mode { get; init; } = LayerDto.MainId;
	public string? Route { get; init; }

	/// <summary>
	/// The part of the route's modifier to show, such as "precision" for that side of a blend. Null for what the
	/// details show first. It is no part of <see cref="IsSame"/>: the route is the place.
	/// </summary>
	public string? Stage { get; init; }

	/// <summary>The device of the Inputs or Outputs tab, as <c>ControlGroup.Id</c>.</summary>
	public string? Group { get; init; }

	/// <summary>The selected control in it, as <c>ControlLine.Origin</c>.</summary>
	public string? Origin { get; init; }

	/// <summary>
	/// The zone on the bar of that axis or value, as the <c>Origin</c> of a state, if it isn't listed as one. Like <see cref="Stage"/> it is no part
	/// of <see cref="IsSame"/>.
	/// </summary>
	public string? Zone { get; init; }

	/// <summary>The id of the shared modifier that is selected in the tab Modifiers. <see cref="Stage"/> counts for it too.</summary>
	public string? Modifier { get; init; }

	public string? Device { get; init; }
	public string? Version { get; init; }

	/// <summary>The id of a package in the Profile tab, where either this or a version is selected.</summary>
	public string? Extension { get; init; }

	/// <summary>What is selected in the tab. Null if nothing is.</summary>
	[JsonIgnore]
	public string? Selected => Tab switch
	{
		EditorTab.Routes => Route,
		EditorTab.Inputs or EditorTab.Outputs => Origin,
		EditorTab.Modifiers => Modifier,
		EditorTab.Devices => Device,
		_ => Extension ?? Version,
	};

	private bool IsControls => Tab is EditorTab.Inputs or EditorTab.Outputs;

	/// <summary>Whether both are one entry of the history. The Profile tab is the same in every mode.</summary>
	public bool IsSame(Place other) =>
		Tab == other.Tab
		&& ProfileIds.Comparer.Equals(Profile, other.Profile)
		&& (Tab == EditorTab.Profile || ProfileIds.Comparer.Equals(Mode, other.Mode))
		&& (!IsControls || Group == other.Group)
		&& Selected == other.Selected;

	/// <summary>Whether only the selection in the list differs.</summary>
	public bool IsSameList(Place other) =>
		Tab == other.Tab && ProfileIds.Comparer.Equals(Profile, other.Profile) && ProfileIds.Comparer.Equals(Mode, other.Mode);

	/// <summary>Whether nothing was selected here yet, so that a first selection needs no way back.</summary>
	public bool IsBlankFor(Place next) => Selected is null && (!IsControls || Group is null || Group == next.Group);
}
