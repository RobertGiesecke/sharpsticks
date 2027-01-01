using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Asks for the parts of an expression: states, buttons, modes and axes.</summary>
internal static class PickerExpressions
{
	public const string ModesGroup = "Modes";

	private static readonly PickerRefusal _NoNumbers = new("This version can’t compare numbers yet.") { IsSentence = true };

	/// <summary>Asks for something that is true or false, or for an axis.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="title">The question.</param>
	/// <param name="self">The state that the expression is of. Neither this one nor what reads it can be a part. Null if it is of something else.</param>
	/// <param name="done">Gets an <see cref="AxisSourceDto"/> or a <see cref="ButtonSourceDto"/>, and what the profile needs for it first.</param>
	public static PickerPage Part(Workspace work, string title, string? self, Action<object, Func<ProfileDocument, ProfileDocument>?> done)
	{
		var inputs = PickerControls.InputBut(work, title, control => (control is ButtonSourceDto || PickerStates.IsAxis(control)) && !Reads(work, control, self), picked =>
		{
			done(picked.Value, picked.Prepare);
			return null;
		}, control => WhyNot(work, control), WhyNot);
		var modes = PickerControls.Mode(work, title, picked =>
		{
			done(new LayerSourceDto { Layer = picked.Value }, picked.Prepare);
			return null;
		});
		// Not the main one, which is always active.
		var isState = inputs.Items.ToLookup(static item => item.Group == States.GroupName || item.Mark?.Line.IsState == true);
		return inputs with
		{
			Items =
			[
				..isState[true].Select(static item => item with { Group = States.GroupName }),
				..modes.Items.Skip(1).Select(static item => item with { Group = ModesGroup, Category = "Mode" }),
				..isState[false].Select(static item => item.Group.Length > 0 ? item : item with { Group = "Inputs" }),
			],
		};
	}

	/// <summary>Asks what an axis is compared with.</summary>
	public static PickerPage Other(Workspace work, CompareSourceDto compare, string? self, Action<AxisSourceDto?, Func<ProfileDocument, ProfileDocument>?> done)
	{
		var axes = PickerControls.InputBut(work, $"Compare {new RouteText(work.Document).Source(compare.Value).Full} with", control => PickerStates.IsAxis(control) && !control.Equals(compare.Value) && !Reads(work, control, self), picked =>
		{
			done((AxisSourceDto)picked.Value, picked.Prepare);
			return null;
		}, control => WhyNot(work, control), WhyNot);
		return compare.Other is null ? axes : axes with
		{
			Items = axes.Items.Insert(0, new()
			{
				Text = "A number", Choose = () =>
				{
					done(null, null);
					return null;
				},
			}),
		};
	}

	private static PickerRefusal? WhyNot(CustomSchema schema) => ProfileValidator.ReportsNumber(schema) ? _NoNumbers : null;

	public static PickerRefusal? WhyNot(Workspace work, object control) => control is ComputedAxisSourceDto axis && ComputedInputs.Schema(work.Kinds, ComputedInputs.Find(work.Document, axis.Source)) is { } schema ? WhyNot(schema) : null;

	/// <summary>Whether it is the state itself or reads it, also through others. An expression with it would be true because it is true.</summary>
	public static bool Reads(Workspace work, object control, string? self)
	{
		return self is not null && ComputedInputs.IdIn(control) is { } id && From(id, [with(ProfileIds.Comparer)]);

		bool From(string id, HashSet<string> seen) => ProfileIds.Comparer.Equals(id, self) || seen.Add(id) && ComputedInputs.Find(work.Document, id) is { } source
			&& ComputedInputs.Read(work.Kinds, source.Type, source.Package, source.Settings).Any(read => ComputedInputs.IdIn(read.Source) is { } inner && From(inner, seen));
	}
}
