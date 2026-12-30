using System.Collections.Immutable;
using System.Globalization;
using Microsoft.AspNetCore.Components;

namespace SharpSticks.ProfileEditor;

/// <summary>A piece of a name that is seen or not.</summary>
/// <param name="Start">Where in the name it begins. It goes up to the next one.</param>
/// <param name="Room">How much room it needs with all that comes after it, in pixels.</param>
public readonly record struct NameCutPart(int Start, double Room);

/// <summary>
/// How a name is shown where it doesn't fit and its beginning is also that of another name: "…" and as much of its end as
/// fits. That starts at a word, such as "…Horizontal" for "ThumbStickHorizontal", or in the middle of one if only that tells the
/// name from all others: "…izontalFine" beside "GimbalVerticalFine".
/// </summary>
public sealed record NameCut
{
	// How much wider a letter is that a filter has found, in pixels.
	private const double Bolder = 0.7;

	/// <summary>The room that the whole name needs, in pixels.</summary>
	public required int Need { get; init; }

	/// <summary>From the beginning of the name. The last one is always seen.</summary>
	public required ImmutableArray<NameCutPart> Parts { get; init; }

	// Compared by the rows of a list, which are drawn again only if something in them has changed.
	public bool Equals(NameCut? other) => other is not null && Need == other.Need && Parts.AsSpan().SequenceEqual(other.Parts.AsSpan());

	public override int GetHashCode() => HashCode.Combine(Need, Parts.Length);

	/// <summary>
	/// The text with the found letters marked, see <see cref="ControlsFilter.Marked"/>. All of the name is in the page, and which part
	/// is seen depends on the room, see names.css.
	/// </summary>
	public RenderFragment Marked(string name, int[]? positions) => builder =>
	{
		builder.OpenElement(0, "span");
		builder.AddAttribute(1, "class", "cut");
		builder.AddAttribute(2, "style", string.Create(CultureInfo.InvariantCulture, $"--need:{Need}px;--wide:{Need + 2 + (int)((positions?.Length ?? 0) * Bolder)}px"));
		builder.OpenElement(3, "span");
		builder.AddAttribute(4, "class", "cut-dots");
		builder.CloseElement();
		for (var index = 0; index < Parts.Length; index++)
		{
			var (from, room) = Parts[index];
			var isLast = index + 1 == Parts.Length;
			var to = isLast ? name.Length : Parts[index + 1].Start;
			builder.OpenElement(5, "span");
			builder.AddAttribute(6, "class", isLast ? "cut-end" : "cut-part");
			if (!isLast)
			{
				builder.AddAttribute(7, "style", string.Create(CultureInfo.InvariantCulture, $"--at:{room:0.#}px"));
			}

			builder.AddContent(8, ControlsFilter.Marked(name[from..to], ControlsFilter.Part(positions, from, to)));
			builder.CloseElement();
		}

		builder.CloseElement();
	};
}

/// <summary>The names of a list that could be taken for each other if they were cut at their end.</summary>
public sealed class NameCuts
{
	public static NameCuts None { get; } = new([], TextWidth.Plain);

	// "…" in IBM Plex Sans.
	private const double Dots = 0.876;

	// Two names look the same as long as fewer than about two letters more than what they share can be seen.
	private const double MoreLetters = 1.2;

	// No column of a list is narrower. What needs less always fits.
	private const double Narrowest = 40.0;

	private readonly Dictionary<string, NameCut> _Cuts = [];

	/// <param name="names">All names that stand below each other, also those that a filter has hidden: a name must not look different while somebody types.</param>
	/// <param name="size">The size of the text, for example <see cref="TextWidth.Plain"/>.</param>
	public NameCuts(IEnumerable<string> names, double size)
	{
		string[] sorted = [..names.Where(static name => name.Length > 0).Distinct().Order(StringComparer.Ordinal)];
		Dictionary<string, int>? ends = null;
		for (var index = 0; index < sorted.Length; index++)
		{
			var name = sorted[index];

			// In this order, the names with the longest beginning in common are neighbors.
			var shared = index > 0 ? Shared(name, sorted[index - 1]) : 0;
			for (var next = index + 1; next < sorted.Length; next++)
			{
				var other = sorted[next];
				if (other.StartsWith(name, StringComparison.Ordinal) && IsBoundary(other, name.Length))
				{
					// "Wheel press harder" leaves out "Wheel press", which is then the only one that looks like that.
					continue;
				}

				shared = Math.Max(shared, Shared(name, other));
				break;
			}

			if (shared > 0 && Math.Min(TextWidth.Of(name, size), TextWidth.Of(name[..shared], size) + (MoreLetters + Dots) * size) > Narrowest)
			{
				ends ??= SharedEnds(sorted);
				_Cuts.Add(name, Cut(name, ends[name], size));
			}
		}
	}

	/// <summary>Null for a name that is just cut at its end.</summary>
	public NameCut? this[string name] => _Cuts.GetValueOrDefault(name);

	/// <param name="name">The name.</param>
	/// <param name="shared">How many letters at its end are also those of another name.</param>
	/// <param name="size">The size of the text.</param>
	private static NameCut Cut(string name, int shared, double size)
	{
		// The browser rounds too.
		var need = (int)Math.Ceiling(TextWidth.Of(name, size)) + 1;
		var parts = ImmutableArray.CreateBuilder<NameCutPart>();
		parts.Add(new(0, need));

		// Up to the last word that still tells the name from all others, whole words come and go. After that, letters do.
		var last = 0;
		for (var at = 1; at < name.Length - shared; at++)
		{
			if (BeginsWord(name, at))
			{
				last = at;
			}
		}

		for (var at = 1; at < name.Length && parts[^1].Room > Narrowest; at++)
		{
			// Both halves of a letter outside the usual ones go together.
			if (at > last ? !char.IsLowSurrogate(name[at]) : BeginsWord(name, at))
			{
				parts.Add(new(at, Math.Min(need, TextWidth.Of(name[at..], size) + Dots * size + 1.0)));
			}
		}

		return new() { Need = need, Parts = parts.DrainToImmutable() };
	}

	/// <summary>For each name how much of its end another one has too.</summary>
	private static Dictionary<string, int> SharedEnds(string[] names)
	{
		(string Name, string Back)[] sorted = [..names.Select(static name => (name, Back(name))).OrderBy(static name => name.Item2, StringComparer.Ordinal)];
		var ends = new Dictionary<string, int>(sorted.Length);
		for (var index = 0; index < sorted.Length; index++)
		{
			var (name, back) = sorted[index];
			ends.Add(name, Math.Max(index > 0 ? Shared(back, sorted[index - 1].Back) : 0, index + 1 < sorted.Length ? Shared(back, sorted[index + 1].Back) : 0));
		}

		return ends;
	}

	private static string Back(string name) => string.Create(name.Length, name, static (letters, name) =>
	{
		name.CopyTo(letters);
		letters.Reverse();
	});

	private static int Shared(string one, string other) => one.AsSpan().CommonPrefixLength(other);

	private static bool IsBoundary(string name, int at) => at < name.Length && (IsSeparator(name[at]) || BeginsWord(name, at));
	private static bool IsSeparator(char letter) => letter is ' ' or '_';

	private static bool BeginsWord(string name, int at)
	{
		var (before, letter) = (name[at - 1], name[at]);
		return !IsSeparator(letter) && (IsSeparator(before)
			|| char.IsDigit(letter) && !char.IsDigit(before)
			|| char.IsUpper(letter) && (!char.IsUpper(before) || at + 1 < name.Length && char.IsLower(name[at + 1])));
	}
}
