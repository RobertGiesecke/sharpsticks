using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What makes a new state: the buttons of the States tab, those of an axis or a button, and the search.</summary>
public static class PickerStates
{
	/// <summary>How far the mouse has moved is no position, so no zone of it can be shown.</summary>
	public static bool IsAxis(object control) => control is AxisSourceDto and not MouseAxisSourceDto;

	/// <summary>Whether the control can have a state of its own.</summary>
	public static bool CanHave(object? control) => control is not null && (IsAxis(control) || control is ButtonSourceDto);

	/// <summary>Asks for the axis of a new zone.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="added">Gets the id of the state.</param>
	public static PickerPage AddZone(Workspace work, Action<string> added) => PickerControls.Input(work, "Axis for the zone", IsAxis, picked =>
	{
		added(Add(work, document => States.AddZone(picked.Apply(document), (AxisSourceDto)picked.Value)));
		return null;
	});

	/// <summary>Asks for the button that switches a new state.</summary>
	/// <inheritdoc cref="AddZone"/>
	public static PickerPage AddButton(Workspace work, Action<string> added) => PickerControls.Input(work, "Button for the state", PickerControls.IsButton, picked =>
	{
		added(Add(work, document => States.AddButton(picked.Apply(document), (ButtonSourceDto)picked.Value)));
		return null;
	});

	public static string AddProgram(Workspace work) => Add(work, States.AddProgram);

	/// <summary>A state of this axis or button, or the one that is there already.</summary>
	public static string AddFor(Workspace work, object control) =>
		Add(work, document => control is AxisSourceDto axis ? States.AddZone(document, axis) : States.AddButton(document, (ButtonSourceDto)control));

	/// <summary>Another axis or button for a state that is there.</summary>
	public static PickerPage ChangeInput(Workspace work, string id)
	{
		var isZone = States.Find(work.Document, id)?.Type == BuiltInSources.AxisZone;
		return PickerControls.Input(work, isZone ? "Axis for the zone" : "Button for the state",
			control => (isZone ? IsAxis(control) : PickerControls.IsButton(control)) && !ProfileIds.Comparer.Equals(ComputedInputs.IdIn(control), id),
			picked =>
			{
				work.Edit(document => States.WithInput(picked.Apply(document), id, picked.Value, work.Kinds));
				return null;
			});
	}

	/// <summary>Where the page shows a state.</summary>
	public static Place PlaceOf(Workspace work, string id) => new()
	{
		Profile = work.ProfileId, Mode = work.Layer.Id, Tab = EditorTab.Inputs, Group = States.Group, Origin = ComputedInputs.Origin(id),
	};

	internal static string Add(Workspace work, Func<ProfileDocument, (ProfileDocument Document, string Id)> add)
	{
		var id = string.Empty;
		work.EndStep();
		work.Edit(document =>
		{
			(document, id) = add(document);
			return document;
		});
		return id;
	}
}
