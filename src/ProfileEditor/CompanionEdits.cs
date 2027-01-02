using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A switch for something that runs with the profile.</summary>
/// <param name="Schema">Null if its extension isn’t here. It is switched on then.</param>
/// <param name="On">Null if it is switched off.</param>
public sealed record CompanionSwitch(string Type, string? Package, CustomSchema? Schema, CompanionDto? On)
{
	public string Key => CompanionDto.KeyOf(Type, Package);

	/// <summary>"Hide the real sticks while this profile runs".</summary>
	public string Text => Schema?.Switch is { Length: > 0 } says ? says : Schema is null ? CustomText.Name(Type) : CustomText.Name(Schema);

	/// <summary>The id of its box.</summary>
	public string Id => CustomText.FieldId($"{CompanionEdits.Part} {Key}");
}

/// <summary>The extensions that run with a profile: each has a switch in the Profile tab, and its settings below that.</summary>
public static class CompanionEdits
{
	public const string Part = "companions";

	/// <summary>What the switches are for.</summary>
	public const string Title = "While it runs";

	/// <summary>Those of all extensions of the profile, and those that the profile has without one.</summary>
	public static ImmutableArray<CompanionSwitch> All(Workspace work)
	{
		var on = work.Document.Companions.OrEmpty();
		ImmutableArray<CompanionSwitch> known = [..PickerCustom.Schemas(work, CustomCategories.Companion).Select(schema => new CompanionSwitch(schema.Type, schema.Package, schema, Find(work.Document, CompanionDto.KeyOf(schema.Type, schema.Package))))];
		return [..known, ..on.Where(companion => known.All(one => one.Key != companion.Key)).Select(static companion => new CompanionSwitch(companion.Type, companion.Package, null, companion))];
	}

	public static CompanionDto? Find(ProfileDocument document, string key) => document.Companions.OrEmpty().FirstOrDefault(companion => companion.Key == key);

	/// <summary>Where it is in the profile, such as <c>companions[0]</c>.</summary>
	public static string Path(ProfileDocument document, CompanionDto companion) => $"{Part}[{document.Companions.OrEmpty().IndexOf(companion)}]";

	/// <summary>The switch that a path such as <c>companions[0].settings.port</c> is about.</summary>
	public static CompanionSwitch? At(Workspace work, string path) =>
		ProblemPlace.Split(path) is [{ Name: Part, Index: { } index }, ..] && work.Document.Companions.OrEmpty() is var all && index < all.Length
			? All(work).FirstOrDefault(one => one.Key == all[index].Key) : null;

	/// <param name="before">What it was when it was switched off. Null: new settings.</param>
	public static ProfileDocument TurnOn(ProfileDocument document, CompanionSwitch which, CompanionDto? before) => Find(document, which.Key) is not null || which.Schema is not { } schema ? document : document with
	{
		Companions = document.Companions.OrEmpty().Add(before ?? new() { Type = which.Type, Package = which.Package, Settings = new CustomOffer(schema, null, null, null, []).NewValues(document) }),
	};

	public static ProfileDocument TurnOff(ProfileDocument document, string key) => With(document, document.Companions.OrEmpty().RemoveAll(companion => companion.Key == key));

	public static ProfileDocument Change(ProfileDocument document, string key, JsonObject settings) => With(document, [..document.Companions.OrEmpty().Select(companion => companion.Key == key ? companion with { Settings = settings } : companion)]);

	private static ProfileDocument With(ProfileDocument document, ImmutableArray<CompanionDto> companions) => document with { Companions = companions.IsEmpty ? null : companions };

	/// <summary>What differs between two states of a profile, each switch and setting as a line.</summary>
	public static IEnumerable<ChangedSetting> Changes(ProfileDocument before, ProfileDocument after, CustomKinds kinds)
	{
		foreach (var key in before.Companions.OrEmpty().Concat(after.Companions.OrEmpty()).Select(static companion => companion.Key).Distinct())
		{
			var (old, now) = (Find(before, key), Find(after, key));
			var any = (now ?? old)!;
			var schema = kinds.Find(any.Type, any.Package)?.Schema;
			var name = new CompanionSwitch(any.Type, any.Package, schema, any).Text;
			if (old is null || now is null)
			{
				yield return new(name, old is null ? "off" : "on", now is null ? "off" : "on");
				continue;
			}

			foreach (var setting in old.Settings.Select(static value => value.Key).Union(now.Settings.Select(static value => value.Key)).Where(setting => !JsonNode.DeepEquals(old.Settings[setting], now.Settings[setting])))
			{
				yield return CustomSetting.Of(old, setting, kinds) is { } was && CustomSetting.Of(now, setting, kinds) is { } becomes
					? new($"{name}, {was.Label}", was.Say(before), becomes.Say(after))
					: new($"{name}, {CustomText.Words(setting)}", old.Settings[setting]?.ToJsonString() ?? "not set", now.Settings[setting]?.ToJsonString() ?? "not set");
			}
		}
	}
}
