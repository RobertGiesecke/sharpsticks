using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>A part of the page that the user can hide. The browser remembers that for all profiles.</summary>
/// <param name="js">The browser.</param>
/// <param name="storageKey">Where it remembers it.</param>
/// <param name="elementId">What is hidden. It stays in the page with the attribute <c>hidden</c>.</param>
public abstract class HideablePane(IJSRuntime js, string storageKey, string elementId)
{
	private const string Hidden = "hidden";

	private bool? _IsHidden;

	protected IJSRuntime Js => js;

	public bool IsHidden => _IsHidden ??= (js as IJSInProcessRuntime)?.Invoke<string?>("localStorage.getItem", storageKey) == Hidden;

	/// <summary>It was hidden or shown.</summary>
	public event Action? Changed;

	public void Set(bool isHidden)
	{
		if (IsHidden == isHidden)
		{
			return;
		}

		_IsHidden = isHidden;
		(js as IJSInProcessRuntime)?.InvokeVoid("localStorage.setItem", storageKey, isHidden ? Hidden : "shown");
		if (!isHidden)
		{
			// At once, because nothing in there can get the focus before.
			ModeDom.SetAttribute(js, elementId, "hidden", null);
		}

		Changed?.Invoke();
	}
}
