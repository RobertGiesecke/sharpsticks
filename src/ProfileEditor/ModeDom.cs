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

	/// <summary>
	/// Whether the event that is handled right now came from such an element. The handlers before this one may have
	/// taken the element out of the page already, together with the focus.
	/// </summary>
	public static bool IsFrom(IJSRuntime js, string selector)
	{
		if (js is not IJSInProcessRuntime browser)
		{
			return false;
		}

		using var target = EventTarget(browser);
		return target?.Invoke<bool>("matches", selector) == true;
	}

	/// <summary>
	/// The element of the event that is handled right now. In two steps, because "window.event.target" gives that of the
	/// first event ever after: Blazor keeps the object before the last dot for the next call.
	/// </summary>
	public static IJSInProcessObjectReference? EventTarget(IJSInProcessRuntime browser)
	{
		using var current = browser.GetValue<IJSInProcessObjectReference?>("window.event");
		return current?.GetValue<IJSInProcessObjectReference?>("target");
	}

	/// <summary>Where keys and clicks go right now, for a window that listens for keys (<see cref="ListenRule"/>).</summary>
	/// <param name="js">The browser.</param>
	/// <param name="ownField">The id of the window's own text field. What is typed there is heard too.</param>
	public static PageFocus FocusOf(IJSRuntime js, string? ownField = null)
	{
		if (js is not IJSInProcessRuntime browser)
		{
			return PageFocus.Page;
		}

		if (!browser.Invoke<bool>("document.hasFocus"))
		{
			return PageFocus.Away;
		}

		using var active = browser.GetValue<IJSInProcessObjectReference?>("document.activeElement");
		return active?.Invoke<bool>("matches", "input, textarea, select, [contenteditable]") == true && active.GetValue<string?>("id") != ownField
			? PageFocus.OtherField
			: PageFocus.Page;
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
		return element is null ? null : BoxOf(element);
	}

	private static ModeBox BoxOf(IJSInProcessObjectReference element)
	{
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

	/// <summary>What is selected in a text field. Both ends are the same if it is only the caret.</summary>
	public static (int From, int To)? Selection(IJSRuntime js, string elementId)
	{
		using var element = Find(js, elementId);
		return element is null ? null : (element.GetValue<int>("selectionStart"), element.GetValue<int>("selectionEnd"));
	}

	/// <summary>Selects a part of a text field, or moves the caret.</summary>
	public static void Select(IJSRuntime js, string elementId, int from, int to)
	{
		using var element = Find(js, elementId);
		element?.InvokeVoid("setSelectionRange", from, to);
	}

	/// <summary>A part of the page has done what the key is for, so the page itself has nothing left to do.</summary>
	public static bool IsPrevented(IJSRuntime js)
	{
		using var current = (js as IJSInProcessRuntime)?.GetValue<IJSInProcessObjectReference?>("window.event");
		return current?.GetValue<bool>("defaultPrevented") == true;
	}

	/// <summary>Nothing has the focus, for example because what had it is gone or off.</summary>
	public static bool HasNoFocus(IJSRuntime js)
	{
		using var active = (js as IJSInProcessRuntime)?.GetValue<IJSInProcessObjectReference?>("document.activeElement");
		return active?.Invoke<bool>("matches", "body, #frame") != false;
	}

	/// <summary>
	/// Whether somebody who looks at the page sees the element: it is there, and neither the window nor the list or pane around
	/// it is scrolled away from its middle.
	/// </summary>
	/// <param name="selector">The first element that fits it counts.</param>
	public static bool IsSeen(IJSRuntime js, string selector)
	{
		if (js is not IJSInProcessRuntime browser)
		{
			return false;
		}

		using var element = browser.Invoke<IJSInProcessObjectReference?>("document.querySelector", selector);
		if (element?.Invoke<bool>("checkVisibility") != true)
		{
			return false;
		}

		using var pane = element.Invoke<IJSInProcessObjectReference?>("closest", ".rt-scroll, .ctl-list, .pf-scroll, .ext-scroll, main, nav, aside");
		var (box, around) = (BoxOf(element), pane is null ? (ModeBox?)null : BoxOf(pane));
		var middle = (box.Top + box.Bottom) / 2.0;
		return middle >= Math.Max(0.0, around?.Top ?? 0.0) && middle <= Math.Min(browser.GetValue<double>("innerHeight"), around?.Bottom ?? double.MaxValue);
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

	/// <summary>
	/// Shows where a link to a section of a page has led, also if nothing had to scroll: its first field gets the focus,
	/// and its heading, whose id ends with "-title", is marked for a moment by the CSS of [data-arrived].
	/// </summary>
	/// <returns>False if the section has no field yet.</returns>
	public static bool Arrive(IJSRuntime js, string sectionId)
	{
		using var section = Find(js, sectionId);
		if (section is null)
		{
			return false;
		}

		// Of a choice, the one that is chosen: Tab and the arrows go on from there.
		using var chosen = section.Invoke<IJSInProcessObjectReference?>("querySelector", "input[type=radio]:checked");
		using var first = section.Invoke<IJSInProcessObjectReference?>("querySelector", "input:not(:disabled), select:not(:disabled)");
		(chosen ?? first)?.InvokeVoid("focus");
		Top(js, sectionId);
		Mark(js, $"{sectionId}-title");
		return first is not null;
	}

	/// <summary>Focuses the field a link has led to and marks it for a moment.</summary>
	/// <returns>False if it isn't there.</returns>
	public static bool ArriveAt(IJSRuntime js, string fieldId)
	{
		using var field = Find(js, fieldId);
		if (field is null)
		{
			return false;
		}

		field.InvokeVoid("focus");
		Mark(js, fieldId);
		return true;
	}

	/// <summary>Marks an element for a moment, by the CSS of [data-arrived].</summary>
	private static void Mark(IJSRuntime js, string elementId)
	{
		using (var before = js is IJSInProcessRuntime browser ? browser.Invoke<IJSInProcessObjectReference?>("document.querySelector", "[data-arrived]") : null)
		{
			before?.InvokeVoid("removeAttribute", "data-arrived");
		}

		// The browser has to see it without the mark, or the mark of a second link to the same place does not start again.
		_ = Box(js, elementId);
		SetAttribute(js, elementId, "data-arrived", string.Empty);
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

	/// <summary>The dash in a check box that is on for some and off for others. Only a script can set it.</summary>
	public static void SetMixed(IJSRuntime js, string elementId, bool isMixed)
	{
		using var element = Find(js, elementId);
		element?.SetValue("indeterminate", isMixed);
	}

	public static string? GetAttribute(IJSRuntime js, string elementId, string name)
	{
		using var element = Find(js, elementId);
		return element?.Invoke<string?>("getAttribute", name);
	}

	/// <summary>The text of the element and of everything in it. Null if there is no such element.</summary>
	public static string? Text(IJSRuntime js, string elementId)
	{
		using var element = Find(js, elementId);
		return element?.GetValue<string?>("textContent");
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
		const string dialogs = ".pick-back, .search-back, .dv-back, .pp-back, .history-back, .menu-back";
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
