using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The questions of the tab Modifiers.</summary>
public static class ModifierPages
{
	/// <summary>Asks for the kind of a new shared modifier, for a blend also for its lever, and then for the name.</summary>
	/// <param name="done">Gets the id of the new one.</param>
	public static PickerPage New(Workspace work, Action<string> done)
	{
		return new()
		{
			Title = "What kind of modifier?",
			Items =
			[
				Of("Curve", "changes how the output follows the input", new CurveDto()),
				Of(SmoothingFields.Name, "calms an axis that jitters", new SmoothingDto()),
				new()
				{
					Text = "Blend…", Sub = "two curves, and a lever that moves between them", Category = "Built in",
					Choose = () => PickerBlend.Lever(work, lever => Name(new(new BlendedCurveDto { Normal = new CurveDto(), Precision = new CurveDto { Max = 0.5 }, Factors = [lever.Value] }, lever.Prepare), "Blend")),
				},
				..PickerCustom.Modifiers(work, (modifier, name) => Name(new(modifier), name)),
			],
		};

		PickerItem Of(string text, string about, ModifierDto modifier) => new() { Text = text, Sub = about, Category = "Built in", Choose = () => Name(new(modifier), text) };

		PickerPage Name(Picked<ModifierDto> picked, string kind)
		{
			var usual = SharedModifiers.FreeName(work.Document, kind);
			return new()
			{
				Title = "What is it called?",
				IsText = true,
				Hint = "Type a name.",
				Start = usual,
				Create = typed => typed.Trim() is not { Length: > 0 } wished ? [] :
				[
					new()
					{
						// A name that is taken gets a number.
						Text = $"New modifier “{SharedModifiers.FreeName(work.Document, wished)}”", Sub = "Nothing uses it yet.", IsNew = true,
						Choose = () =>
						{
							var id = ModeEdits.NewId(work.Document, "c");
							work.EndStep();
							work.Edit(document => SharedModifiers.With(picked.Apply(document), id, picked.Value, SharedModifiers.FreeName(document, wished)));
							done(id);
							return null;
						},
					},
				],
			};
		}
	}

	/// <summary>Asks what takes the place of one that is used.</summary>
	/// <param name="remove">Gets the change.</param>
	public static PickerPage Remove(Workspace work, string id, Action<Func<ProfileDocument, ProfileDocument>> remove)
	{
		var document = work.Document;
		var name = SharedModifiers.Name(document, document.Curves![id]);
		return new()
		{
			Title = $"Remove “{name}”? {SharedReferences.Of(document, id).Sentence}",
			IsFixed = true,
			Items =
			[
				new()
				{
					Text = "Give each its own copy", Sub = "Nothing changes in how they feel.",
					Choose = () =>
					{
						remove(now => SharedReferences.RemoveWithCopies(now, id));
						return null;
					},
				},
				new() { Text = "Use another one instead…", Sub = "Choose it from the list of the others.", Choose = Others },
				PickerItem.Cancel,
			],
		};

		PickerPage Others() => new()
		{
			Title = $"What instead of “{name}”?",
			Items =
			[
				new() { Text = "None (linear)", Sub = "The output follows the input.", Choose = () => With(null) },
				..SharedModifiers.Of(document).Where(other => SharedReferences.CanReplace(document, id, other.Id)).Select(other => new PickerItem
				{
					Text = other.Name, Sub = ModifierWords.About(work, other.Modifier), Category = ModifierWords.Kind(work, other.Modifier), Of = new CardSubject.Modifier(other.Id), Choose = () => With(other.Id),
				}),
			],
		};

		PickerPage? With(string? other)
		{
			remove(now => SharedReferences.RemoveFor(now, id, other));
			return null;
		}
	}
}
