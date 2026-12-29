using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// A step that is dragged out of its own pane and over the lists of steps of another one: from a macro route to
/// the mode's steps or back. The pane it comes from finds the place, and the pane it is over draws the line there.
/// </summary>
public static class StepDrop
{
	/// <summary>The lists of the mode pane.</summary>
	public const string Mode = "mode";

	/// <summary>The lists of a macro route.</summary>
	public const string Macro = "macro";

	/// <param name="Pane">The pane the step is over.</param>
	/// <param name="List">0 for the first list of that pane, 1 for the second.</param>
	/// <param name="Index">Before which step.</param>
	public readonly record struct Place(string Pane, int List, int Index);

	/// <summary>Where the dragged step would land in another pane. Null if it is over none.</summary>
	public static Place? Current { get; private set; }

	public static event Action? Changed;

	public static void Set(Place? place)
	{
		if (Current != place)
		{
			Current = place;
			Changed?.Invoke();
		}
	}

	/// <summary>The place under the pointer in the lists of a pane. Null if the pane isn't shown or the pointer is elsewhere.</summary>
	/// <param name="js">For the places of the elements.</param>
	/// <param name="args">Where the pointer is.</param>
	/// <param name="pane">Which pane.</param>
	/// <param name="counts">How many steps its two lists have.</param>
	public static Place? Find(IJSRuntime js, PointerEventArgs args, string pane, (int First, int Second) counts)
	{
		var (container, first, second) = pane == Mode ? ("mode-steps", "mode-enter", "mode-leave") : ("macro-steps", "macro-press", "macro-release");
		if (ModeDom.Box(js, container) is not { } box
		    || args.ClientX < box.Left - 8 || args.ClientX > box.Right + 8 || args.ClientY < box.Top - 12 || args.ClientY > box.Bottom + 12)
		{
			return null;
		}

		var isFirst = ModeDom.Box(js, first) is { } bounds && args.ClientY < bounds.Bottom + 4;
		var (list, count) = isFirst ? (first, counts.First) : (second, counts.Second);
		var index = Enumerable.Range(0, count).Count(step => ModeDom.Box(js, $"{list}-{step}") is { } row && args.ClientY > (row.Top + row.Bottom) / 2);
		return new(pane, isFirst ? 0 : 1, index);
	}

	/// <summary>The line in a list of the pane the step is over. Null if it is not over this one.</summary>
	public static string? Style(string pane, int list, int index, int count) => Current is { } place && place.Pane == pane && place.List == list
		? place.Index == index ? "box-shadow: 0 -3px 0 -1px var(--ac)"
		: place.Index == index + 1 && index == count - 1 ? "box-shadow: 0 3px 0 -1px var(--ac)"
		: null
		: null;

	/// <summary>The line under the title of an empty list.</summary>
	public static string? TitleStyle(string pane, int list, int count) =>
		count == 0 && Current is { } place && place.Pane == pane && place.List == list ? "box-shadow: 0 2px 0 var(--ac)" : null;
}
