using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// How values look without any code: the first three settings are red, green and blue, or hue, saturation and brightness if one is
/// called <c>hue</c>. A text has the first letter of each option.
/// </summary>
internal static class MadeUpPreviews
{
	/// <param name="build">The file with the made-up build.</param>
	public static GridAnswer Answer(CustomKinds kinds, GridQuestion question, string build)
	{
		var schema = kinds.Find(question.Type, question.Package)?.Schema;
		if (schema is null || CustomPlace.PreviewOf(schema, question.Place) is not { } preview)
		{
			throw new ProfileException(new ProfileProblem { Severity = ProblemSeverity.Error, Code = "custom.unavailable", Path = string.Empty, Message = "There is no such preview." });
		}

		if (question.HighEnd is { } high && schema.Shown is { } shown)
		{
			GridAnswer[] steps = [..Enumerable.Range(0, question.Steps).Select(step => Answer(kinds, question with { HighEnd = null, Values = (JsonObject)AxisValues.Between(shown, question.Values, high, step / (question.Steps - 1.0)) }, build))];
			return new() { Colors = preview == CustomPreviews.Color ? [..steps.SelectMany(static step => step.Colors!)] : null, Texts = preview == CustomPreviews.Color ? null : [..steps.SelectMany(static step => step.Texts!.Value)] };
		}

		var grid = question.Place == CustomPreview.OfType ? schema.Grid : CustomPlace.ValueAt(schema, question.Place)?.Grid;
		var settings = CustomPlace.SettingsOf(schema, question.Place);
		var isSingle = question.Across.IsDefaultOrEmpty && question.Down.IsDefaultOrEmpty;
		string[] across = isSingle || grid is null ? [] : [..grid.Across];
		string[] down = isSingle || grid is null ? [] : [..grid.Down];
		var columns = across.Length == 0 ? 1 : question.Across.Length / across.Length;
		var rows = down.Length == 0 ? 1 : question.Down.Length / down.Length;
		var isColor = preview == CustomPreviews.Color;
		var colors = new byte[isColor ? columns * rows * sizeof(int) : 0];
		var texts = new string?[isColor ? 0 : columns * rows];
		using var document = JsonDocument.Parse(build);
		var (bad, message) = document.RootElement.TryGetProperty("noPreviews", out var none) && (!isSingle || none.GetProperty("count").GetInt32() < 0) ? (none.GetProperty("count").GetInt32(), none.GetProperty("message").GetString()) : (0, null);

		if (bad < 0)
		{
			throw new ProfileException(new ProfileProblem { Severity = ProblemSeverity.Error, Code = "custom.unavailable", Path = string.Empty, Message = message ?? "There is no program." });
		}

		var numbers = settings.ToDictionary(static setting => setting.Name, setting => Number(setting, question.Values));
		for (var tile = bad; tile < columns * rows; tile++)
		{
			for (var index = 0; index < across.Length; index++)
			{
				numbers[across[index]] = question.Across[tile % columns * across.Length + index];
			}

			for (var index = 0; index < down.Length; index++)
			{
				numbers[down[index]] = question.Down[tile / columns * down.Length + index];
			}

			if (isColor)
			{
				BinaryPrimitives.WriteInt32LittleEndian(colors.AsSpan(tile * sizeof(int)), Color(settings, numbers));
			}
			else
			{
				texts[tile] = string.Concat(settings.Where(static setting => setting.Value == CustomValueKinds.Enum).Select(setting => char.ToUpperInvariant(setting.Options[(int)numbers[setting.Name]][0])));
			}
		}

		return new() { Colors = isColor ? colors : null, Texts = isColor ? null : [..texts], Failed = bad, Error = message };
	}

	private static double Number(CustomSettingSchema setting, JsonObject values)
	{
		var value = values[setting.Name] ?? (setting.DefaultJson is { } usual ? JsonNode.Parse(usual) : null);
		return value?.GetValueKind() switch
		{
			JsonValueKind.True => 1,
			JsonValueKind.Number => double.Parse(value.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture),
			JsonValueKind.String => Math.Max(setting.Options.OrEmpty().IndexOf(value.GetValue<string>()), 0),
			_ => 0,
		};
	}

	private static int Color(ImmutableArray<CustomSettingSchema> settings, Dictionary<string, double> numbers)
	{
		double[] shares = [..settings.Where(static setting => setting.Value != CustomValueKinds.InputDevice).Take(3).Select(setting => Share(setting, numbers[setting.Name])), 0, 0, 0];
		var (red, green, blue) = settings.Any(static setting => setting.Name == "hue") ? (Channel(5), Channel(3), Channel(1)) : (shares[0], shares[1], shares[2]);
		return unchecked((int)0xFF000000) | Byte(red) << 16 | Byte(green) << 8 | Byte(blue);

		double Channel(double number)
		{
			var place = (number + shares[0] * 6) % 6;
			return shares[2] - shares[2] * shares[1] * Math.Clamp(Math.Min(place, 4 - place), 0, 1);
		}

		static int Byte(double share) => (int)Math.Round(255 * Math.Clamp(share, 0, 1));
	}

	/// <summary>From 0 to 1.</summary>
	private static double Share(CustomSettingSchema setting, double number)
	{
		var (low, high) = setting.Value == CustomValueKinds.Enum ? (0, setting.Options.Length - 1)
			: setting.Choices is { IsDefaultOrEmpty: false } choices ? (choices.Min(), choices.Max())
			: (setting.Min ?? 0, setting.Max ?? 1);
		return high > low ? (number - low) / (high - low) : 0;
	}
}
