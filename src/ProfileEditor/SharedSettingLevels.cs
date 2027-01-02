using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>Where a value of settings that are set once can be from. The first one that says something counts.</summary>
public enum SettingLevel
{
	/// <summary>The place itself.</summary>
	Here,

	/// <summary>The named settings that are chosen there.</summary>
	Named,

	/// <summary>The mode, and then those that it is based on.</summary>
	Mode,
	Profile,
	ThisPc,

	/// <summary>The type itself.</summary>
	Usual,
}

/// <summary>Where settings are set once: for the profile, for a mode, as named settings, or for all profiles.</summary>
/// <param name="Level">Never <see cref="SettingLevel.Here"/> or <see cref="SettingLevel.Usual"/>.</param>
/// <param name="Id">Of the mode or of the named settings. Null for the others.</param>
public sealed record DefaultsAt(SettingLevel Level, string? Id = null)
{
	public static readonly DefaultsAt Profile = new(SettingLevel.Profile);
	public static readonly DefaultsAt ThisPc = new(SettingLevel.ThisPc);

	/// <summary>The main mode has no values of its own, it uses those of the profile.</summary>
	public static DefaultsAt Mode(string? layer) => layer is null || ProfileIds.IsMain(layer) ? Profile : new(SettingLevel.Mode, layer);

	public static DefaultsAt Named(string id) => new(SettingLevel.Named, id);

	/// <summary>The id of the element with the settings of a type.</summary>
	/// <param name="type">The type of the settings.</param>
	public string ElementId(CustomSchema type) => CustomText.FieldId(PathOf(type));

	/// <summary>The path of a field. It stays the same when the profile gets its first value for the type, unlike that in the file.</summary>
	public string PathOf(CustomSchema type, string? setting = null)
	{
		var path = Level switch
		{
			SettingLevel.Named => $"named.{Id}",
			SettingLevel.Mode => $"defaults.mode.{Id}.{NameOf(type)}",
			SettingLevel.ThisPc => $"defaults.pc.{NameOf(type)}",
			_ => $"defaults.profile.{NameOf(type)}",
		};
		return setting is null ? path : $"{path}.{setting}";
	}

	private static string NameOf(CustomSchema type) => type.Package is { } package ? $"{package}.{type.Type}" : type.Type;

	/// <summary>What the running profile calls it, see <see cref="SettingTunes"/>.</summary>
	public string TuneId(CustomSchema type) => Level switch
	{
		SettingLevel.Named => SettingTunes.OfNamed(Id!),
		SettingLevel.Mode => SettingTunes.OfMode(Id!, type.Type, type.Package),
		SettingLevel.ThisPc => SettingTunes.OfThisPc(type.Type, type.Package),
		_ => SettingTunes.OfProfile(type.Type, type.Package),
	};
}

/// <summary>A value that a level has for a setting.</summary>
/// <param name="Value">Null only for a usual value that nobody knows without running the code.</param>
public sealed record SettingLevelValue(SettingLevel Level, JsonNode? Value)
{
	/// <summary>The mode, for <see cref="SettingLevel.Mode"/>.</summary>
	public string? Mode { get; init; }

	/// <summary>The id of the named settings that have it: those chosen at the place, or by the mode or the profile.</summary>
	public string? NamedId { get; init; }

	/// <summary>Where it is changed.</summary>
	public DefaultsAt At => NamedId is { } id ? DefaultsAt.Named(id) : Level switch
	{
		SettingLevel.Mode => DefaultsAt.Mode(Mode),
		SettingLevel.ThisPc => DefaultsAt.ThisPc,
		_ => DefaultsAt.Profile,
	};
}

/// <summary>One value of settings that are set once, at one place.</summary>
public sealed record SharedValue
{
	public required CustomSchema Type { get; init; }

	/// <summary>The setting of <see cref="Type"/>.</summary>
	public required CustomSettingSchema Setting { get; init; }

	/// <summary>The mode whose values count there. Null for those of the profile.</summary>
	public string? Mode { get; init; }

	/// <summary>The named settings that are chosen there.</summary>
	public string? Named { get; init; }

	/// <summary>What is set there itself. Null if it follows.</summary>
	public JsonNode? Own { get; init; }

	/// <summary>The place is itself one where settings are set once. Only what is below it can count then.</summary>
	public DefaultsAt? At { get; init; }

	/// <summary>What the page calls the field. Null: as the setting is called.</summary>
	public string? Label { get; init; }

	/// <summary>How far the axis of the place goes in all, if the value is a part of that. The place has it in the unit of the axis.</summary>
	public double? Travel { get; init; }

	/// <summary>The same where the place has it in percent of the travel.</summary>
	public bool IsPercent { get; init; }

	private double? Unit => IsPercent ? 100.0 : Travel;

	/// <summary>With a number that is set at the place, in the unit that it has there. Null if it follows.</summary>
	public SharedValue WithOwn(double? number) => this with { Own = number is { } own ? JsonValue.Create(Unit is { } unit ? Math.Round(own / unit, 6) : own) : null };

	/// <summary>A number of the settings in the unit of the place.</summary>
	public double Here(double number) => Unit is { } unit ? Math.Round(number * unit, 6) : number;

	/// <summary>Null if the type isn't there, or has no such setting.</summary>
	/// <param name="type">The type.</param>
	/// <param name="setting">The name of the setting in the file.</param>
	public static SharedValue? Of(CustomSchema? type, string? setting) => setting is not null && type?.Find(setting) is { } found ? new() { Type = type, Setting = found } : null;

	/// <summary>One of the library's own.</summary>
	/// <param name="type">See <see cref="SharedSettingTypes"/>.</param>
	/// <param name="setting">The name of the setting in the file.</param>
	public static SharedValue Of(string type, string setting) => Of(BuiltInSharedSettings.Find(type)?.Schema, setting) ?? throw new ArgumentException(setting);
}

/// <summary>Which value counts where, and what changes that.</summary>
public static class SharedSettingLevels
{
	/// <summary>All levels that say a value, the one that counts first. The last one is the usual value.</summary>
	public static ImmutableArray<SettingLevelValue> Of(Workspace work, SharedValue of) => Of(work.Document, work.DefaultsOfThisPc, of);

	/// <inheritdoc cref="Of(Workspace, SharedValue)"/>
	public static ImmutableArray<SettingLevelValue> Of(ProfileDocument document, StoredDefaults? ofThisPc, SharedValue of)
	{
		var found = ImmutableArray.CreateBuilder<SettingLevelValue>();
		var (type, name) = (of.Type, of.Setting.Name);
		if (of.Own is { } own)
		{
			found.Add(new(SettingLevel.Here, own));
		}

		AddNamed(of.Named, SettingLevel.Named, null);
		foreach (var layer in Modes(document, of.Mode))
		{
			AddLevel(layer.Defaults.OrEmpty(), DefaultsAt.Mode(layer.Id), layer.Id);
		}

		if (of.At is not { Level: SettingLevel.ThisPc })
		{
			AddLevel(document.Defaults.OrEmpty(), DefaultsAt.Profile, null);
			if (ofThisPc?.Find(type.Type, type.Package)?.Values?[name] is { } forAll)
			{
				found.Add(new(SettingLevel.ThisPc, forAll));
			}
		}

		found.Add(new(SettingLevel.Usual, Usual(of.Setting)));
		return found.ToImmutable();

		void AddLevel(ImmutableArray<DefaultSettingsDto> defaults, DefaultsAt at, string? mode)
		{
			if (defaults.FirstOrDefault(one => one.IsFor(type.Type, type.Package)) is not { } says)
			{
				return;
			}

			// The value of the place itself is its own.
			if (at != of.At && says.Values?[name] is { } value)
			{
				found.Add(new(at.Level, value) { Mode = mode });
			}

			AddNamed(says.Named, at.Level, mode);
		}

		void AddNamed(string? id, SettingLevel level, string? mode)
		{
			if (id is not null && of.At != DefaultsAt.Named(id) && document.NamedSettings?.GetValueOrDefault(id) is { } named && named.IsFor(type.Type, type.Package) && named.Values?[name] is { } value)
			{
				found.Add(new(level, value) { Mode = mode, NamedId = id });
			}
		}
	}

	/// <summary>What counts where the place says nothing itself.</summary>
	public static SettingLevelValue Counting(Workspace work, SharedValue of) => Of(work, of).First(static level => level.Level != SettingLevel.Here);

	/// <summary>The same as a number, for the settings that the library has itself.</summary>
	public static double Number(Workspace work, SharedValue of) => Number(Counting(work, of).Value) ?? 0.0;

	internal static double? Number(JsonNode? value) => value is JsonValue known ? known.TryGetValue<double>(out var number) ? number : known.TryGetValue<long>(out var whole) ? whole : null : null;

	private static JsonNode? Usual(CustomSettingSchema setting) => setting.DefaultJson is { } json ? JsonNode.Parse(json) : null;

	/// <summary>A mode and those that it is based on, without the main one.</summary>
	private static IEnumerable<LayerDto> Modes(ProfileDocument document, string? mode)
	{
		var layers = document.Layers.OrEmpty();
		HashSet<string> seen = new(ProfileIds.Comparer);
		for (var id = mode; id is not null && !ProfileIds.IsMain(id) && seen.Add(id) && ModeTree.Find(layers, id) is { } layer; id = ModeTree.ParentId(layer))
		{
			yield return layer;
		}
	}

	/// <summary>The mode whose values a field shows, by its path in the file.</summary>
	public static string ModeOf(Workspace work, string path) =>
		ProblemPlace.Split(path) is [{ Name: "layers", Index: { } index }, ..] && index < work.Document.Layers.OrEmpty().Length ? work.Document.Layers!.Value[index].Id
		// Everything else counts in every mode that has it, so it is the one that is shown.
		: work.Layer.Id;

	// ---- Words -----------------------------------------------------------------------------------

	/// <summary>"from Combat", or "usual".</summary>
	public static string Origin(ProfileDocument document, SettingLevelValue value) => value switch
	{
		{ NamedId: { } id, Level: SettingLevel.Named } => $"from {NameOf(document, id)}",
		{ Level: SettingLevel.Mode, Mode: { } mode } => $"from {ModeTree.Name(document.Layers.OrEmpty(), mode)}",
		{ Level: SettingLevel.Profile } => "from this profile",
		{ Level: SettingLevel.ThisPc } => "from all profiles",
		{ Level: SettingLevel.Here } => "only here",
		_ => "usual",
	};

	/// <summary>What the user calls named settings.</summary>
	public static string NameOf(ProfileDocument document, string id) => document.NamedSettings?.GetValueOrDefault(id)?.Name is { Length: > 0 } name ? name : id;

	/// <summary>"250 ms", or "1 %".</summary>
	public static string Text(ProfileDocument document, CustomSettingSchema setting, JsonNode? value) => value is null ? "usual"
		// Its field is in percent too.
		: setting.Value == CustomValueKinds.Ratio && Number(value) is { } share ? $"{DetailsText.Number(Math.Round(share * 100.0, 4))} %"
		: CustomText.Text(document, setting, CustomValueJson.ToElement(value));

	/// <summary>The same for a place, which can have another unit: "1 % of the travel, here 0.02".</summary>
	public static string Text(ProfileDocument document, SharedValue of, JsonNode? value) =>
		of.IsPercent && Number(value) is not null ? $"{Text(document, of.Setting, value)} of the travel"
		: of.Travel is not null && Number(value) is not null ? $"{Text(document, of.Setting, value)} of the travel, here {TextHere(document, of, value)}" : Text(document, of.Setting, value);

	/// <summary>Only as the field of the place has it: "0.02".</summary>
	public static string TextHere(ProfileDocument document, SharedValue of, JsonNode? value) =>
		of.Travel is not null && Number(value) is { } share ? DetailsText.Number(of.Here(share)) : Text(document, of.Setting, value);

	/// <summary>"Longest tap", without the unit.</summary>
	public static string Label(CustomSettingSchema setting) => setting.Label is { Length: > 0 } label ? label : CustomText.Words(setting.Value == CustomValueKinds.Duration && setting.Name.EndsWith("Ms", StringComparison.Ordinal) ? setting.Name[..^2] : setting.Name);

	/// <summary>"longest tap 250 ms, pulse 80 ms".</summary>
	public static string Text(ProfileDocument document, CustomSchema type, IEnumerable<KeyValuePair<string, JsonNode?>> values) =>
		string.Join(", ", values.Select(value => type.Find(value.Key) is { } setting ? $"{Lower(Label(setting))} {Text(document, setting, value.Value)}" : $"{Lower(CustomText.Words(value.Key))} {value.Value}"));

	internal static string Lower(string text) => text.Length == 0 ? text : char.ToLowerInvariant(text[0]) + text[1..];

	internal static string Upper(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

	// ---- Who uses them ---------------------------------------------------------------------------

	/// <summary>A place that follows some settings.</summary>
	/// <param name="Path">Of the route, state or whatever else it is in.</param>
	public readonly record struct Follower(string Path, CustomSchema Type, string? Named);

	private sealed class Known
	{
		public CustomKinds? Kinds { get; set; }
		public ImmutableArray<Follower> Followers { get; set; }
	}

	private static readonly ConditionalWeakTable<ProfileDocument, Known> _Known = [];

	/// <summary>All places that follow settings which are set once.</summary>
	public static ImmutableArray<Follower> Followers(Workspace work)
	{
		// Every line of the list asks.
		var known = _Known.GetOrCreateValue(work.Document);
		if (!ReferenceEquals(known.Kinds, work.Kinds))
		{
			(known.Kinds, known.Followers) = (work.Kinds, [..Find(work.Document, work.Kinds)]);
		}

		return known.Followers;
	}

	private static IEnumerable<Follower> Find(ProfileDocument document, CustomKinds kinds)
	{
		var empty = document with { Routes = null, Layers = null, LayerControls = null, Curves = null, Computed = null, ValueOutputs = null, ReadBack = null, PausedWhile = null, Companions = null };
		var (routes, layers, controls, outputs) = (document.Routes.OrEmpty(), document.Layers.OrEmpty(), document.LayerControls.OrEmpty(), document.ValueOutputs.OrEmpty());
		return
		[
			..routes.SelectMany((route, index) => In(At("routes", index), empty with { Routes = [route] })),
			..layers.SelectMany((layer, index) => In(At("layers", index), empty with { Layers = [layer] })),
			..controls.SelectMany((control, index) => In(At("layerControls", index), empty with { LayerControls = [control] })),
			..(document.Curves ?? ImmutableSortedDictionary<string, ModifierDto>.Empty).SelectMany(curve => In($"curves.{curve.Key}", empty with { Curves = ImmutableSortedDictionary<string, ModifierDto>.Empty.Add(curve.Key, curve.Value) })),
			..(document.Computed ?? ImmutableSortedDictionary<string, ComputedSourceDto>.Empty).SelectMany(source => In($"computed.{source.Key}", empty with { Computed = ImmutableSortedDictionary<string, ComputedSourceDto>.Empty.Add(source.Key, source.Value) })),
			..outputs.SelectMany((output, index) => In(At("valueOutputs", index), empty with { ValueOutputs = [output] })),
			..In("pausedWhile", empty with { PausedWhile = document.PausedWhile, Companions = document.Companions }),
		];

		static string At(string part, int index) => string.Create(CultureInfo.InvariantCulture, $"{part}[{index}]");

		IEnumerable<Follower> In(string path, ProfileDocument part) => SharedSettingUses.Of(part, kinds).Select(use => new Follower(path, use.Kind.Schema, use.Named));
	}

	public static bool IsSame(CustomSchema one, CustomSchema other) => one.Type == other.Type && ProfileIds.Comparer.Equals(one.Package ?? string.Empty, other.Package ?? string.Empty);

	/// <summary>The type that stored settings are of. Null if it isn't there.</summary>
	public static CustomSchema? TypeOf(Workspace work, SharedSettingsDto stored) => work.Kinds.Find(stored)?.Schema ?? BuiltInSharedSettings.Find(stored.Type, stored.Package)?.Schema;

	/// <summary>The types that something in the profile follows, and those that it has values for. In one order, however they came into the profile.</summary>
	public static ImmutableArray<CustomSchema> InUse(Workspace work)
	{
		var document = work.Document;
		return Ordered([
			..Followers(work).Select(static use => use.Type),
			..document.Defaults.OrEmpty().Select(stored => TypeOf(work, stored)),
			..document.Layers.OrEmpty().SelectMany(static layer => layer.Defaults.OrEmpty()).Select(stored => TypeOf(work, stored)),
			..(document.NamedSettings?.Values ?? []).Select(stored => TypeOf(work, stored)),
		]);
	}

	/// <summary>Each once, those of the library first.</summary>
	internal static ImmutableArray<CustomSchema> Ordered(IEnumerable<CustomSchema?> types) =>
		[..types.OfType<CustomSchema>().DistinctBy(static type => (type.Type, type.Package?.ToLowerInvariant())).OrderBy(static type => type.Package is not null).ThenBy(static type => CustomText.Name(type), StringComparer.CurrentCultureIgnoreCase)];

	/// <summary>The named settings of a type, by their names.</summary>
	public static ImmutableArray<KeyValuePair<string, NamedSettingsDto>> NamedOf(ProfileDocument document, CustomSchema type) =>
		[..(document.NamedSettings ?? ImmutableSortedDictionary<string, NamedSettingsDto>.Empty).Where(named => named.Value.IsFor(type.Type, type.Package)).OrderBy(static named => named.Value.Name ?? named.Key, StringComparer.CurrentCultureIgnoreCase)];

	/// <summary>Whether something uses named settings: a place, a mode or the profile.</summary>
	public static bool IsUsed(Workspace work, string named) => Followers(work).Any(use => use.Named == named)
		|| work.Document.Defaults.OrEmpty().Any(one => one.Named == named) || work.Document.Layers.OrEmpty().Any(layer => layer.Defaults.OrEmpty().Any(one => one.Named == named));

	// ---- Changes ---------------------------------------------------------------------------------

	/// <summary>What a level has stored for a type. Null for nothing.</summary>
	public static SharedSettingsDto? Stored(Workspace work, DefaultsAt at, CustomSchema type) => at.Level switch
	{
		SettingLevel.Named => work.Document.NamedSettings?.GetValueOrDefault(at.Id!),
		SettingLevel.ThisPc => work.DefaultsOfThisPc?.Find(type.Type, type.Package),
		_ => Defaults(work.Document, at).FirstOrDefault(one => one.IsFor(type.Type, type.Package)),
	};

	private static ImmutableArray<DefaultSettingsDto> Defaults(ProfileDocument document, DefaultsAt at) =>
		at.Level == SettingLevel.Mode ? ModeTree.Find(document.Layers.OrEmpty(), at.Id)?.Defaults.OrEmpty() ?? [] : document.Defaults.OrEmpty();

	/// <summary>The profile with another value at a level. Null takes it away. What this PC has is in no profile.</summary>
	public static ProfileDocument Set(ProfileDocument document, DefaultsAt at, CustomSchema type, string setting, JsonNode? value)
	{
		if (at.Level == SettingLevel.Named)
		{
			return document.NamedSettings?.GetValueOrDefault(at.Id!) is { } named
				? document with { NamedSettings = document.NamedSettings.SetItem(at.Id!, named with { Values = With(named.Values, setting, value) }) } : document;
		}

		return Change(document, at, type, one => one with { Values = With(one.Values, setting, value) });
	}

	/// <summary>A mode or the profile takes named settings in place of single values. Null for none.</summary>
	public static ProfileDocument Choose(ProfileDocument document, DefaultsAt at, CustomSchema type, string? named) => Change(document, at, type, one => one with { Named = named });

	private static ProfileDocument Change(ProfileDocument document, DefaultsAt at, CustomSchema type, Func<DefaultSettingsDto, DefaultSettingsDto> change)
	{
		var all = Defaults(document, at);
		var found = all.FirstOrDefault(one => one.IsFor(type.Type, type.Package));
		var changed = change(found ?? new() { Type = type.Type, Package = type.Package });
		var isEmpty = changed is { Named: null, Values: null or { Count: 0 } };
		var next = found is null ? isEmpty ? all : all.Add(changed) : isEmpty ? all.Remove(found) : all.Replace(found, changed);
		ImmutableArray<DefaultSettingsDto>? stored = next.IsEmpty ? null : next;
		if (at.Level != SettingLevel.Mode)
		{
			return document with { Defaults = stored };
		}

		var layers = document.Layers.OrEmpty();
		return ModeTree.Find(layers, at.Id) is { } layer ? document with { Layers = layers.Replace(layer, layer with { Defaults = stored }) } : document;
	}

	private static JsonObject? With(JsonObject? values, string setting, JsonNode? value)
	{
		var all = values?.DeepClone().AsObject() ?? [];
		if (value is null)
		{
			all.Remove(setting);
		}
		else
		{
			all[setting] = value.DeepClone();
		}

		return all.Count == 0 ? null : all;
	}

	/// <summary>The id that new named settings get.</summary>
	public static string NewNamedId(ProfileDocument document, string name) => DevicesEdits.NewId(document.NamedSettings?.Keys ?? [], name, "named");

	public static ProfileDocument AddNamed(ProfileDocument document, string id, CustomSchema type, string name, JsonObject? values) => document with
	{
		NamedSettings = (document.NamedSettings ?? ImmutableSortedDictionary<string, NamedSettingsDto>.Empty)
			.Add(id, new() { Name = name, Type = type.Type, Package = type.Package, Values = values is { Count: > 0 } ? values.DeepClone().AsObject() : null }),
	};

	public static ProfileDocument RenameNamed(ProfileDocument document, string id, string name) =>
		document.NamedSettings?.GetValueOrDefault(id) is { } named ? document with { NamedSettings = document.NamedSettings.SetItem(id, named with { Name = name }) } : document;

	/// <summary>Only for those that nothing uses, see <see cref="IsUsed"/>.</summary>
	public static ProfileDocument RemoveNamed(ProfileDocument document, string id) =>
		document.NamedSettings is { } all && all.ContainsKey(id) ? document with { NamedSettings = all.Count == 1 ? null : all.Remove(id) } : document;

	/// <summary>Whether a value at a level would count at a place that says nothing itself.</summary>
	/// <param name="at">The mode of the place, the profile or this PC.</param>
	public static bool WouldCount(Workspace work, SharedValue of, DefaultsAt at) => Counting(work, of).Level >= at.Level;
}
