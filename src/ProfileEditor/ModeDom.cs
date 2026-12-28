using System.Text.Json;
using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>Where an element is in the window.</summary>
public readonly record struct ModeBox(double Left, double Top, double Right, double Bottom)
{
	public bool Contains(double x, double y) => x >= Left && x <= Right && y >= Top && y < Bottom;
}

/// <summary>The few things the mode pane needs from the browser that Blazor has no call for.</summary>
public static class ModeDom
{
	/// <summary>
	/// Keeps the browser from also handling the key, such as scrolling with an arrow. Blazor can only
	/// decide that before it knows the key. Call it before the first await of the handler.
	/// </summary>
	public static void PreventDefault(IJSRuntime js)
	{
		if (js is not IJSInProcessRuntime browser)
		{
			return;
		}

		using var current = browser.GetValue<IJSInProcessObjectReference>("window.event");
		current?.InvokeVoid("preventDefault");
	}

	/// <summary>The element gets all further events of the pointer, also outside of it.</summary>
	public static void Capture(IJSRuntime js, string elementId, long pointerId)
	{
		using var element = Find(js, elementId);
		try
		{
			element?.InvokeVoid("setPointerCapture", pointerId);
		}
		catch (JSException)
		{
			// The pointer was released in the meantime. Its "up" event ends the drag.
		}
	}

	public static ModeBox? Box(IJSRuntime js, string elementId)
	{
		using var element = Find(js, elementId);
		if (element is null)
		{
			return null;
		}

		// As JsonElement, because trimming could remove what the serializer needs of an own type.
		var box = element.Invoke<JsonElement>("getBoundingClientRect");
		return new(Side("left"), Side("top"), Side("right"), Side("bottom"));

		double Side(string name) => box.GetProperty(name).GetDouble();
	}

	public static void Focus(IJSRuntime js, string elementId, bool select = false)
	{
		using var element = Find(js, elementId);
		element?.InvokeVoid("focus");
		if (select)
		{
			element?.InvokeVoid("select");
		}
	}

	private static IJSInProcessObjectReference? Find(IJSRuntime js, string elementId) =>
		(js as IJSInProcessRuntime)?.Invoke<IJSInProcessObjectReference?>("document.getElementById", elementId);
}
