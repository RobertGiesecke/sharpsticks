using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Whether the modes at the left are shown, which the browser remembers for all profiles. Hidden, they stay in the page: the
/// search and the menu of a mode go on to find what can be done there.
/// </summary>
public sealed class ModesColumn(IJSRuntime js) : HideablePane(js, "sharpsticks.modes", PaneId)
{
	/// <summary>The element with the modes.</summary>
	public const string PaneId = "modes-pane";

	// What is about the setup of a mode leads there. Going elsewhere doesn't, and neither does what leaves no mode to look at.
	private const string LeadsHere = ".mode-setup :not(a, #mode-delete)";

	/// <summary>Shows them if this field is there, because something leads to it.</summary>
	/// <param name="fieldId">The id of its element.</param>
	public void ShowFor(string fieldId)
	{
		if (IsHidden && ModeDom.Matches(Js, fieldId, $"#{PaneId} *"))
		{
			Set(false);
		}
	}

	/// <summary>Shows them if using this control leads there.</summary>
	internal void ShowFor(IJSInProcessObjectReference control)
	{
		if (IsHidden && control.Invoke<bool>("matches", LeadsHere))
		{
			Set(false);
		}
	}
}
