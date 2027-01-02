using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

// Settings that are set once, see SharedSettingsDto.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		private readonly ImmutableSortedDictionary<string, NamedSettingsDto>.Builder _NamedSettings = ImmutableSortedDictionary.CreateBuilder<string, NamedSettingsDto>();

		string ICustomValueTarget.SharedSettings(SharedSettings settings) => NamedId(settings) ?? throw new FormatException("The profile can't have these settings.");

		/// <summary>The id of the named settings that one place has chosen. The first one that has some adds them to the profile.</summary>
		private string? ChosenSettings(SharedSettings? settings)
		{
			if (settings is null)
			{
				return null;
			}

			var id = NamedId(settings);
			if (id is null)
			{
				NoteSettings(settings.GetType());
			}

			return id;
		}

		/// <returns>Null without a description of the type.</returns>
		private string? NamedId(SharedSettings settings)
		{
			if (Stored(settings) is not { } stored)
			{
				return null;
			}

			// Two with one name and other values are two, as they are in the script.
			var named = new NamedSettingsDto { Name = settings.Name ?? stored.Kind.Schema.Label ?? stored.Kind.Schema.Type, Type = stored.Kind.Schema.Type, Package = stored.Kind.Schema.Package, Values = stored.Values };
			foreach (var (known, other) in _NamedSettings)
			{
				if (other.Equals(named) && other.Name == named.Name)
				{
					return known;
				}
			}

			var id = UniqueId(Slug(named.Name, "settings"), _Ids);
			_NamedSettings.Add(id, named);
			return id;
		}

		private ImmutableArray<DefaultSettingsDto>? Defaults() => Some(source.Defaults.OrEmpty().Select(ToDefaults));

		private ImmutableArray<DefaultSettingsDto>? DefaultsOf(Layer layer) => Some(layer.Settings.Select(settings => settings.Given is { } given ? ToDefaults(given) : Changed(layer, settings)));

		private static ImmutableArray<DefaultSettingsDto>? Some(IEnumerable<DefaultSettingsDto?> all) => all.OfType<DefaultSettingsDto>().ToImmutableArray() is { IsEmpty: false } some ? some : null;

		/// <summary>One that has a name is chosen, so that it stays one thing where several places use it. What was changed in it afterwards makes another one.</summary>
		private DefaultSettingsDto? ToDefaults(SharedSettings settings)
		{
			if (Stored(settings) is not { } stored)
			{
				NoteSettings(settings.GetType());
				return null;
			}

			return new()
			{
				Type = stored.Kind.Schema.Type, Package = stored.Kind.Schema.Package,
				Named = settings.Name is null ? null : NamedId(settings), Values = settings.Name is null ? stored.Values : null,
			};
		}

		/// <summary>The layers that count for one, which comes last. Only those that it is based on: what another one works out can go wrong.</summary>
		private SettingsInput LevelsOf(Layer? layer)
		{
			var path = new List<Layer>();
			for (var at = layer; at is not null && !ProfileIds.IsMain(at.Name) && !path.Contains(at); at = at.BaseLayer is { } parent ? source.Layers.FirstOrDefault(other => ProfileIds.Comparer.Equals(other.Name, parent.LayerName)) : null)
			{
				path.Insert(0, at);
			}

			path.Insert(0, Layer.Main);
			return new() { Defaults = source.Defaults.OrEmpty(), ThisPc = source.DefaultsOfThisPc, Layers = [..path], Ancestries = [..path.Select(static (_, index) => Enumerable.Range(0, index + 1).ToImmutableArray())] };
		}

		/// <summary>
		/// The margin that has to be written at a zone or at steps, so that they stay as they are: where nobody sets one, a script has 0.02 and a profile 1 % of
		/// the travel, which is less for an axis from 0 to 1.
		/// </summary>
		/// <param name="axis">What they are on.</param>
		/// <param name="chosen">The named settings that they follow.</param>
		/// <param name="layer">The id of the layer that they count in. The main one for a state, which counts in all of them.</param>
		/// <returns>Null if nothing has to be written.</returns>
		private double? KeptMargin(IAxisSource axis, ZoneSettings? chosen, string layer = LayerDto.MainId)
		{
			if (AxisArithmetic.Lowest(axis) < 0.0)
			{
				return null;
			}

			try
			{
				var now = new SettingsLevels(LevelsOf(source.Layers.FirstOrDefault(other => ProfileIds.Comparer.Equals(LayerId(other), layer)))).For(chosen)[^1];
				return now is { Margin: null, IsAsInProfiles: false } ? AxisZoneState.DefaultMargin : null;
			}
			catch (Exception)
			{
				// What a layer changes is the user's code and can throw anything. That it couldn't be read is said where the layer is.
				return AxisZoneState.DefaultMargin;
			}
		}

		/// <summary>A layer can work its values out from those below it. A profile has the result, and only where that is another one.</summary>
		private DefaultSettingsDto? Changed(Layer layer, LayerSettings settings)
		{
			try
			{
				var all = settings.AllOf(LevelsOf(layer));
				if (Stored(all[^1], isWhole: true) is { } own && Stored(all[^2], isWhole: true) is { } below)
				{
					foreach (var (name, value) in below.Values)
					{
						if (JsonNode.DeepEquals(own.Values[name], value))
						{
							own.Values.Remove(name);
						}
					}

					return own.Values.Count == 0 ? null : new() { Type = own.Kind.Schema.Type, Package = own.Kind.Schema.Package, Values = own.Values };
				}
			}
			catch (Exception)
			{
				// The change is the user's code and can throw anything.
			}

			NoteSettings(settings.Type);
			return null;
		}

		/// <summary>What a record says, as it is stored.</summary>
		/// <param name="settings">The record.</param>
		/// <param name="isWhole">All its values, also the usual ones that it doesn't name.</param>
		/// <returns>Null without a description, or if one of its values can't be stored.</returns>
		private (CustomKind Kind, JsonObject Values)? Stored(SharedSettings settings, bool isWhole = false)
		{
			if (KindOf(settings, CustomCategories.SharedSettings) is not { } kind || Values(kind, settings) is not { } values)
			{
				return null;
			}

			foreach (var setting in kind.Schema.Properties.OrEmpty())
			{
				if (!values.ContainsKey(setting.Name) && setting.DefaultJson is { } usual && BuiltInSharedSettings.IsUsualInCode(kind.Schema, setting) && (isWhole || settings.Says(SharedSettingUses.CodeOf(setting))))
				{
					values[setting.Name] = JsonNode.Parse(usual);
				}
			}

			return (kind, values);
		}

		private void NoteSettings(Type type)
		{
			var note = new OriginNoteDto { Code = "defaults.not-exported", Text = $"the defaults of '{type.Name}'" };
			if (!_OwnNotes.Contains(note))
			{
				_OwnNotes.Add(note);
			}
		}
	}
}
