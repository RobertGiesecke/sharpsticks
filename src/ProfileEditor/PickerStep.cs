using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Asks which modifier to add, and for the control that some of them need.</summary>
public static class PickerStep
{
	/// <summary>Asks for the step that comes after another modifier, or between two of them.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="path">Where the steps are in the file. In a shared modifier, those that have that one inside aren't offered.</param>
	/// <param name="done">Gets the step.</param>
	public static PickerPage Add(Workspace work, string path, Action<Picked<ModifierDto>> done)
	{
		var document = work.Document;
		var around = ShownStepLists.SharedAround(document, path);
		return new()
		{
			Title = "What should the new step do?",
			Items =
			[
				..BuiltIn(work, (step, _) => Done(step)),
				..SharedModifiers.Of(document).Where(other => around is null || SharedReferences.CanReplace(document, around, other.Id)).Select(other => new PickerItem
				{
					Text = other.Name, Sub = ModifierWords.About(work, other.Modifier), Category = ModifierWords.Kind(work, other.Modifier), Group = "With a name",
					Of = new CardSubject.Modifier(other.Id), Choose = () => Done(new(new CurveReferenceDto { Curve = other.Id })),
				}),
				..PickerCustom.Modifiers(work, (step, _) => Done(new(step))),
			],
		};

		PickerPage? Done(Picked<ModifierDto> step)
		{
			done(step);
			return null;
		}
	}

	/// <summary>The kinds that come with the editor, with their usual values.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="done">Gets the modifier and what its kind is called. Returns the next question or null.</param>
	public static IEnumerable<PickerItem> BuiltIn(Workspace work, Func<Picked<ModifierDto>, string, PickerPage?> done)
	{
		yield return Of("Curve", "changes how the output follows the input", () => done(new(new CurveDto()), "Curve")) with { Words = ["response curve"] };
		yield return Of(AxisModifierFields.PointsName, AxisModifierFields.PointsAbout, () => done(new(PointEdits.From(new())), AxisModifierFields.PointsName)) with { Words = ["response curve"] };
		yield return Of(SmoothingFields.Name, "calms an axis that jitters", () => done(new(new SmoothingDto()), SmoothingFields.Name));
		yield return Of("Blend with a lever…", "two curves, and a lever that moves between them", () => PickerBlend.Lever(work, lever =>
			done(new(new BlendedCurveDto { Normal = new CurveDto(), Precision = new CurveDto { Max = 0.5 }, Factors = [lever.Value] }, lever.Prepare), "Blend")));
		yield return Of("Only while a button is held…", "does nothing without the button", () => Button(work, button => done(new(ModifierStages.WhileHeld(null, (ButtonSourceDto)button.Value), button.Prepare), "While held")));
		yield return Of("Value of another axis…", "takes the place of what comes in", () => Axis(work, axis => done(axis, "Another axis")));
		yield return Of($"{AxisModifierFields.RoundName}…", AxisModifierFields.RoundAbout, () => Other(work, other => done(new(new RoundDeadzoneDto { Other = other.Value }, other.Prepare), AxisModifierFields.RoundName))) with { Words = ["radial", "deadzone"] };
		yield return Of(AxisModifierFields.TrimName, AxisModifierFields.TrimAbout, () => done(new(new TrimDto()), AxisModifierFields.TrimName)) with { Words = ["relative", "center"] };

		static PickerItem Of(string text, string about, Func<PickerPage?> choose) => new() { Text = text, Sub = about, Choose = choose };
	}

	/// <summary>Asks for the button of "only while a button is held".</summary>
	/// <param name="work">The profile.</param>
	/// <param name="done">Gets the button, and what has to be done to the profile before it is used.</param>
	public static PickerPage While(Workspace work, Action<ButtonSourceDto, Func<ProfileDocument, ProfileDocument>?> done) =>
		Button(work, picked =>
		{
			done((ButtonSourceDto)picked.Value, picked.Prepare);
			return null;
		});

	/// <summary>Asks for the axis of "value of another axis".</summary>
	/// <param name="work">The profile.</param>
	/// <param name="done">Gets the modifier, and what has to be done to the profile before it is used.</param>
	public static PickerPage ValueOf(Workspace work, Action<ModifierDto, Func<ProfileDocument, ProfileDocument>?> done) =>
		Axis(work, picked =>
		{
			done(picked.Value, picked.Prepare);
			return null;
		});

	/// <summary>Asks for the other axis of a stick, for a round deadzone.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="done">Gets the axis, as the modifiers read it.</param>
	public static PickerPage OtherAxis(Workspace work, Action<Picked<AxisSourceDto>> done) => Other(work, picked =>
	{
		done(picked);
		return null;
	});

	private static PickerPage Other(Workspace work, Func<Picked<AxisSourceDto>, PickerPage?> done) =>
		PickerControls.Input(work, "Which is the other axis of the stick?", PickerControls.IsPosition, picked => done(new((AxisSourceDto)picked.Value, picked.Prepare)));

	private static PickerPage Button(Workspace work, Func<Picked<object>, PickerPage?> done) =>
		PickerControls.Input(work, "Only while which button is held?", static control => control is ButtonSourceDto, done);

	private static PickerPage Axis(Workspace work, Func<Picked<ModifierDto>, PickerPage?> done) =>
		PickerControls.Input(work, "The value of which axis?", PickerControls.IsPosition, picked =>
		{
			var source = picked.Value is DeviceAxisSourceDto axis && RouteReading.KnownRange(work.Document, axis) is { } known ? known : (AxisSourceDto)picked.Value;
			return done(new(ModifierStages.ValueOf(source), picked.Prepare));
		});
}