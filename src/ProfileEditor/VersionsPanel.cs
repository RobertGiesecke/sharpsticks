using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Whether the versions are shown at the bottom of the Profile tab. Hidden, only their heading stays, and whatever leads to a
/// version shows them again, see <see cref="PaneSelection.VersionAsked"/>.
/// </summary>
public sealed class VersionsPanel(IJSRuntime js) : HideablePane(js, "sharpsticks.versions", ListId)
{
	/// <summary>The element with the heading and the list.</summary>
	public const string PaneId = "pf-lower";

	/// <summary>The element with all that is above the versions.</summary>
	public const string AboveId = "pf-upper";

	/// <summary>The list, which has the keys.</summary>
	public const string ListId = "pf-versions";

	/// <summary>The button that hides and shows them.</summary>
	public const string ToggleId = "pf-versions-hide";

	/// <summary>What gets the focus in this part of the tab.</summary>
	public string FocusId => IsHidden ? ToggleId : ListId;
}
