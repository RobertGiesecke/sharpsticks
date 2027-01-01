using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>Asks the code of a type how some of its settings look. Written by the source generator.</summary>
/// <param name="Place">
/// Whose preview it is: empty for that of the type, <c>shown</c> for that of its values, or <c>properties.</c> and the name of a setting.
/// </param>
/// <param name="Read">Makes the object and asks it. Null: it has no preview for these settings.</param>
public sealed record CustomPreview(string Place, Func<CustomReader, string?> Read)
{
	internal const string OfType = "";
	internal const string OfShown = "shown";
	internal const string OfProperty = "properties.";
}

/// <summary>How a number of a custom type is stored.</summary>
internal static class CustomNumbers
{
	/// <summary>A whole one has no decimal point, or the type couldn't read it as one.</summary>
	public static JsonValue ToJson(CustomSettingSchema setting, double number) =>
		setting.Integer || number == Math.Floor(number) && Math.Abs(number) < 1e15 ? JsonValue.Create((long)number) : JsonValue.Create(number);
}

/// <summary>Finds a preview by the settings that it is for.</summary>
public static class PreviewKeys
{
	/// <summary>With more, the page asks for the one that it shows.</summary>
	private const int Most = 1024;

	/// <param name="settings">What is chosen from: enums, bools, and numbers from a set.</param>
	/// <param name="values">What was chosen. One that is left out counts as what the setting has then.</param>
	/// <returns>Null if that isn't known, or nothing was chosen yet.</returns>
	public static string? Of(ImmutableArray<CustomSettingSchema> settings, JsonObject? values)
	{
		var keys = new string[settings.OrEmpty().Length];
		for (var index = 0; index < keys.Length; index++)
		{
			var setting = settings[index];
			var value = values?.TryGetPropertyValue(setting.Name, out var chosen) == true ? chosen
				: setting.DefaultJson is { } usual ? JsonNode.Parse(usual)
				: null;
			if (value is not JsonValue plain)
			{
				return null;
			}

			keys[index] = plain.TryGetValue(out bool isOn) ? isOn ? "true" : "false"
				: plain.TryGetValue(out string? option) ? option
				: double.TryParse(plain.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture, out var number) ? number.ToString("R", System.Globalization.CultureInfo.InvariantCulture)
				: string.Empty;
		}

		return string.Join(",", keys);
	}

	/// <summary>The preview of what was chosen, if there is one.</summary>
	public static string? Find(this CustomSettingSchema setting, JsonNode? value) =>
		setting.Previews is { } previews && value is JsonObject parts && Of(setting.Parts, parts) is { } key ? previews.GetValueOrDefault(key) : null;

	/// <inheritdoc cref="Find(CustomSettingSchema,JsonNode?)"/>
	public static string? Preview(this CustomSchema schema, JsonObject values) =>
		schema.Previews is { } previews && Of(schema.Properties, values) is { } key ? previews.GetValueOrDefault(key) : null;

	/// <summary>Works out every preview of a type. Runs the user's code.</summary>
	/// <param name="kind">With its code.</param>
	/// <param name="failed">Gets what goes wrong. There are no previews at that place then.</param>
	internal static CustomSchema Describe(CustomKind kind, Action<Exception> failed)
	{
		var schema = kind.Schema;
		foreach (var preview in kind.Previews.OrEmpty())
		{
			try
			{
				schema = preview.Place switch
				{
					CustomPreview.OfType => schema with { Previews = All(schema.Properties, preview.Read) },
					CustomPreview.OfShown when schema.Shown is { } shown => schema with { Shown = shown with { Previews = All(shown.Parts, preview.Read) } },
					var place => schema with
					{
						Properties =
						[
							..schema.Properties.Select(setting => CustomPreview.OfProperty + setting.Name == place
								? setting with { Previews = All(setting.Parts, preview.Read) }
								: setting),
						],
					},
				};
			}
			catch (Exception exception)
			{
				failed(exception);
			}
		}

		return schema;
	}

	/// <summary>Null if there are too many, or if the settings aren't all a short list.</summary>
	private static ImmutableSortedDictionary<string, string>? All(ImmutableArray<CustomSettingSchema> settings, Func<CustomReader, string?> read)
	{
		var combinations = new List<JsonObject> { new() };
		foreach (var setting in settings.OrEmpty())
		{
			JsonValue[] choices = setting.Value switch
			{
				CustomValueKinds.Boolean => [JsonValue.Create(false), JsonValue.Create(true)],
				CustomValueKinds.Enum => [..setting.Options.OrEmpty().Select(static option => JsonValue.Create(option))],
				_ when setting is { Choices: { IsDefaultOrEmpty: false } numbers, List: false } => [..numbers.Select(number => CustomNumbers.ToJson(setting, number))],
				_ => [],
			};
			if (combinations.Count * choices.Length is 0 or > Most)
			{
				return null;
			}

			combinations =
			[
				..combinations.SelectMany(_ => choices, (made, choice) =>
				{
					var next = made.DeepClone().AsObject();
					next.Add(setting.Name, choice.DeepClone());
					return next;
				}),
			];
		}

		var previews = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
		foreach (var values in combinations)
		{
			if (read(new(values, NoParts.Instance)) is { } preview)
			{
				previews.Add(Of(settings, values)!, preview);
			}
		}

		return previews.ToImmutable();
	}

	/// <summary>How something looks doesn't depend on which device it is, and a preview has no profile that could tell.</summary>
	internal sealed class NoParts : ICustomValueSource
	{
		public static readonly NoParts Instance = new();

		public IAxisModifier Modifier(ModifierDto modifier) => throw new NotSupportedException();
		public IMacroAction MacroAction(MacroActionDto action) => throw new NotSupportedException();
		public IAxisSource AxisSource(AxisSourceDto source) => throw new NotSupportedException();
		public IButtonSource ButtonSource(ButtonSourceDto source) => throw new NotSupportedException();
		public ButtonTarget ButtonTarget(ButtonTargetDto target) => throw new NotSupportedException();
		public InputDeviceRef InputDevice(string alias) => new(0) { Identity = new() { ProductName = alias, ProductGuid = Guid.Empty } };
		public string InputDeviceName(string alias) => alias;
		public uint OutputDevice(string id) => 0;
		public object Connection(Type type, string? name) => throw new NotSupportedException();
	}
}

