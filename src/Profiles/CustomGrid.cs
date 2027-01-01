using System.Drawing;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SharpSticks.Profiles;

/// <summary>From <see cref="ChoiceGridAttribute"/>: which settings a grid is made of, by the names they have in profiles.</summary>
public sealed record CustomGridSchema
{
	/// <summary>From left to right. The last one changes with each tile.</summary>
	public required ImmutableArray<string> Across { get; init; }

	/// <summary>From top to bottom. The last one changes with each tile.</summary>
	public required ImmutableArray<string> Down { get; init; }

	/// <summary>A tile shows the preview. If not, the names of what it sets.</summary>
	public bool Shows { get; init; }

	internal static void Write(Utf8JsonWriter writer, CustomGridSchema? grid)
	{
		if (grid is null)
		{
			return;
		}

		writer.WriteStartObject("grid");
		WriteNames("across", grid.Across);
		WriteNames("down", grid.Down);
		if (grid.Shows)
		{
			writer.WriteBoolean("shows", true);
		}

		writer.WriteEndObject();

		void WriteNames(string name, ImmutableArray<string> names)
		{
			writer.WriteStartArray(name);
			foreach (var setting in names.OrEmpty())
			{
				writer.WriteStringValue(setting);
			}

			writer.WriteEndArray();
		}
	}

	internal static CustomGridSchema? Read(JsonElement json)
	{
		return json.TryGetProperty("grid", out var grid)
			? new() { Across = Names("across"), Down = Names("down"), Shows = grid.TryGetProperty("shows", out var shows) && shows.GetBoolean() }
			: null;

		ImmutableArray<string> Names(string name) => grid.TryGetProperty(name, out var names) ? [..names.EnumerateArray().Select(static setting => setting.GetString()!)] : [];
	}
}

/// <summary>Asks the code of a type for the numbers of a <see cref="ChooseFromAttribute"/>. Written by the source generator.</summary>
/// <param name="Place">Whose setting it is, see <see cref="CustomPreview"/>.</param>
/// <param name="Setting">Its name in profiles.</param>
/// <param name="Read">Asks the property.</param>
public sealed record CustomChoices(string Place, string Setting, Func<ImmutableArray<double>> Read)
{
	public static ImmutableArray<double> OfSpan<T>(ReadOnlySpan<T> numbers) where T : INumber<T>
	{
		var choices = ImmutableArray.CreateBuilder<double>(numbers.Length);
		foreach (var number in numbers)
		{
			choices.Add(double.CreateChecked(number));
		}

		return choices.MoveToImmutable();
	}

	public static ImmutableArray<double> OfList<T>(IEnumerable<T> numbers) where T : INumber<T> => [..numbers.Select(double.CreateChecked)];

	/// <summary>The kind with all of them in its description. Runs the user's code.</summary>
	/// <param name="kind">With its code.</param>
	/// <param name="failed">Gets what goes wrong. Nobody knows the numbers of that setting then.</param>
	internal static CustomKind Fill(CustomKind kind, Action<Exception>? failed = null)
	{
		foreach (var choices in kind.Choices.OrEmpty())
		{
			if (CustomPlace.SettingsOf(kind.Schema, choices.Place).FirstOrDefault(setting => setting.Name == choices.Setting) is not { Choices.IsDefaultOrEmpty: true })
			{
				continue;
			}

			try
			{
				ImmutableArray<double> numbers = [..choices.Read().Distinct()];
				if (numbers.IsEmpty)
				{
					throw new InvalidOperationException($"There is nothing to choose from for '{choices.Setting}'.");
				}

				kind = kind with { Schema = CustomPlace.Change(kind.Schema, choices.Place, choices.Setting, setting => setting with { Choices = numbers }) };
			}
			catch (Exception exception)
			{
				failed?.Invoke(exception);
			}
		}

		return kind;
	}
}

/// <summary>The settings of a type itself, or of one of its values that is made of several.</summary>
internal static class CustomPlace
{
	/// <summary>What the place of a setting is called.</summary>
	public static string OfProperty(string name) => CustomPreview.OfProperty + name;

	/// <summary>The setting that is made of parts. Null for the type itself, or if there is none.</summary>
	public static CustomSettingSchema? ValueAt(CustomSchema schema, string place) => place == CustomPreview.OfShown
		? schema.Shown
		: schema.Properties.OrEmpty().FirstOrDefault(setting => OfProperty(setting.Name) == place);

	public static ImmutableArray<CustomSettingSchema> SettingsOf(CustomSchema schema, string place) =>
		(place == CustomPreview.OfType ? schema.Properties : ValueAt(schema, place)?.Parts ?? []).OrEmpty();

	public static string? PreviewOf(CustomSchema schema, string place) => place == CustomPreview.OfType ? schema.Preview : ValueAt(schema, place)?.Preview;

	public static CustomSchema Change(CustomSchema schema, string place, string name, Func<CustomSettingSchema, CustomSettingSchema> change)
	{
		return place switch
		{
			CustomPreview.OfType => schema with { Properties = In(schema.Properties) },
			CustomPreview.OfShown => schema.Shown is { } shown ? schema with { Shown = shown with { Parts = In(shown.Parts) } } : schema,
			_ => schema with { Properties = [..schema.Properties.OrEmpty().Select(setting => OfProperty(setting.Name) == place ? setting with { Parts = In(setting.Parts) } : setting)] },
		};

		ImmutableArray<CustomSettingSchema> In(ImmutableArray<CustomSettingSchema> settings) => [..settings.OrEmpty().Select(setting => setting.Name == name ? change(setting) : setting)];
	}
}

/// <summary>What the page asks: how the tiles of a grid look, or a single value.</summary>
public sealed record GridQuestion
{
	/// <summary>More would only be a waste: no grid of the page has so many pixels.</summary>
	public const int MostTiles = 1 << 19;

	public required string Type { get; init; }
	public string? Package { get; init; }

	/// <summary>Whose preview it is, see <see cref="CustomPreview"/>.</summary>
	public required string Place { get; init; }

	/// <summary>What is set now. A tile only changes what the grid names.</summary>
	public required JsonObject Values { get; init; }

	/// <summary>
	/// For each column a number for each setting of <see cref="CustomGridSchema.Across"/>. For an enum, that is the place among its options, and
	/// for a bool 0 or 1. Empty together with <see cref="Down"/>: only what is set now.
	/// </summary>
	public ImmutableArray<double> Across { get; init; } = [];

	/// <summary>The same for each row, with <see cref="CustomGridSchema.Down"/>.</summary>
	public ImmutableArray<double> Down { get; init; } = [];

	/// <summary>
	/// For a rule that follows an axis: the value at its high end, and <see cref="Values"/> is the one at the low end. The answer has
	/// <see cref="Steps"/> tiles from one to the other. Only for what an output shows.
	/// </summary>
	public JsonObject? HighEnd { get; init; }

	/// <summary>Only with <see cref="HighEnd"/>.</summary>
	public int Steps { get; init; }
}

/// <summary>How the tiles look, row by row.</summary>
public sealed record GridAnswer
{
	/// <summary>Four bytes each: blue, green, red and how opaque, which is 0 for a tile that shows nothing. Null if the preview is a text.</summary>
	public byte[]? Colors { get; init; }

	public ImmutableArray<string?>? Texts { get; init; }

	/// <summary>How many the code threw for. They show nothing.</summary>
	public int Failed { get; init; }

	/// <summary>What it said the first time.</summary>
	public string? Error { get; init; }
}

/// <summary>Works out the tiles of a grid. Written by the source generator.</summary>
public abstract class CustomGrid(string place)
{
	/// <summary>See <see cref="CustomPreview"/>.</summary>
	public string Place { get; } = place;

	/// <summary>A color as one number, for <see cref="GridAnswer.Colors"/>.</summary>
	public static int Pack(Color color) => color.A == 0 ? 0 : color.ToArgb();

	/// <summary>A color as the text that is stored nowhere but shown everywhere. Null for one that is transparent.</summary>
	public static string? Text(Color color) => color.A == 0 ? null : string.Create(CultureInfo.InvariantCulture, $"#{color.R:X2}{color.G:X2}{color.B:X2}");

	/// <exception cref="FormatException">It is something else than <c>#RRGGBB</c>.</exception>
	internal static int Pack(string? color) => string.IsNullOrEmpty(color) ? 0
		: color.Length == 7 && color[0] == '#' && int.TryParse(color.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var number) ? number | unchecked((int)0xFF000000)
		: throw new FormatException($"'{color}' is not a color such as #FF8000.");

	internal abstract void Fill(GridQuestion question, CustomReader values, int across, int down, Tiles tiles, CancellationToken cancellation);

	/// <summary>Answers a question. Runs the user's code.</summary>
	/// <exception cref="InvalidOperationException">There is no such preview, or the numbers don't fit it.</exception>
	public static GridAnswer Answer(CustomKinds kinds, GridQuestion question, CancellationToken cancellation)
	{
		if (kinds.Find(question.Type, question.Package) is not { } kind || CustomPlace.PreviewOf(kind.Schema, question.Place) is not { } shown)
		{
			throw new InvalidOperationException($"'{question.Type}' has no preview there.");
		}

		if (question.HighEnd is { } high)
		{
			return AnswerAlong(kind, question, high, shown == CustomPreviews.Color);
		}

		var schema = question.Place == CustomPreview.OfType ? kind.Schema.Grid : CustomPlace.ValueAt(kind.Schema, question.Place)?.Grid;
		var isSingle = question.Across.IsDefaultOrEmpty && question.Down.IsDefaultOrEmpty;
		var (across, down) = isSingle ? (1, 1) : (Count(question.Across, schema?.Across ?? []), Count(question.Down, schema?.Down ?? []));
		if (across == 0 || down == 0 || (long)across * down > GridQuestion.MostTiles)
		{
			throw new InvalidOperationException("The numbers don't fit the grid.");
		}

		var tiles = new Tiles(across * down, shown == CustomPreviews.Color);
		var values = new CustomReader(WithoutParts(CustomPlace.SettingsOf(kind.Schema, question.Place), question.Values), PreviewKeys.NoParts.Instance);
		if (isSingle)
		{
			var preview = kind.Previews.OrEmpty().FirstOrDefault(preview => preview.Place == question.Place) ?? throw new InvalidOperationException($"'{question.Type}' has no preview there.");
			try
			{
				tiles.Set(0, preview.Read(values));
			}
			catch (Exception exception)
			{
				tiles.Fail(1, exception);
			}
		}
		else
		{
			var grid = kind.Grids.OrEmpty().FirstOrDefault(grid => grid.Place == question.Place) ?? throw new InvalidOperationException($"'{question.Type}' has no grid there.");
			grid.Fill(question, values, across, down, tiles, cancellation);
		}

		return tiles.ToAnswer();

		static int Count(ImmutableArray<double> numbers, ImmutableArray<string> names) => names.IsDefaultOrEmpty
			? numbers.IsDefaultOrEmpty ? 1 : 0
			: numbers.OrEmpty().Length % names.Length == 0 ? numbers.OrEmpty().Length / names.Length : 0;
	}

	private static GridAnswer AnswerAlong(CustomKind kind, GridQuestion question, JsonObject high, bool isColor)
	{
		if (question.Place != CustomPreview.OfShown || kind.Schema.Shown is not { } shown || question.Steps is < 2 or > 4096
		    || kind.Previews.OrEmpty().FirstOrDefault(preview => preview.Place == question.Place) is not { } preview)
		{
			throw new InvalidOperationException($"'{question.Type}' has nothing there that could follow an axis.");
		}

		var tiles = new Tiles(question.Steps, isColor);
		for (var step = 0; step < question.Steps; step++)
		{
			try
			{
				var value = (JsonObject)AxisValues.Between(shown, question.Values, high, step / (question.Steps - 1.0));
				tiles.Set(step, preview.Read(new(WithoutParts(shown.Parts.OrEmpty(), value), PreviewKeys.NoParts.Instance)));
			}
			catch (Exception exception)
			{
				tiles.Fail(1, exception);
			}
		}

		return tiles.ToAnswer();
	}

	/// <summary>A preview can't depend on what only a running profile has, so such a setting is left out if that is possible.</summary>
	private static JsonObject WithoutParts(ImmutableArray<CustomSettingSchema> settings, JsonObject values)
	{
		var result = (JsonObject)values.DeepClone();
		foreach (var setting in settings)
		{
			if (!setting.Required && setting.Value is CustomValueKinds.Modifier or CustomValueKinds.MacroAction or CustomValueKinds.AxisSource or CustomValueKinds.ButtonSource
				    or CustomValueKinds.ButtonTarget or CustomValueKinds.Connection)
			{
				result.Remove(setting.Name);
			}
			else if (setting is { Required: true, List: false, Value: CustomValueKinds.InputDevice or CustomValueKinds.OutputDevice or CustomValueKinds.Layer or CustomValueKinds.Text or CustomValueKinds.Process } && result[setting.Name] is null)
			{
				// Still to be chosen, but the tiles are there to choose from.
				result[setting.Name] = string.Empty;
			}
		}

		return result;
	}

	internal sealed class Tiles(int count, bool isColor)
	{
		private readonly byte[] _Colors = isColor ? new byte[count * sizeof(int)] : [];
		private readonly string?[] _Texts = isColor ? [] : new string?[count];
		private int _Failed;
		private string? _Error;

		public void Set(int index, int color) => System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(_Colors.AsSpan(index * sizeof(int)), color);

		public void Set(int index, string? text)
		{
			if (isColor)
			{
				Set(index, Pack(text));
			}
			else
			{
				_Texts[index] = text;
			}
		}

		public void Fail(int tiles, Exception exception)
		{
			_Failed += tiles;
			_Error ??= (exception is System.Reflection.TargetInvocationException or TypeInitializationException ? exception.InnerException ?? exception : exception).Message;
		}

		public GridAnswer ToAnswer() => new() { Colors = isColor ? _Colors : null, Texts = isColor ? null : [.._Texts], Failed = _Failed, Error = _Error };
	}
}

/// <inheritdoc/>
/// <typeparam name="T">What has the settings.</typeparam>
/// <param name="place">See <see cref="CustomPreview"/>.</param>
/// <param name="create">Makes it from what is set now.</param>
/// <param name="change">
/// It with another value of a setting: by its place in <see cref="CustomGridSchema.Across"/>, and then in <see cref="CustomGridSchema.Down"/>.
/// </param>
public sealed class CustomGrid<T>(string place, Func<CustomReader, T> create, Func<T, int, double, T> change) : CustomGrid(place)
{
	/// <summary>Its preview, if that is a color of its own type. It makes no garbage.</summary>
	public Func<T, int>? Color { get; init; }

	/// <summary>Its preview, if that is a text.</summary>
	public new Func<T, string?>? Text { get; init; }

	internal override void Fill(GridQuestion question, CustomReader values, int across, int down, Tiles tiles, CancellationToken cancellation)
	{
		T now;
		try
		{
			now = create(values);
		}
		catch (Exception exception)
		{
			tiles.Fail(across * down, exception);
			return;
		}

		var (inRow, inColumn) = (question.Across.OrEmpty(), question.Down.OrEmpty());
		var (ofRow, ofColumn) = (inRow.Length / across, inColumn.Length / down);
		for (var row = 0; row < down; row++)
		{
			cancellation.ThrowIfCancellationRequested();
			T first;
			try
			{
				first = now;
				for (var index = 0; index < ofColumn; index++)
				{
					first = change(first, ofRow + index, inColumn[row * ofColumn + index]);
				}
			}
			catch (Exception exception)
			{
				tiles.Fail(across, exception);
				continue;
			}

			for (var column = 0; column < across; column++)
			{
				try
				{
					var tile = first;
					for (var index = 0; index < ofRow; index++)
					{
						tile = change(tile, index, inRow[column * ofRow + index]);
					}

					if (Color is not null)
					{
						tiles.Set(row * across + column, Color(tile));
					}
					else
					{
						tiles.Set(row * across + column, Text?.Invoke(tile));
					}
				}
				catch (Exception exception)
				{
					tiles.Fail(1, exception);
				}
			}
		}
	}
}
