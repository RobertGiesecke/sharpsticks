using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Changes to several modifiers one after the other. Each gives the steps, and where each of the old ones is among them.</summary>
public static class StepEdits
{
	public const string AddTip = "Another modifier after this one. It gets what this one gives.";

	/// <param name="Steps">The steps after the change.</param>
	/// <param name="Selected">The one that was added, moved or copied. After one was removed it is the one from before, or the one next to it if that is gone.</param>
	/// <param name="Place">Where an old step is now. -1 if it is gone.</param>
	public readonly record struct Edit(ImmutableArray<ModifierDto> Steps, int Selected, Func<int, int> Place);

	/// <summary>One modifier and another one after it. A straight line doesn't stay in front of it, unless the other one is a curve: two of them can be meant to be set one after the other.</summary>
	/// <param name="modifier">As it is in its place: a shared one stays shared. Null is a straight line.</param>
	/// <param name="step">The one after it.</param>
	/// <returns>The modifier, and which of its steps the new one is. 0 if it is no list.</returns>
	public static (ModifierDto Modifier, int Step) Start(ModifierDto? modifier, ModifierDto step) =>
		(modifier is null || modifier == new CurveDto()) && step is not CurveDto ? (step, 0) : (new ModifierChainDto { Steps = [modifier ?? new CurveDto(), step] }, 1);

	public static Edit Add(ImmutableArray<ModifierDto> steps, int at, ModifierDto step) => Insert(steps, at, step);

	/// <param name="steps">All steps.</param>
	/// <param name="at">The step to remove.</param>
	/// <param name="selected">The selected one. It stays selected if it isn't the one that goes.</param>
	public static Edit Remove(ImmutableArray<ModifierDto> steps, int at, int selected)
	{
		return new(steps.RemoveAt(at), selected == at ? Math.Clamp(at, 0, Math.Max(steps.Length - 2, 0)) : Place(selected), Place);

		int Place(int old) => old == at ? -1 : old > at ? old - 1 : old;
	}

	/// <param name="steps">All steps.</param>
	/// <param name="from">The step to move or copy.</param>
	/// <param name="to">In front of which step it goes, before it is taken out of its place.</param>
	/// <param name="copy">The step stays, and a copy goes there. One of a shared modifier is the same shared one.</param>
	/// <returns>Null if that changes nothing.</returns>
	public static Edit? Move(ImmutableArray<ModifierDto> steps, int from, int to, bool copy)
	{
		if (copy)
		{
			return Insert(steps, to, steps[from]);
		}

		if (to == from || to == from + 1)
		{
			return null;
		}

		var at = to > from ? to - 1 : to;
		return new(steps.RemoveAt(from).Insert(at, steps[from]), at, old =>
		{
			var without = old > from ? old - 1 : old;
			return old == from ? at : without >= at ? without + 1 : without;
		});
	}

	private static Edit Insert(ImmutableArray<ModifierDto> steps, int at, ModifierDto step) => new(steps.Insert(at, step), at, old => old >= at ? old + 1 : old);

	/// <summary>
	/// What is in the place of a list whose steps are others now. With one step left, that is this one. The list's name stays:
	/// it is the one that a shared list has for everything that uses it.
	/// </summary>
	/// <returns>Null for a straight line without a name.</returns>
	public static ModifierDto? With(ProfileDocument document, ModifierChainDto list, ImmutableArray<ModifierDto> steps)
	{
		if (steps.Length > 1)
		{
			return list with { Steps = steps };
		}

		var only = steps.IsEmpty ? new CurveDto() : steps[0];
		if (list.Name is null && list.AutoName is null)
		{
			return only == new CurveDto() ? null : only;
		}

		// A shared modifier that is only another shared one could not be changed under its own name, so it gets a copy.
		var own = ModifierStages.Resolve(document, only).Modifier ?? only;
		return own with { Name = list.Name, AutoName = list.AutoName };
	}
}