using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>The line with settings that are set once, such as the taps of a mode.</summary>
public sealed record DefaultsStep(DefaultsAt At, CustomSchema Type);

/// <summary>What the card of a value says that follows others: all that there are, in the order in which they count.</summary>
internal static class SharedSettingCards
{
	/// <summary>More modes with a value of their own than these are behind "N more".</summary>
	private const int ShownModes = 4;

	/// <summary>To where the settings are set once.</summary>
	public static CardStep StepTo(Workspace work, DefaultsAt at, CustomSchema type)
	{
		var place = new Place { Profile = work.ProfileId, Mode = work.Layer.Id };
		return new(at.Level == SettingLevel.Mode ? place with { Mode = at.Id! } : place with { Tab = EditorTab.Profile }) { Defaults = new(at, type) };
	}

	public static CardFacts Of(Workspace work, SharedValue of)
	{
		var document = work.Document;
		var levels = SharedSettingLevels.Of(work, of);
		var lines = ImmutableArray.CreateBuilder<CardLine>();
		var isFirst = true;
		if (of.At is null)
		{
			Add("Here", levels.FirstOrDefault(static level => level.Level == SettingLevel.Here), null);
			if (of.Named is { } named)
			{
				Add(SharedSettingLevels.NameOf(document, named), levels.FirstOrDefault(static level => level.Level == SettingLevel.Named), DefaultsAt.Named(named));
			}

			// The mode is worth a line also without a value: it could have one.
			if (of.Mode is { } mode && !ProfileIds.IsMain(mode) && !levels.Any(level => level.Level == SettingLevel.Mode && ProfileIds.Comparer.Equals(level.Mode, mode)))
			{
				Add(Label(DefaultsAt.Mode(mode)), null, null);
			}
		}
		else if (of.Own is not null)
		{
			Add(Label(of.At), levels[0], of.At);
		}

		foreach (var level in levels.Where(static level => level.Level == SettingLevel.Mode))
		{
			Add(Label(DefaultsAt.Mode(level.Mode)), level, level.At);
		}

		if (of.At is not { Level: SettingLevel.ThisPc })
		{
			var ofProfile = levels.Where(static level => level.Level == SettingLevel.Profile).ToList();
			foreach (var level in ofProfile)
			{
				Add(Label(DefaultsAt.Profile), level, level.At);
			}

			if (ofProfile.Count == 0 && of.At != DefaultsAt.Profile)
			{
				Add(Label(DefaultsAt.Profile), null, DefaultsAt.Profile);
			}

			Add(Label(DefaultsAt.ThisPc), levels.FirstOrDefault(static level => level.Level == SettingLevel.ThisPc), DefaultsAt.ThisPc);
		}
		Add("Usual", levels[^1], null);
		return new()
		{
			Name = of.Label is { } field && field != SharedSettingLevels.Label(of.Setting) ? $"{field}, in place of {SharedSettingLevels.Label(of.Setting)}" : SharedSettingLevels.Label(of.Setting),
			About = of.Setting.Description,
			Lines = [..lines, ..Elsewhere(work, of)],
			HasLongLabels = true,
		};

		string Label(DefaultsAt at) => at.Level switch
		{
			SettingLevel.Mode => ModeTree.Name(document.Layers.OrEmpty(), at.Id!),
			SettingLevel.ThisPc => "All profiles",
			SettingLevel.Named => SharedSettingLevels.NameOf(document, at.Id!),
			_ => "This profile",
		};

		void Add(string label, SettingLevelValue? level, DefaultsAt? at)
		{
			var text = level is null ? Nothing : SharedSettingLevels.Text(document, of, level.Value);
			if (level?.NamedId is { } id && level.Level != SettingLevel.Named)
			{
				text += $", from {SharedSettingLevels.NameOf(document, id)}";
			}

			// The first one that says something is the one that counts.
			var counts = level is not null && isFirst;
			isFirst &= level is null;
			lines.Add(new(label, counts ? $"{text}, counts" : text) { Tone = counts ? "card-counts" : "d", Go = at is null ? null : StepTo(work, at, of.Type) });
		}
	}

	private const string Nothing = "not set";

	/// <summary>The other modes that have a value of their own.</summary>
	private static IEnumerable<CardLine> Elsewhere(Workspace work, SharedValue of)
	{
		var others = work.Document.Layers.OrEmpty()
			.Where(layer => !ProfileIds.Comparer.Equals(layer.Id, of.Mode) && !(of.At is { Level: SettingLevel.Mode, Id: { } at } && ProfileIds.Comparer.Equals(layer.Id, at)))
			.Select(layer => (Layer: layer, Value: layer.Defaults.OrEmpty().FirstOrDefault(one => one.IsFor(of.Type.Type, of.Type.Package))?.Values?[of.Setting.Name])).Where(static other => other.Value is not null).ToList();
		foreach (var (layer, value) in others.Take(ShownModes))
		{
			yield return new($"In {ModeTree.Name(layer)}", SharedSettingLevels.Text(work.Document, of, value)) { Tone = "d", Go = StepTo(work, DefaultsAt.Mode(layer.Id), of.Type) };
		}

		if (others.Count > ShownModes)
		{
			yield return new("In other modes", $"{others.Count - ShownModes} more values") { Tone = "d" };
		}
	}

	/// <summary>Who follows settings of a type, or uses named ones.</summary>
	public static CardFacts Of(Workspace work, CustomSchema type, string? named)
	{
		var uses = SharedSettingLevels.Followers(work).Where(use => SharedSettingLevels.IsSame(use.Type, type) && (named is null || use.Named == named)).Select(use => new CustomUse(use.Path, type.Type, type.Package)).ToImmutableArray();
		return new()
		{
			Name = named is null ? CustomText.Name(type) : SharedSettingLevels.NameOf(work.Document, named),
			About = named is null ? type.Description : null,
			Lines = [new("Kind", named is null ? "Defaults" : $"Named settings for {SharedSettingLevels.Lower(CustomText.Name(type))}")],
			UsesTitle = uses.IsEmpty ? "Nothing in this profile uses them." : named is null ? "What follows them:" : "What uses them:",
			Uses = [..PlaceText.OfUses(work, uses).Where(static use => use.Place is not null).Select(static use => new CardUse(use.Text, use.Text, new(use.Place!), null))],
		};
	}
}
