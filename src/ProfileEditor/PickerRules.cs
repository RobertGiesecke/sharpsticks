using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Asks for what a rule of an output waits for: anything that is on or off, or a mode.</summary>
internal static class PickerRules
{
	private const string ModesGroup = "Modes";

	/// <summary>Asks for the axis or the value that a rule follows. The mouse is left out: it has no place where it stays.</summary>
	public static PickerPage Along(Workspace work, string title, Action<AxisSourceDto, Func<ProfileDocument, ProfileDocument>?> done, AxisSourceDto? now = null) =>
		PickerControls.InputOfCondition(work, title, static control => control is AxisSourceDto and not MouseAxisSourceDto, picked =>
		{
			done((AxisSourceDto)picked.Value, picked.Prepare);
			return null;
		}, NumberKinds.Both) with { InUse = PickerExpressions.InUse(work.Document, now) };

	/// <param name="work">The profile.</param>
	/// <param name="title">The question.</param>
	/// <param name="now">What the rule waits for already.</param>
	/// <param name="done">Gets the answer, and what the profile needs for it first, such as a new input.</param>
	public static PickerPage When(Workspace work, string title, OutputConditionDto? now, Action<OutputConditionDto, Func<ProfileDocument, ProfileDocument>?> done)
	{
		var inputs = PickerControls.InputOfCondition(work, title, static control => control is ButtonSourceDto, picked => Done(new InputConditionDto { Source = (ButtonSourceDto)picked.Value }, picked.Prepare));
		var modes = PickerControls.Mode(work, title, picked => Done(new LayerConditionDto { Layer = picked.Value }, picked.Prepare));
		return inputs with
		{
			Above = PickerExpressions.Custom(typed => PickerExpressions.Begin(work, typed, isOfRoute: false, (tree, prepare) => Done(new InputConditionDto { Source = tree }, prepare))),
			InUse = now switch
			{
				InputConditionDto input => PickerExpressions.InUse(work.Document, input.Source),
				LayerConditionDto mode => PickerExpressions.InUse(mode.Layer),
				_ => null,
			},
			// The main one last: it always holds, so it only makes sense behind all other rules.
			Items = [..inputs.Items, ..modes.Items.Skip(1).Concat(modes.Items.Take(1)).Select((item, index) => item with
			{
				Group = ModesGroup, Category = "Mode", Sub = index == modes.Items.Length - 1 ? "always, unless a rule above it holds" : item.Sub,
			})],
		};

		PickerPage? Done(OutputConditionDto when, Func<ProfileDocument, ProfileDocument>? prepare)
		{
			done(when, prepare);
			return null;
		}
	}
}
