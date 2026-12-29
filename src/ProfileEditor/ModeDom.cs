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

	/// <summary>Scrolls the element into view, if it isn't.</summary>
	public static void Reveal(IJSRuntime js, string elementId)
	{
		using var element = Find(js, elementId);
		element?.InvokeVoid("scrollIntoView", new Dictionary<string, string> { ["block"] = "nearest" });
	}

	/// <summary>Scrolls the element to the top of its list.</summary>
	public static void Top(IJSRuntime js, string elementId)
	{
		using var element = Find(js, elementId);
		element?.InvokeVoid("scrollIntoView", new Dictionary<string, string> { ["block"] = "start" });
	}

	/// <summary>How far a list is scrolled.</summary>
	public static double ScrollTop(IJSRuntime js, string elementId)
	{
		using var element = Find(js, elementId);
		return element?.GetValue<double>("scrollTop") ?? 0.0;
	}

	/// <summary>At least the height of anything on screen. A page that is zoomed out can be higher than the screen says.</summary>
	public static double ScreenHeight(IJSRuntime js) =>
		js is IJSInProcessRuntime browser ? Math.Max(browser.GetValue<double>("screen.height"), browser.GetValue<double>("innerHeight")) : 0.0;

	/// <param name="value">Null takes the attribute away.</param>
	public static void SetAttribute(IJSRuntime js, string elementId, string name, string? value)
	{
		using var element = Find(js, elementId);
		if (value is null)
		{
			element?.InvokeVoid("removeAttribute", name);
		}
		else
		{
			element?.InvokeVoid("setAttribute", name, value);
		}
	}

	public static string? GetAttribute(IJSRuntime js, string elementId, string name)
	{
		using var element = Find(js, elementId);
		return element?.Invoke<string?>("getAttribute", name);
	}

	/// <summary>Whether a CSS selector fits the element.</summary>
	public static bool Matches(IJSRuntime js, string elementId, string selector)
	{
		using var element = Find(js, elementId);
		return element?.Invoke<bool>("matches", selector) == true;
	}

	/// <summary>Whether a popup is open that the element isn't in.</summary>
	public static bool IsBehindDialog(IJSRuntime js, string elementId)
	{
		const string dialogs = ".pick-back, .search-back, .dv-back, .pp-back, .history-back";
		if (js is not IJSInProcessRuntime browser)
		{
			return false;
		}

		using var open = browser.Invoke<IJSInProcessObjectReference?>("document.querySelector", dialogs);
		if (open is null)
		{
			return false;
		}

		using var element = Find(js, elementId);
		using var own = element?.Invoke<IJSInProcessObjectReference?>("closest", dialogs);
		return own is null;
	}

	/// <summary>The id of the element that fits the selector and is at a point of the window.</summary>
	public static string? IdAt(IJSRuntime js, double x, double y, string selector)
	{
		using var top = (js as IJSInProcessRuntime)?.Invoke<IJSInProcessObjectReference?>("document.elementFromPoint", x, y);
		using var found = top?.Invoke<IJSInProcessObjectReference?>("closest", selector);
		return found?.GetValue<string?>("id");
	}

	private static IJSInProcessObjectReference? Find(IJSRuntime js, string elementId) =>
		(js as IJSInProcessRuntime)?.Invoke<IJSInProcessObjectReference?>("document.getElementById", elementId);
}
