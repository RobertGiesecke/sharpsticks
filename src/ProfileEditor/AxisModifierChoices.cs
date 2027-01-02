using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The entries "Curve with points", "Round deadzone" and "Trim" in the lists of modifiers, and what they make of the modifier that is there.</summary>
public static class AxisModifierChoices
{
	public const string AddPoints = "+points";
	public const string AddRound = "+round";
	public const string AddTrim = "+trim";

	/// <summary>In the order of the lists.</summary>
	public static readonly IReadOnlyList<(string Value, string Text, string Action, string Tip)> All =
	[
		(AddPoints, AxisModifierFields.PointsName, "Use a curve with points", $"It {AxisModifierFields.PointsAbout}. It begins as the curve that is here."),
		(AddRound, $"{AxisModifierFields.RoundName}…", "Add a round deadzone", $"It {AxisModifierFields.RoundAbout}. It needs the other axis of the stick too."),
		(AddTrim, AxisModifierFields.TrimName, "Add a trim", $"It {AxisModifierFields.TrimAbout}."),
	];

	/// <summary>The one of these that a modifier is, so that the list doesn't offer it again. Null if it is none.</summary>
	public static string? Of(ModifierDto? modifier) => modifier switch
	{
		PointCurveDto => AddPoints,
		RoundDeadzoneDto => AddRound,
		TrimDto => AddTrim,
		_ => null,
	};

	/// <summary>Does what an entry says.</summary>
	/// <param name="work">The profile.</param>
	/// <param name="choice">One of <see cref="All"/>.</param>
	/// <param name="current">What is there.</param>
	/// <param name="isStep">It is a step of a list, and the new one takes its place. Anywhere else what is there stays, with the new one before or after it.</param>
	/// <param name="put">Gets the modifier, which step of it is the new one, and what has to be done to the profile before.</param>
	/// <returns>A question, if one has to be asked first.</returns>
	public static PickerPage? Choose(Workspace work, string choice, ModifierDto? current, bool isStep, Action<ModifierDto, int, Func<ProfileDocument, ProfileDocument>?> put)
	{
		switch (choice)
		{
			case AddPoints:
				if (RouteModifier.Curve(work.Document, current) is { } plain)
				{
					put(PointEdits.From(plain.Dto ?? new()) with { Name = null, AutoName = null }, 0, null);
				}
				else
				{
					After(PointEdits.From(new()));
				}

				return null;
			case AddRound:
				return PickerStep.OtherAxis(work, other =>
				{
					var deadzone = new RoundDeadzoneDto { Other = other.Value };
					put(isStep ? deadzone : RoundDeadzones.First(current, deadzone), 0, other.Prepare);
				});
			case AddTrim:
				After(new TrimDto());
				return null;
			default:
				return null;
		}

		void After(ModifierDto added)
		{
			var (modifier, step) = isStep ? (added, 0) : ModifierStages.Followed(current, added);
			put(modifier, step, null);
		}
	}
}
