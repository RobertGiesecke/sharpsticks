using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

// Says what Undo and Redo have done where nobody can see it. The page doesn't go there by itself: whoever takes back
// several steps in a row would be sent from tab to tab.
public partial class Editor
{
	/// <summary>There is one notice for all steps: the next one takes the place of the one before.</summary>
	private const string UndoneNotice = "undone";

	private UndoneStep? _KnownStep;

	/// <summary>It has happened, but the page isn't drawn yet.</summary>
	private UndoneStep? _StepToSay;
	private Place? _PlaceBeforeStep;

	/// <summary>Another profile is shown. What was undone there before is known.</summary>
	private void ForgetStep(Workspace work)
	{
		(_KnownStep, _StepToSay) = (work.Undone, null);
		_Notices.Dismiss(UndoneNotice);
	}

	private void TakeStep(Workspace work)
	{
		if (ReferenceEquals(work.Undone, _KnownStep))
		{
			return;
		}

		// A modifier that is back is selected again, as it was before it was removed.
		if (_Tab == EditorTab.Modifiers && work.Undone is { } undone
		    && undone.After.Curves?.Keys.FirstOrDefault(id => undone.Before.Curves?.ContainsKey(id) != true) is { } back)
		{
			PaneSelection.Of(work).SelectModifier(back);
		}

		// A sentence about the step itself says more than what it has changed.
		(_KnownStep, _StepToSay) = (work.Undone, work.Notice is null ? work.Undone : null);
		if (_StepToSay is null)
		{
			_Notices.Dismiss(UndoneNotice);
		}
		else
		{
			_PlaceBeforeStep = _History.Current?.Place;
		}
	}

	/// <summary>The page shows the state after the step now, so it is known what of it can be seen.</summary>
	private void SayStep(Workspace work, Place here)
	{
		if (_StepToSay is not { } step)
		{
			return;
		}

		_StepToSay = null;
		var showsPrecision = PaneSelection.Of(work).ShowsPrecision;
		var hidden = UndoneSpot.Of(work, step, here).RemoveAll(spot => spot.IsInSight(here, _PlaceBeforeStep, showsPrecision, selector => ModeDom.IsSeen(Js, selector)));
		if (hidden.IsEmpty || UndoneText.Of(work, step) is not { } text)
		{
			_Notices.Dismiss(UndoneNotice);
			return;
		}

		// What is gone leads to where it was. So does what is still there, if there is any.
		var goal = hidden.FirstOrDefault(static spot => spot is { IsGone: false, Place: not null }) ?? hidden.FirstOrDefault(static spot => spot.Place is not null);
		_Notices.Show(NoticeKind.Done, text.Text, UndoneNotice, null,
			goal is null ? [] : [new("Show", goal.IsGone ? "Go to where it was." : "Go to it.", () => ShowSpotAsync(goal)) { Name = step.IsRedo ? "Show what was redone" : "Show what was undone", Closes = true }],
			text.Changes);
	}

	private async Task ShowSpotAsync(UndoneSpot spot)
	{
		if (_Work is not { } work)
		{
			return;
		}

		if (spot.IsPrecision is { } isPrecision)
		{
			PaneSelection.Of(work).ShowsPrecision = isPrecision;
		}

		await GoToFieldAsync(spot.Place!, spot.IsGone ? null : spot.Field, marks: true);
		if (spot is { IsGone: false, Field: { } field })
		{
			// Not everything that shows a value can take the focus, which would have scrolled there.
			ModeDom.Reveal(Js, field);
		}
	}

	/// <summary>What the buttons would do. It takes a comparison of two profiles, so it is no title that is drawn with every edit.</summary>
	private string? LateTip(string button)
	{
		var isRedo = button == "redo";
		return _Work is { } work && work.Next(isRedo) is { } step && UndoneText.Tip(work, step) is { } text ? $"{text} ({(isRedo ? "Ctrl+Y or Ctrl+Shift+Z" : "Ctrl+Z")})" : null;
	}
}