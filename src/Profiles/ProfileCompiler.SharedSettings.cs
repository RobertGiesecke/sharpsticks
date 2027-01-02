using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

// Settings that are set once, see SharedSettingsDto. The runtime puts the levels together, so here each level only gets its records.
public static partial class ProfileCompiler
{
	/// <summary>The shared settings of a profile as <see cref="ITunableRuntime.TryChange"/> takes them.</summary>
	/// <param name="profile">The profile that runs, with other settings.</param>
	/// <param name="deviceIds">As for <see cref="Compile(LoadedProfile,IReadOnlyDictionary{string,int},CustomKinds)"/>.</param>
	/// <param name="customTypes">The custom types this program contains.</param>
	internal static SettingsChange CompileSettings(LoadedProfile profile, IReadOnlyDictionary<string, int> deviceIds, CustomKinds? customTypes) =>
		new Compiler(profile, deviceIds, (customTypes ?? CustomKinds.Empty).Runnable).ToChange();

	private sealed partial class Compiler
	{
		private readonly Dictionary<string, SharedSettings> _NamedSettings = new(StringComparer.Ordinal);

		public SettingsChange ToChange() => new()
		{
			Defaults = ToDefaults(_Document.Defaults), DefaultsOfThisPc = ToDefaultsOfThisPc(),
			Layers = [.._Document.Layers.OrEmpty().Where(static layer => !ProfileIds.IsMain(layer.Id)).Select(layer => WithDefaults(new Layer(layer.Id), layer))],
			Named = [..(_Document.NamedSettings?.Keys ?? []).Select(Named).OfType<SharedSettings>()],
		};

		/// <summary>The named settings that one place has chosen. Null if it has chosen none.</summary>
		/// <param name="id">What the place has stored.</param>
		private T? Chosen<T>(string? id) where T : SharedSettings => id is null ? null : Named(id) as T;

		private SharedSettings? Named(string id)
		{
			if (_NamedSettings.TryGetValue(id, out var known))
			{
				return known;
			}

			if (_Document.NamedSettings?.GetValueOrDefault(id) is not { } named || ToSettings(named, named.Values) is not { } settings)
			{
				return null;
			}

			settings = settings.As(named.Name ?? id, id, settings.EvenIfUsual);
			_NamedSettings.Add(id, settings);
			return settings;
		}

		object ICustomValueSource.SharedSettings(Type type, string id) => Named(id) ?? throw new FormatException($"There are no settings '{id}' in this profile.");

		private ImmutableArray<SharedSettings> ToDefaults(ImmutableArray<DefaultSettingsDto>? defaults) =>
			[..defaults.OrEmpty().Select(ToSettings).OfType<SharedSettings>()];

		/// <summary>Nobody has checked these together with the profile. What can't be read doesn't count, and the profile runs.</summary>
		private SettingsOfThisPc? ToDefaultsOfThisPc()
		{
			if (profile.DefaultsOfThisPc is not { } stored)
			{
				return SharedMargins.DifferInCode(_Document, profile.Devices, customTypes) ? SharedSettings.AsInProfiles : null;
			}

			var all = ImmutableArray.CreateBuilder<SharedSettings>();
			foreach (var defaults in stored.Defaults.OrEmpty())
			{
				try
				{
					if (ToSettings(defaults) is { } settings)
					{
						all.Add(settings);
					}
				}
				catch (ProfileException)
				{
				}
			}

			return SettingsOfThisPc.Of(all.ToImmutable());
		}

		private Layer WithDefaults(Layer layer, LayerDto stored)
		{
			foreach (var settings in ToDefaults(stored.Defaults))
			{
				layer.Add(settings.ForLayer());
			}

			return layer;
		}

		/// <summary>The values of the named ones that it has chosen, with its own over them.</summary>
		private SharedSettings? ToSettings(DefaultSettingsDto defaults)
		{
			if (defaults.Named is not { } id || _Document.NamedSettings?.GetValueOrDefault(id)?.Values is not { } below)
			{
				return ToSettings(defaults, defaults.Values);
			}

			var together = below.DeepClone().AsObject();
			foreach (var (name, value) in defaults.Values ?? [])
			{
				together[name] = value?.DeepClone();
			}

			return ToSettings(defaults, together);
		}

		/// <returns>Null without the code: then nothing can follow them either.</returns>
		private SharedSettings? ToSettings(SharedSettingsDto shared, JsonObject? values)
		{
			if (customTypes.Find(shared) is not { Create: not null, Schema: var schema })
			{
				return null;
			}

			var settings = (SharedSettings)ToCustom(new SettingsValues(shared.Type, shared.Package, values ?? []));
			// Whatever is stored was set on purpose, also where it is the usual value.
			return settings.As(null, null, [..schema.Properties.Where(property => values?.ContainsKey(property.Name) == true).Select(static property => property.PropertyCode ?? char.ToUpperInvariant(property.Name[0]) + property.Name[1..])]);
		}
	}

	private sealed record SettingsValues(string Type, string? Package, JsonObject Values) : ICustomDto;
}
