using System.Collections.Immutable;
using System.Globalization;
using Microsoft.AspNetCore.Components;

namespace SharpSticks.ProfileEditor;

/// <summary>A piece of a name that is seen or not.</summary>
/// <param name="Start">Where in the name it begins. It goes up to the next one.</param>
/// <param name="Room">How much room it needs with all that comes after it, in pixels.</param>
public readonly record struct NameCutPart(int Start, double Room);

/// <summary>
/// How a name is shown where it doesn't fit and only its end tells it from another name, as in "SwitchToWeaponGroup3". It is cut at its
/// end as long as two letters of what tells it from the others are seen. With less room it is "…" and as much of its end as fits. That
/// starts at a word, as in "…Group3", or in the middle of one if only that tells the name from all others.
/// </summary>
public sealed record NameCut
{
	// How much wider a letter is that a filter has found, in pixels.
	private const double Bolder = 0.7;

	/// <summary>The room that the whole name needs, in pixels.</summary>
	public required int Need { get; init; }

	/// <summary>The room from which on it is cut at its end, in pixels. As much as <see cref="Need"/> if its last letters are what tells it from the others.</summary>
	public required int Tells { get; init; }

	/// <summary>
	/// The least room in which it still says well which one it is, in pixels: cut at its end, or with whole words from its end, but
	/// not with only a digit or two. As much as <see cref="Need"/> if only the whole name does.
	/// </summary>
	public required int Shortest { get; init; }

	/// <summary>From the beginning of the name. The last one is always seen.</summary>
	public required ImmutableArray<NameCutPart> Parts { get; init; }

	// Compared by the rows of a list, which are drawn again only if something in them has changed.
	public bool Equals(NameCut? other) => other is not null && Need == other.Need && Tells == other.Tells && Shortest == other.Shortest && Parts.AsSpan().SequenceEqual(other.Parts.AsSpan());

	public override int GetHashCode() => HashCode.Combine(Need, Parts.Length);

	/// <summary>
	/// The text with the found letters marked, see <see cref="ControlsFilter.Marked"/>. All of the name is in the page, and which part
	/// is seen depends on the room, see names.css.
	/// </summary>
	public RenderFragment Marked(string name, int[]? positions) => builder =>
	{
		builder.OpenElement(0, "span");
		builder.AddAttribute(1, "class", "cut");
		builder.AddAttribute(2, "style", string.Create(CultureInfo.InvariantCulture, $"--tells:{Tells}px;--wide:{Need + 2 + (int)((positions?.Length ?? 0) * Bolder)}px"));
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

/// <summary>
/// The names of a list that would look the same if they were cut at their end, and that their end tells apart in much less room. All
/// others are just cut at their end, also "Thumb horiz…" beside "Thumb vertical": the beginning of a name says more than its end.
/// </summary>
public sealed class NameCuts
{
	public static NameCuts None { get; } = new([], TextWidth.Plain);

	// "…" in IBM Plex Sans.
	private const double PlainDots = 0.876;

	// Two names look the same as long as fewer than about two letters more than what they share can be seen.
	private const double MoreLetters = 1.2;

	// The end of a name is only worth more than its beginning if it is at most this part of what has to be seen from the beginning on to tell it from the others.
	private const double ShortEnd = 0.45;

	// No column of a list is narrower. What needs less always fits.
	private const double Narrowest = 40.0;

	private readonly Dictionary<string, NameCut> _Cuts = [];
	private readonly double _Size;
	private readonly bool _IsMono;

	/// <param name="names">All names that stand below each other, also those that a filter has hidden: a name must not look different while somebody types.</param>
	/// <param name="size">The size of the text, for example <see cref="TextWidth.Plain"/>.</param>
	/// <param name="isMono">It is in the monospace font.</param>
	public NameCuts(IEnumerable<string> names, double size, bool isMono = false)
	{
		(_Size, _IsMono) = (size, isMono);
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

			if (shared > 0 && Math.Min(Width(name), Width(name[..shared]) + MoreLetters * size + Dots) > Narrowest)
			{
				ends ??= SharedEnds(sorted);
				if (Cut(name, shared, ends[name]) is { } cut)
				{
					_Cuts.Add(name, cut);
				}
			}
		}
	}

	private double Dots => (_IsMono ? TextWidth.MonoAdvance : PlainDots) * _Size;

	private double Width(string text) => _IsMono ? TextWidth.OfMono(text, _Size) : TextWidth.Of(text, _Size);

	/// <summary>Null for a name that is just cut at its end.</summary>
	public NameCut? this[string name] => _Cuts.GetValueOrDefault(name);

	/// <summary>Null if it is better cut at its end.</summary>
	/// <param name="name">The name.</param>
	/// <param name="begins">How many letters at its beginning are also those of another name.</param>
	/// <param name="shared">The same at its end.</param>
	private NameCut? Cut(string name, int begins, int shared)
	{
		// The browser rounds too.
		var need = (int)Math.Ceiling(Width(name)) + 1;
		var parts = ImmutableArray.CreateBuilder<NameCutPart>();
		var differs = begins;
		while (differs < name.Length && IsSeparator(name[differs]))
		{
			differs++;
		}

		// With two letters of what differs.
		differs += 2;
		var tells = differs >= name.Length ? need : Math.Min(need, (int)Math.Ceiling(Width(name[..differs]) + Dots) + 1);
		parts.Add(new(0, tells));

		// Up to the last word that still tells the name from all others, whole words come and go. After that, letters do.
		var last = 0;
		for (var at = 1; at < name.Length - shared; at++)
		{
			if (BeginsWord(name, at))
			{
				last = at;
			}
		}

		if (Width(name[(last > 0 ? last : Math.Max(0, name.Length - shared - 1))..]) > tells * ShortEnd)
		{
			return null;
		}

		for (var at = 1; at < name.Length && parts[^1].Room > Narrowest; at++)
		{
			// Both halves of a letter outside the usual ones go together.
			if (at > last ? !char.IsLowSurrogate(name[at]) : BeginsWord(name, at))
			{
				parts.Add(new(at, Math.Min(tells, Width(name[at..]) + Dots + 1.0)));
			}
		}

		var shortest = parts.Where(part => part.Start <= last && part.Room > Narrowest).Select(static part => part.Room).DefaultIfEmpty(need).Min();
		return new() { Need = need, Tells = tells, Shortest = (int)Math.Ceiling(shortest), Parts = parts.DrainToImmutable() };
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
