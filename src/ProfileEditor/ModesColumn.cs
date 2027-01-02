using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Whether the modes at the left are shown, which the browser remembers for all profiles. Hidden, they stay in the page: the
/// search and the menu of a mode go on to find what can be done there.
/// </summary>
public sealed class ModesColumn(IJSRuntime js)
{
	/// <summary>The element with the modes.</summary>
	public const string PaneId = "modes-pane";

	private const string StorageKey = "sharpsticks.modes";
	private const string Hidden = "hidden";

	// What is about the setup of a mode leads there. Going elsewhere doesn't, and neither does what leaves no mode to look at.
	private const string LeadsHere = ".mode-setup :not(a, #mode-delete)";

	private bool? _IsHidden;

	public bool IsHidden => _IsHidden ??= (js as IJSInProcessRuntime)?.Invoke<string?>("localStorage.getItem", StorageKey) == Hidden;

	/// <summary>They were hidden or shown.</summary>
	public event Action? Changed;

	public void Set(bool isHidden)
	{
		if (IsHidden == isHidden)
		{
			return;
		}

		_IsHidden = isHidden;
		(js as IJSInProcessRuntime)?.InvokeVoid("localStorage.setItem", StorageKey, isHidden ? Hidden : "shown");
		if (!isHidden)
		{
			// At once, because nothing in there can get the focus before.
			ModeDom.SetAttribute(js, PaneId, "hidden", null);
		}

		Changed?.Invoke();
	}

	/// <summary>Shows them if this field is there, because something leads to it.</summary>
	/// <param name="fieldId">The id of its element.</param>
	public void ShowFor(string fieldId)
	{
		if (IsHidden && ModeDom.Matches(js, fieldId, $"#{PaneId} *"))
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
