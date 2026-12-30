using System.Globalization;
using System.Text;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// How wide a text is, without asking the browser. The rows of a list are laid out one by one, so that only
/// those on screen cost something. Each has to know what its columns need to share its width between them.
/// </summary>
public static class TextWidth
{
	/// <summary>The size of plain text on the page, in pixels.</summary>
	public const double Plain = 13.0;

	/// <summary>The size of text with the class "small".</summary>
	public const double Small = 12.0;

	// The browser rounds, and the letters that a filter has found are a little bolder.
	private const double Slack = 4.0;

	// A column that is empty in all rows still has its title or its space.
	private const double Least = 24.0;

	// IBM Plex Sans Regular, in thousandths of the size of the text, from the space to "~".
	private static ReadOnlySpan<short> Advances =>
	[
		236, 284, 419, 713, 598, 927, 694, 242, 335, 335, 450, 600, 272, 399, 272, 383, 600, 600, 600, 600, 600, 600, 600, 600, 600, 600, 292, 292, 600, 600, 600, 477,
		891, 641, 653, 621, 671, 583, 559, 695, 707, 400, 510, 634, 501, 812, 707, 708, 606, 708, 640, 581, 572, 678, 609, 891, 613, 593, 580, 317, 383, 317, 600, 565,
		600, 534, 580, 503, 580, 549, 324, 528, 568, 250, 250, 527, 272, 873, 568, 560, 580, 580, 367, 487, 351, 568, 492, 768, 507, 499, 464, 343, 314, 343, 600,
	];

	/// <summary>The width in pixels. Letters that the table doesn't have count as wide ones.</summary>
	public static double Of(string? text, double size = Plain)
	{
		var sum = 0;
		foreach (var letter in text ?? string.Empty)
		{
			sum += letter switch
			{
				>= ' ' and <= '~' => Advances[letter - ' '],
				'·' => 326,
				'“' or '”' or '’' => 475,
				'→' or '←' => 1000,
				>= '\u00c0' and <= '\u024f' => 720,
				_ => 1000,
			};
		}

		return sum * size / 1000.0;
	}

	/// <summary>
	/// The beginnings that several names of a list have in common, each up to a last word: "Wheel press" for
	/// "Wheel press" and "Wheel press harder", "ThumbStick" for "ThumbStickHorizontal" and "ThumbStickVertical".
	/// Cut at the end, such names would look the same.
	/// </summary>
	public static HashSet<string> SameBeginnings(IEnumerable<string> names)
	{
		var (seen, same) = (new HashSet<string>(), new HashSet<string>());
		foreach (var name in names.Distinct())
		{
			Add(name);
			if (LastWord(name) is > 0 and var at)
			{
				Add(name[..at]);
			}
		}

		return same;

		void Add(string beginning)
		{
			if (!seen.Add(beginning))
			{
				same.Add(beginning);
			}
		}
	}

	/// <summary>Where the end begins that has to stay when the name is cut, with the space before it. Null for a name that can be cut at its end.</summary>
	/// <param name="same">The <see cref="SameBeginnings"/> of the list.</param>
	public static int? KeptEnd(string name, HashSet<string> same)
	{
		if (LastWord(name) is not (> 0 and var at) || !same.Contains(name[..at]))
		{
			return null;
		}

		// A longer end would leave a narrow column nothing of the beginning.
		at = Math.Max(at, name.Length - LongestEnd);
		return char.IsLowSurrogate(name[at]) ? at + 1 : at;
	}

	private const int LongestEnd = 7;

	// After the last space, or in a name written as one word at its last capital.
	private static int LastWord(string name)
	{
		for (var at = name.Length - 1; at > 0; at--)
		{
			if (name[at] == ' ' || char.IsUpper(name[at]) && char.IsLower(name[at - 1]))
			{
				return at;
			}
		}

		return -1;
	}

	/// <summary>The style of one row that sizes its own columns: what each of them needs. The columns themselves are in the CSS of the list.</summary>
	/// <param name="columns">The width of the text in each column.</param>
	public static string Needs(params ReadOnlySpan<double> columns)
	{
		var style = new StringBuilder();
		var sum = 0;
		for (var column = 0; column < columns.Length; column++)
		{
			var need = Need(columns[column]);
			sum += need;
			style.Append(CultureInfo.InvariantCulture, $"--n{column + 1}:{need};");
		}

		// Never zero, because the shares are divided by it.
		return style.Append(CultureInfo.InvariantCulture, $"--sum:{Math.Max(sum, 1)}").ToString();
	}

	/// <summary>
	/// The style of a list, for all its rows, so that their columns stand below each other: what the widest text
	/// of each column needs (--m1 and so on), and how the columns share the width (--w1 and so on).
	/// </summary>
	/// <param name="rows">The widths in each row.</param>
	public static string Weights(IEnumerable<double[]> rows)
	{
		double[] most = [];
		foreach (var row in rows)
		{
			if (most.Length < row.Length)
			{
				Array.Resize(ref most, row.Length);
			}

			for (var column = 0; column < row.Length; column++)
			{
				most[column] = Math.Max(most[column], row[column]);
			}
		}

		return string.Join(';', most.Select(static (width, column) => string.Create(CultureInfo.InvariantCulture, $"--w{column + 1}:{Math.Max(Need(width), Least)}fr;--m{column + 1}:{Need(width)}px")));
	}

	/// <summary>To add to <see cref="Weights"/>: what the widest of these texts needs, as another variable.</summary>
	public static string Room(string name, IEnumerable<double> widths) => string.Create(CultureInfo.InvariantCulture, $";--{name}:{Need(widths.DefaultIfEmpty(0.0).Max())}px");

	private static int Need(double width) => width <= 0.0 ? 0 : (int)Math.Ceiling(width + Slack);
}
