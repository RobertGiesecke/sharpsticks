using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>One side of a grid: every combination of its settings, by a number. That of the last setting changes first.</summary>
internal sealed class GridSide
{
	/// <summary>A range without steps has that many values here.</summary>
	private const int Unstepped = 1001;

	private readonly ImmutableArray<long> _Counts;

	/// <param name="settings">Empty for a side that has only one row or column.</param>
	public GridSide(ImmutableArray<CustomSettingSchema> settings)
	{
		Settings = settings;
		_Counts = [..settings.Select(CountOf)];
		Count = _Counts.Aggregate(1L, static (all, count) => all * count);
	}

	/// <param name="all">The settings of the type or value.</param>
	/// <param name="names">Those of this side.</param>
	public static GridSide Of(ImmutableArray<CustomSettingSchema> all, ImmutableArray<string> names) =>
		new([..names.OrEmpty().Select(name => all.OrEmpty().FirstOrDefault(setting => setting.Name == name)).OfType<CustomSettingSchema>()]);

	public ImmutableArray<CustomSettingSchema> Settings { get; }

	/// <summary>0 if nobody has asked the code yet what there is to choose from.</summary>
	public long Count { get; }

	/// <summary>Which combinations have a tile, if there is room for so many.</summary>
	public ImmutableArray<long> Shown(int tiles) => [..Enumerable.Range(0, tiles).Select(tile => At(tile, tiles))];

	/// <summary>The combination of a tile. They are evenly spaced if not all have one, and the first and the last always do.</summary>
	public long At(int tile, int tiles) => tiles >= Count ? tile : tiles == 1 ? 0 : (long)Math.Round(tile * (Count - 1.0) / (tiles - 1));

	/// <summary>The tile that a combination is at or next to.</summary>
	public int TileOf(long index, int tiles) => tiles >= Count ? (int)index : tiles == 1 ? 0 : (int)Math.Round(index * (tiles - 1.0) / (Count - 1));

	/// <summary>The numbers of these combinations, as <see cref="GridQuestion.Across"/> has them.</summary>
	public ImmutableArray<double> Numbers(ImmutableArray<long> indexes)
	{
		if (Settings.IsEmpty)
		{
			return [];
		}

		var numbers = new double[indexes.Length * Settings.Length];
		for (var tile = 0; tile < indexes.Length; tile++)
		{
			var rest = indexes[tile];
			for (var number = Settings.Length - 1; number >= 0; number--)
			{
				numbers[tile * Settings.Length + number] = NumberAt(Settings[number], rest % _Counts[number]);
				rest /= _Counts[number];
			}
		}

		return ImmutableArray.Create(numbers);
	}

	/// <summary>Puts a combination into the settings.</summary>
	/// <param name="leavesOutUsual">What is the default anyway isn't stored.</param>
	public void Set(JsonObject values, long index, bool leavesOutUsual = false)
	{
		for (var number = Settings.Length - 1; number >= 0; number--)
		{
			var setting = Settings[number];
			var value = JsonAt(setting, index % _Counts[number]);
			index /= _Counts[number];
			if (leavesOutUsual && !setting.Required && setting.DefaultJson is { } usual && JsonNode.DeepEquals(JsonNode.Parse(usual), value))
			{
				values.Remove(setting.Name);
			}
			else
			{
				values[setting.Name] = value;
			}
		}
	}

	/// <summary>The combination that is set. Null if one of the settings isn't, or has a value that can't be chosen. Of a range, the nearest step counts.</summary>
	public long? IndexOf(JsonObject? values)
	{
		var index = 0L;
		for (var number = 0; number < Settings.Length; number++)
		{
			var setting = Settings[number];
			var value = values?[setting.Name] ?? (setting.DefaultJson is { } usual ? JsonNode.Parse(usual) : null);
			if (value is not JsonValue plain || IndexOf(setting, plain) is not { } place)
			{
				return null;
			}

			index = index * _Counts[number] + place;
		}

		return index;
	}

	private static long CountOf(CustomSettingSchema setting) => setting.Value switch
	{
		CustomValueKinds.Boolean => 2,
		CustomValueKinds.Enum => setting.Options.OrEmpty().Length,
		_ when setting.Choices is { } choices => choices.OrEmpty().Length,
		_ when Range(setting) is var (min, max, step) => (long)Math.Floor((max - min) / step + 1e-6) + 1,
		_ => 0,
	};

	private static (double Min, double Max, double Step)? Range(CustomSettingSchema setting)
	{
		var kind = setting is { Min: not null, Max: not null } ? null : SliderMath.Of(setting);
		return (setting.Min ?? kind?.Min, setting.Max ?? kind?.Max) is ({ } min, { } max) && max > min
			? (min, max, setting.Step is { } step and > 0.0 ? step : setting.Integer ? 1.0 : (max - min) / (Unstepped - 1))
			: null;
	}

	private static double NumberAt(CustomSettingSchema setting, long index) =>
		setting.Value is CustomValueKinds.Boolean or CustomValueKinds.Enum ? index
		: setting.Choices is { } choices ? choices[(int)index]
		: Range(setting) is var (min, _, step) ? Math.Round(min + index * step, 9)
		: 0.0;

	private static JsonValue JsonAt(CustomSettingSchema setting, long index) => setting.Value switch
	{
		CustomValueKinds.Boolean => JsonValue.Create(index == 1),
		CustomValueKinds.Enum => JsonValue.Create(setting.Options[(int)index]),
		_ => CustomNumbers.ToJson(setting, NumberAt(setting, index)),
	};

	private static long? IndexOf(CustomSettingSchema setting, JsonValue value)
	{
		switch (setting.Value)
		{
			case CustomValueKinds.Boolean:
				return value.TryGetValue(out bool isOn) ? isOn ? 1 : 0 : null;
			case CustomValueKinds.Enum:
				return value.TryGetValue(out string? option) && setting.Options.OrEmpty().IndexOf(option) is >= 0 and var place ? place : null;
		}

		if (Number(value) is not { } number)
		{
			return null;
		}

		if (setting.Choices is { } choices)
		{
			return choices.OrEmpty().IndexOf(number) is >= 0 and var chosen ? chosen : null;
		}

		return Range(setting) is var (min, max, step) && number >= min && number <= max ? Math.Min((long)Math.Round((number - min) / step), CountOf(setting) - 1) : null;
	}

	/// <summary>A number of any type that it was made from. Null if it is none.</summary>
	private static double? Number(JsonValue value) => value.GetValueKind() == System.Text.Json.JsonValueKind.Number
		? double.Parse(value.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture)
		: null;
}

/// <summary>How many tiles a grid has on the screen, and how large they are.</summary>
/// <param name="Width">Of a tile, in pixels.</param>
/// <param name="Height">Of a tile, in pixels.</param>
internal readonly record struct GridLayout(int Columns, int Rows, int Width, int Height)
{
	private const int MostHeight = 256;
	private const int Largest = 22;

	/// <summary>With smaller tiles, lines between them would be most of the grid.</summary>
	private const int SmallestWithLines = 8;

	/// <summary>A text needs more room than a color, but a few short ones don't need all there is.</summary>
	private const int LargestText = 96;

	public bool HasLines => Width >= SmallestWithLines && Height >= SmallestWithLines;

	/// <param name="room">How wide the grid can be, in pixels.</param>
	/// <param name="isText">The tiles have a text.</param>
	public static GridLayout Of(long across, long down, int room, bool isText)
	{
		room = Math.Max(room, 1);
		var (columns, rows) = ((int)Math.Min(across, room), (int)Math.Min(down, MostHeight));
		var (width, height) = (Math.Clamp(room / columns, 1, isText ? LargestText : Largest), Math.Clamp(MostHeight / rows, 1, Largest));
		// Tiles that can be seen one by one are squares. Smaller ones use the room there is.
		if (!isText && width >= SmallestWithLines && height >= SmallestWithLines)
		{
			width = height = Math.Min(width, height);
		}

		return new(columns, rows, width, height);
	}
}

/// <summary>Colors as a picture that an <c>img</c> can show.</summary>
internal static class GridImage
{
	private const int HeaderLength = 14 + 108;

	/// <param name="colors">As in <see cref="GridAnswer.Colors"/>.</param>
	public static string Url(ReadOnlySpan<byte> colors, int columns, int rows)
	{
		var file = new byte[HeaderLength + colors.Length];
		var bytes = file.AsSpan();
		"BM"u8.CopyTo(bytes);
		Put(bytes, 2, file.Length);
		Put(bytes, 10, HeaderLength);
		Put(bytes, 14, 108);
		Put(bytes, 18, columns);
		// Negative: the first row is at the top.
		Put(bytes, 22, -rows);
		BinaryPrimitives.WriteInt16LittleEndian(bytes[26..], 1);
		BinaryPrimitives.WriteInt16LittleEndian(bytes[28..], 32);
		// The masks below say where the colors are, which is the only way to have one for how opaque it is.
		Put(bytes, 30, 3);
		Put(bytes, 34, colors.Length);
		Put(bytes, 54, 0x00FF0000);
		Put(bytes, 58, 0x0000FF00);
		Put(bytes, 62, 0x000000FF);
		Put(bytes, 66, unchecked((int)0xFF000000));
		Put(bytes, 70, 0x73524742);
		colors.CopyTo(bytes[HeaderLength..]);
		return "data:image/bmp;base64," + Convert.ToBase64String(file);
	}

	private static void Put(Span<byte> bytes, int at, int number) => BinaryPrimitives.WriteInt32LittleEndian(bytes[at..], number);
}
