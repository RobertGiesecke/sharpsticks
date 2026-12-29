using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>The place of an element in the window, as the browser reports it.</summary>
public sealed class DetailsRect
{
	public double Left { get; set; }
	public double Top { get; set; }
	public double Width { get; set; }
	public double Height { get; set; }

	/// <summary>Where the element is.</summary>
	public static DetailsRect Of(IJSRuntime js, string elementId)
	{
		using var element = ((IJSInProcessRuntime)js).Invoke<IJSInProcessObjectReference>("document.getElementById", elementId);
		return element.Invoke<DetailsRect>("getBoundingClientRect");
	}

	/// <summary>
	/// Where the element is. All further events of the pointer go to it, so that a drag can leave it.
	/// Calls the browser's own functions, so it needs no script file.
	/// </summary>
	public static DetailsRect Capture(IJSRuntime js, string elementId, long pointerId)
	{
		// The page runs in the browser, so the call is made before the event ends.
		using var element = ((IJSInProcessRuntime)js).Invoke<IJSInProcessObjectReference>("document.getElementById", elementId);
		try
		{
			element.InvokeVoid("setPointerCapture", pointerId);
		}
		catch (JSException)
		{
			// The pointer is up already. The drag then ends with the next event.
		}

		return element.Invoke<DetailsRect>("getBoundingClientRect");
	}
}
