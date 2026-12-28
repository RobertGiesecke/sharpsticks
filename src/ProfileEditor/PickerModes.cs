using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Asks for the button that switches to a mode.</summary>
public static class PickerModes
{
	/// <param name="work">The profile. The button is for the mode being edited.</param>
	/// <param name="controlId">The entry whose button changes. Null for a mode that has none.</param>
	public static PickerPage Button(Workspace work, string? controlId)
	{
		var id = work.Layer.Id;
		return PickerControls.Input(work, $"Button that switches to {ModeTree.Name(work.Layer)}", PickerControls.IsButton, picked =>
		{
			work.Edit(document => ModeEdits.SetButton(picked.Apply(document), id, controlId, (ButtonSourceDto)picked.Value));
			return null;
		});
	}
}
