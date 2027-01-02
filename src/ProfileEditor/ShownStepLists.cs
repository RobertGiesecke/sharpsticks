using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// The lists of steps that the details show at the same time. Each is inside the selected step of the one before it. A step
/// can be dragged from one to another.
/// </summary>
public sealed class ShownStepLists
{
	private readonly List<DetailsSteps> _Shown = [];

	public ShownStepLists() =>
		Drag = new(null, number => _Shown[number].ListId, (number, index) => _Shown[number].RowId(index), () => [.._Shown.Select(static list => list.Steps.Length)])
		{
			WhyNot = WhyNot,
		};

	public StepDrag Drag { get; }

	public int Count => _Shown.Count;

	public int NumberOf(DetailsSteps list) => _Shown.IndexOf(list);

	public void Add(DetailsSteps list)
	{
		Drag.Cancel();
		// The key of a list begins with that of the list around it.
		var at = _Shown.FindIndex(other => other.Key.Length > list.Key.Length);
		_Shown.Insert(at < 0 ? _Shown.Count : at, list);
		Refresh(list);
	}

	public void Remove(DetailsSteps list)
	{
		if (_Shown.Remove(list))
		{
			Drag.Cancel();
			Refresh(list);
		}
	}

	/// <summary>Something of the drag, or the number of lists, is different. The caller shows that by itself.</summary>
	public void Refresh(DetailsSteps caller)
	{
		foreach (var list in _Shown)
		{
			if (list != caller)
			{
				list.Refresh();
			}
		}
	}

	/// <summary>Why a step can't go to another list. Null if it can.</summary>
	private string? WhyNot(StepPress press, int target)
	{
		var (from, to) = (_Shown[press.List], _Shown[target]);
		if (from == to || press.Index >= from.Steps.Length)
		{
			return null;
		}

		// A list further inside is in the selected step.
		return target > press.List && press.Index == from.Selected ? "Can’t go into itself"
			: SharedAround(to.Work.Document, to.Path) is { } id && DetailsCurves.IsUsedBy(to.Work.Document, from.Steps[press.Index], id) ? "Can’t go into a list that it uses"
			: null;
	}

	private int? _FocusIn;
	private string? _FocusInNew;

	/// <summary>The list with this key begins now, with a step that was added. That has the focus then, or its select if it is no list.</summary>
	public void Begin(string key) => _FocusInNew = key;

	/// <summary>Whether a list has just got a step from <see cref="Move"/> or <see cref="Begin"/>, which has the focus then. Only once.</summary>
	public bool TakesFocus(DetailsSteps list)
	{
		if (TakesFocus(list.Key))
		{
			return true;
		}

		if (_FocusIn is not { } number || number != NumberOf(list))
		{
			return false;
		}

		_FocusIn = null;
		return true;
	}

	/// <summary>The same for the place of a list by its key.</summary>
	public bool TakesFocus(string key)
	{
		if (_FocusInNew != key)
		{
			return false;
		}

		_FocusInNew = null;
		return true;
	}

	/// <summary>Whether there is a list above (-1) or below (1) this one.</summary>
	public bool HasNext(DetailsSteps list, int by) => NumberOf(list) + by >= 0 && NumberOf(list) + by < _Shown.Count;

	/// <summary>Why <see cref="Move"/> can't be done, as the reason of a menu. Null if it can.</summary>
	public string? WhyNot(DetailsSteps list, int index, int by) =>
		WhyNot(new StepPress(NumberOf(list), index, 0.0, 0.0), NumberOf(list) + by) is { } why ? $"it {char.ToLowerInvariant(why[0])}{why[1..]}" : null;

	/// <summary>Moves a step to the list above (-1) or below (1), after the step that is selected there.</summary>
	public void Move(DetailsSteps list, int index, int by)
	{
		var target = NumberOf(list) + by;
		// With one step left the list around the other one is gone, so that has a lower number.
		_FocusIn = by > 0 && list.Steps.Length == 2 ? target - 1 : target;
		Drop(new(NumberOf(list), index, 0.0, 0.0) { Target = target, TargetIndex = _Shown[target].Selected + 1 });
	}

	/// <summary>The shared modifier that a list is in, the innermost one. A step that uses that one would lead back to itself there.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="path">Where the list is in the file.</param>
	internal static string? SharedAround(ProfileDocument document, string path) =>
		(document.Curves?.Keys ?? []).Where(id => path == $"curves.{id}" || path.StartsWith($"curves.{id}.", StringComparison.Ordinal)).MaxBy(static id => id.Length);

	/// <summary>Moves or copies a step from one list to another, as one step of undo. It is selected there.</summary>
	public void Drop(StepPress drag)
	{
		var (from, to) = (_Shown[drag.List], _Shown[drag.Target!.Value]);
		var (index, at, step, isInward) = (drag.Index, drag.TargetIndex, from.Steps[drag.Index], drag.Target > drag.List);

		// What is further inside goes first: its place is known by where it is now.
		if (isInward)
		{
			Arrive();
			Leave();
		}
		else
		{
			Leave();
			Arrive();
		}

		from.Work.Edit(document => isInward ? Take(Give(document)) : Give(Take(document)));

		ProfileDocument Take(ProfileDocument document) => drag.IsCopy ? document : from.Edit(document, steps => steps.RemoveAt(index));
		ProfileDocument Give(ProfileDocument document) => to.Edit(document, steps => steps.Insert(at, step));

		void Leave()
		{
			if (!drag.IsCopy)
			{
				var place = StepEdits.Remove(from.Steps, index, from.Selected).Place;
				from.View.StepsChanged(from.Key, new([], place(from.Selected) is >= 0 and var kept ? kept : Math.Max(index - 1, 0), place), from.Steps.Length - 1);
			}
		}

		void Arrive() => to.View.StepsChanged(to.Key, new([], at, old => old >= at ? old + 1 : old), to.Steps.Length + 1);
	}
}
