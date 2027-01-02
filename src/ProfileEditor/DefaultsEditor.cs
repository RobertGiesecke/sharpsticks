using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The ways to what is set once: from a field that follows it, from its card, and from the search.</summary>
public partial class Editor
{
	/// <summary>Shows the line with these settings, opened.</summary>
	private async Task ShowDefaultsAsync(Place place, DefaultsStep step)
	{
		var line = step.At.ElementId(step.Type);
		if (step.At.Level == SettingLevel.ThisPc)
		{
			_Advanced.LeadTo(line);
			ShowSettingsAt(line);
			return;
		}

		if (_ShowSettings)
		{
			CloseSettings();
		}

		await GoToFieldAsync(place, line, marks: true);
	}

	private IEnumerable<SearchItem> DefaultsActions(Workspace work)
	{
		yield return Do("Settings: defaults for all profiles", "what counts in every profile wherever it sets nothing else", () => ShowSettingsAt("settings-defaults"));
		foreach (var type in SharedSettingLevels.InUse(work))
		{
			var name = CustomText.Name(type);
			yield return Do($"Defaults: {SharedSettingLevels.Lower(name)}", $"for the whole profile, {DefaultsSection.Summary(work, DefaultsAt.Profile, type)}", () => GoTo(DefaultsAt.Profile, type)) with
			{
				Words = [..type.Properties.OrEmpty().Select(SharedSettingLevels.Label)], Of = new CardSubject.FollowersOf(type, null),
			};
			foreach (var (id, named) in SharedSettingLevels.NamedOf(work.Document, type))
			{
				yield return Do($"Settings {named.Name ?? id}", $"named, for {SharedSettingLevels.Lower(name)}", () => GoTo(DefaultsAt.Named(id), type)) with { Of = new CardSubject.FollowersOf(type, id) };
			}
		}

		Task GoTo(DefaultsAt at, CustomSchema type)
		{
			var step = SharedSettingCards.StepTo(work, at, type);
			return ShowDefaultsAsync(step.Place, step.Defaults!);
		}
	}
}
