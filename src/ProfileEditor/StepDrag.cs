using System.Collections.Immutable;
using System.Globalization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace SharpSticks.ProfileEditor;

/// <summary>Where a dragged step is taken from and where it would land now.</summary>
/// <param name="List">The number of the list it comes from.</param>
/// <param name="TargetIndex">The place in the target list before the step is taken out of its own.</param>
public sealed record StepPress(int List, int Index, double X, double Y)
{
	public bool IsDragging { get; init; }
	public int? Target { get; init; }
	public int TargetIndex { get; init; }
	public bool IsCopy { get; init; }

	/// <summary>Why it can't go where the pointer is. Null if it can, or if there is no list.</summary>
	public string? Refusal { get; init; }
	public double PointerX { get; init; }
	public double PointerY { get; init; }
}

/// <summary>
/// Dragging steps with the mouse within a list and between the lists of one container, with Ctrl to copy. The
/// lists are numbered from the top.
/// </summary>
/// <param name="containerId">The element around all lists. It gets the pointer while a step is dragged. Null if the lists stand apart, with other things between them.</param>
/// <param name="listId">The element of a list.</param>
/// <param name="stepId">The element of a step of a list.</param>
/// <param name="lengths">How many steps each list has now.</param>
public sealed class StepDrag(string? containerId, Func<int, string> listId, Func<int, int, string> stepId, Func<ImmutableArray<int>> lengths)
{
	private const double DragDistance = 5;

	/// <summary>Why a step can't go to a list. Null if it can, as every one if this isn't set.</summary>
	public Func<StepPress, int, string?>? WhyNot { get; init; }

	public StepPress? Press { get; private set; }

	/// <summary>The drag that is shown, once the pointer has moved a little.</summary>
	public StepPress? Shown => Press is { IsDragging: true } ? Press : null;

	public void Down(PointerEventArgs args, int list, int index) => Press = args.Button == 0 ? new(list, index, args.ClientX, args.ClientY) : null;

	public void Cancel() => Press = null;

	public void Move(IJSRuntime js, PointerEventArgs args)
	{
		if (Press is not { } press)
		{
			return;
		}

		if (args.Buttons == 0)
		{
			// Released outside of the pane, which gets no event for that before the drag starts.
			Press = null;
			return;
		}

		if (!press.IsDragging)
		{
			if (Math.Abs(args.ClientX - press.X) + Math.Abs(args.ClientY - press.Y) < DragDistance)
			{
				return;
			}

			ModeDom.Capture(js, containerId ?? listId(press.List), args.PointerId);
		}

		var counts = lengths();
		var target = containerId is null ? Nearest(js, args, counts.Length) : InContainer(js, args, counts.Length);
		var refusal = target is { } wanted ? WhyNot?.Invoke(press, wanted) : null;
		if (refusal is not null)
		{
			target = null;
		}

		var targetIndex = target is { } list
			? Enumerable.Range(0, counts[list]).Count(index => ModeDom.Box(js, stepId(list, index)) is { } row && args.ClientY > (row.Top + row.Bottom) / 2)
			: 0;
		Press = press with
		{
			IsDragging = true,
			Target = target,
			TargetIndex = targetIndex,
			Refusal = refusal,
			IsCopy = args.CtrlKey || args.MetaKey,
			PointerX = args.ClientX,
			PointerY = args.ClientY,
		};
	}

	private int? InContainer(IJSRuntime js, PointerEventArgs args, int count)
	{
		if (ModeDom.Box(js, containerId!) is not { } box
		    || args.ClientX <= box.Left - 20 || args.ClientX >= box.Right + 20
		    || args.ClientY <= box.Top - 24 || args.ClientY >= box.Bottom + 24)
		{
			return null;
		}

		for (var number = 0; number < count - 1; number++)
		{
			if (ModeDom.Box(js, listId(number)) is { } bounds && args.ClientY < bounds.Bottom + 4)
			{
				return number;
			}
		}

		return count - 1;
	}

	private int? Nearest(IJSRuntime js, PointerEventArgs args, int count)
	{
		var (nearest, distance) = ((int?)null, 24.0);
		for (var number = 0; number < count; number++)
		{
			if (ModeDom.Box(js, listId(number)) is { } box && args.ClientX > box.Left - 20 && args.ClientX < box.Right + 20
			    && Math.Max(box.Top - args.ClientY, args.ClientY - box.Bottom) is var away && away < distance)
			{
				(nearest, distance) = (number, Math.Max(away, 0.0));
			}
		}

		return nearest;
	}

	/// <summary>Ends the drag. The result is the drag to carry out, with whether it copies, or null.</summary>
	public StepPress? Up(PointerEventArgs args)
	{
		var press = Press;
		Press = null;
		return press is { IsDragging: true, Target: not null } && press.Index < lengths()[press.List]
			? press with { IsCopy = args.CtrlKey || args.MetaKey }
			: null;
	}

	/// <summary>The line that shows where the step would land, and the step itself faded while it moves.</summary>
	public string? Style(int list, int index, int count)
	{
		if (Shown is not { } drag)
		{
			return null;
		}

		var opacity = drag.List == list && drag.Index == index && !drag.IsCopy ? "opacity: .45; " : string.Empty;
		var line = drag.Target != list ? string.Empty
			: drag.TargetIndex == index ? "box-shadow: 0 -3px 0 -1px var(--ac)"
			: drag.TargetIndex == index + 1 && index == count - 1 ? "box-shadow: 0 3px 0 -1px var(--ac)"
			: string.Empty;
		return opacity + line;
	}

	/// <summary>The style of the title of a list that is empty and would get the step.</summary>
	public string? TitleStyle(int list, int count) => Shown?.Target == list && count == 0 ? "box-shadow: 0 2px 0 var(--ac)" : null;

	/// <summary>Where the note beside the pointer goes.</summary>
	public string GhostStyle => Shown is { } drag
		? string.Create(CultureInfo.InvariantCulture, $"left: {drag.PointerX + 14:0.#}px; top: {drag.PointerY + 10:0.#}px")
		: string.Empty;
}
