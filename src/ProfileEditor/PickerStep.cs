using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The questions of modifiers that need to know a control first.</summary>
public static class PickerStep
{
	/// <summary>Asks for the button of "only while a button is held".</summary>
	/// <param name="work">The profile.</param>
	/// <param name="done">Gets the button, and what has to be done to the profile before it is used.</param>
	public static PickerPage While(Workspace work, Action<ButtonSourceDto, Func<ProfileDocument, ProfileDocument>?> done) =>
		PickerControls.Input(work, "Only while which button is held?", static control => control is ButtonSourceDto, picked =>
		{
			done((ButtonSourceDto)picked.Value, picked.Prepare);
			return null;
		});

	/// <summary>Asks for the axis of "value of another axis".</summary>
	/// <param name="work">The profile.</param>
	/// <param name="done">Gets the modifier, and what has to be done to the profile before it is used.</param>
	public static PickerPage ValueOf(Workspace work, Action<ModifierDto, Func<ProfileDocument, ProfileDocument>?> done) =>
		PickerControls.Input(work, "The value of which axis?", PickerControls.IsPosition, picked =>
		{
			var source = picked.Value is DeviceAxisSourceDto axis && RouteReading.KnownRange(work.Document, axis) is { } known ? known : (AxisSourceDto)picked.Value;
			done(ModifierStages.ValueOf(source), picked.Prepare);
			return null;
		});
}