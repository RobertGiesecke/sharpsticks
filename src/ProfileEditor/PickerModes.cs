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
}
