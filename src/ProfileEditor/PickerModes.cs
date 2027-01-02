using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Asks when a mode is active.</summary>
internal static class PickerModes
{
	private const string CycleNeedsButton = "Several modes share the button here. Make a state of the expression, and choose that.";

	/// <param name="work">The profile. It is about the mode being edited.</param>
	/// <param name="controlId">The entry that changes. Null for a mode that has none.</param>
	public static PickerPage When(Workspace work, string? controlId)
	{
		var id = work.Layer.Id;
		var isBegun = false;
		var source = ModeTree.Controls(work.Document, id).FirstOrDefault(control => ProfileIds.Comparer.Equals(control.Id, controlId))?.Source;
		var isCycle = ModeTree.Controls(work.Document, id).Any(control => control is CycleLayersDto && ProfileIds.Comparer.Equals(control.Id, controlId));
		return PickerControls.InputOfCondition(work, $"When is {ModeTree.Name(work.Layer)} active?", PickerControls.IsButton, picked =>
		{
			work.Edit(document => ModeEdits.SetButton(picked.Apply(document), id, controlId, PressWays.Replaced(source, (ButtonSourceDto)picked.Value)));
			if (work.Condition is not null)
			{
				work.SelectCondition(null);
			}

			return null;
		}) with
		{
			Above = PickerExpressions.Custom(typed =>
			{
				isBegun = true;
				work.SelectCondition(new(id, controlId) { Typed = typed });
				return null;
			}, isCycle ? CycleNeedsButton : null),
			InUse = PickerExpressions.InUse(work.Document, source),
			Next = () => isBegun ? ModeCondition.FieldId : null,
		};
	}

	/// <summary>Asks for a button that goes back to the mode before.</summary>
	/// <param name="controlId">The entry that changes. Null adds one.</param>
	public static PickerPage Back(Workspace work, string? controlId)
	{
		var source = ModeBacks.Of(work.Document).FirstOrDefault(back => ProfileIds.Comparer.Equals(back.Id, controlId))?.Source;
		return PickerControls.InputOfCondition(work, "Which button goes back to the mode before?", PickerControls.IsButton, picked =>
		{
			work.Edit(document => ModeBacks.SetButton(picked.Apply(document), controlId, PressWays.Replaced(source, (ButtonSourceDto)picked.Value)));
			if (!ProfileIds.IsMain(work.LayerId))
			{
				// Asked for by the search: this is where it is now.
				work.SelectLayer(LayerDto.MainId);
			}

			return null;
		}) with
		{
			Above = PickerExpressions.Custom(static _ => null, "This needs a button. Make a state of the expression, and choose that."),
			InUse = PickerExpressions.InUse(work.Document, source),
		};
	}

	/// <summary>Asks for what pauses the profile while it is on.</summary>
	public static PickerPage Pause(Workspace work)
	{
		var isBegun = false;
		return PickerControls.InputOfCondition(work, "What pauses the profile while it is on?", PickerControls.IsButton, picked =>
		{
			work.Edit(document => picked.Apply(document) with { PausedWhile = PressWays.Replaced(document.PausedWhile, (ButtonSourceDto)picked.Value) });
			PauseCondition.Close(work);
			return null;
		}) with
		{
			Above = PickerExpressions.Custom(typed =>
			{
				isBegun = true;
				work.SelectCondition(ConditionPlace.Pause with { Typed = typed });
				return null;
			}),
			InUse = PickerExpressions.InUse(work.Document, work.Document.PausedWhile),
			Next = () => isBegun ? PauseCondition.FieldId : null,
		};
	}
}
