using System.Globalization;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>
/// The settings that are set once can change while a profile runs, like the numbers of a curve (<see cref="CurveTunes"/>). Each level has a name for that:
/// what the profile says, what a mode says, named settings, and what this PC has for all profiles.
/// </summary>
public static class SettingTunes
{
	private const string Prefix = "settings:";
	private const string ProfileLevel = Prefix + "profile:";
	private const string ModeLevel = Prefix + "mode:";
	private const string NamedLevel = Prefix + "named:";
	private const string PcLevel = Prefix + "pc:";

	/// <summary>A week, as for a smoothing.</summary>
	private const double LongestMs = 7 * 24 * 3_600_000.0;

	public static string OfProfile(string type, string? package) => ProfileLevel + Key(type, package);
	public static string OfMode(string layer, string type, string? package) => $"{ModeLevel}{layer}:{Key(type, package)}";
	public static string OfNamed(string id) => NamedLevel + id;
	public static string OfThisPc(string type, string? package) => PcLevel + Key(type, package);

	// Neither has a slash.
	private static string Key(string type, string? package) => package is null ? type : $"{type}/{package}";

	internal static bool IsFor(string id) => id.StartsWith(Prefix, StringComparison.Ordinal);

	/// <summary>The profile with other numbers at one level.</summary>
	/// <param name="profile">As it runs.</param>
	/// <param name="id">The level and the type.</param>
	/// <param name="values">By the names that they have in a profile.</param>
	/// <param name="customTypes">Knows what each value can be.</param>
	/// <param name="refusal">Why not, as a code and a sentence for the user.</param>
	internal static LoadedProfile? With(LoadedProfile profile, string id, IReadOnlyDictionary<string, double> values, CustomKinds customTypes, out (string Code, string Message) refusal)
	{
		refusal = ("curve.unknown", "The running profile has no such settings.");
		var document = profile.Document;
		if (id.StartsWith(NamedLevel, StringComparison.Ordinal))
		{
			return document.NamedSettings?.GetValueOrDefault(id[NamedLevel.Length..]) is { } named && Changed(named, out refusal) is { } other
				? profile with { Document = document with { NamedSettings = document.NamedSettings.SetItem(id[NamedLevel.Length..], other) } } : null;
		}

		if (id.StartsWith(PcLevel, StringComparison.Ordinal))
		{
			var stored = profile.DefaultsOfThisPc ?? StoredDefaults.Empty;
			return Put(stored.Defaults, id[PcLevel.Length..], out refusal) is { } defaults ? profile with { DefaultsOfThisPc = stored with { Defaults = defaults } } : null;
		}

		if (id.StartsWith(ProfileLevel, StringComparison.Ordinal))
		{
			return Put(document.Defaults, id[ProfileLevel.Length..], out refusal) is { } defaults ? profile with { Document = document with { Defaults = defaults } } : null;
		}

		if (!id.StartsWith(ModeLevel, StringComparison.Ordinal) || id[ModeLevel.Length..].Split(':', 2) is not [var layerId, var key])
		{
			return null;
		}

		var layers = document.Layers.OrEmpty();
		for (var index = 0; index < layers.Length; index++)
		{
			if (ProfileIds.Comparer.Equals(layers[index].Id, layerId) && !ProfileIds.IsMain(layerId))
			{
				return Put(layers[index].Defaults, key, out refusal) is { } defaults
					? profile with { Document = document with { Layers = layers.SetItem(index, layers[index] with { Defaults = defaults }) } } : null;
			}
		}

		return null;

		// The level may say nothing about the type yet.
		ImmutableArray<DefaultSettingsDto>? Put(ImmutableArray<DefaultSettingsDto>? all, string key, out (string, string) why)
		{
			var (type, package) = key.Split('/', 2) is [var name, var from] ? (name, from) : (key, null);
			var known = all.OrEmpty();
			var found = known.FirstOrDefault(one => one.IsFor(type, package));
			return Changed(found ?? new DefaultSettingsDto { Type = type, Package = package }, out why) is { } other
				? found is null ? known.Add(other) : known.Replace(found, other) : null;
		}

		T? Changed<T>(T settings, out (string, string) why) where T : SharedSettingsDto
		{
			why = ("curve.unknown", $"Nothing that runs knows the settings '{settings.Type}'.");
			if (customTypes.Find(settings)?.Schema is not { } schema)
			{
				return null;
			}

			var together = settings.Values?.DeepClone().AsObject() ?? [];
			foreach (var (name, value) in values)
			{
				if (schema.Find(name) is not { Value: CustomValueKinds.Number or CustomValueKinds.Duration or CustomValueKinds.Integer or CustomValueKinds.Ratio or CustomValueKinds.AxisPosition } setting)
				{
					why = ("curve.needsApply", $"'{name}' can't be changed while the profile runs.");
					return null;
				}

				var isWhole = setting.Value == CustomValueKinds.Integer;
				if (!double.IsFinite(value) || value < setting.Min || value > setting.Max || isWhole && value != Math.Round(value) || setting.Value == CustomValueKinds.Duration && value is < 0.0 or > LongestMs)
				{
					why = ("curve.value", $"'{name}' can't be {value.ToString(CultureInfo.InvariantCulture)}.");
					return null;
				}

				together[name] = isWhole ? JsonValue.Create((long)value) : JsonValue.Create(value);
			}

			why = default;
			return settings with { Values = together };
		}
	}
}
