using System.Collections.Immutable;
using System.Globalization;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>How formulas are written. Both are always understood.</summary>
public enum FormulaStyle
{
	/// <summary>"and", "or", "not", "=" and "&lt;&gt;".</summary>
	Words,

	/// <summary>"&amp;&amp;", "||", "!", "==" and "!=".</summary>
	Signs,
}

public enum FormulaTokenKind
{
	Name, Number, And, Or, Not, True, False, Sign, Open, Close, Dot, Unknown,
}

public readonly record struct FormulaToken(FormulaTokenKind Kind, int From, int To, CompareSign Sign = default);

/// <summary>A place where a formula names something.</summary>
/// <param name="IsBox">It is written in brackets, so it is one thing.</param>
public sealed record FormulaName(int From, int To, bool IsBox, FormulaTerm Term)
{
	/// <summary>What is true or false here: the thing itself, or the comparison that begins with it. Null behind a sign.</summary>
	public ButtonSourceDto? Part { get; init; }

	/// <summary>Where that ends.</summary>
	public int PartTo { get; init; }

	/// <summary>What it is compared with, if it is behind the sign.</summary>
	public FormulaTerm? Beside { get; init; }
}

/// <summary>Why a formula means nothing.</summary>
/// <param name="From">Where the mistake is.</param>
/// <param name="IsMissing">Nothing is there yet, as while somebody still writes.</param>
public sealed record FormulaProblem(int From, int To, string Text, bool IsMissing)
{
	/// <summary>What was probably meant, or all that it could be.</summary>
	public ImmutableArray<FormulaTerm> Fixes { get; init; } = [];
}

/// <summary>What can stand at a place of a formula.</summary>
public enum FormulaPlace
{
	/// <summary>Something that is true or false, or an axis to compare.</summary>
	Value,

	/// <summary>An axis or a number, behind a sign.</summary>
	Beside,

	/// <summary>A sign, behind an axis.</summary>
	Sign,

	/// <summary>"and" or "or".</summary>
	Join,

	/// <summary>Behind a number that nothing is compared with.</summary>
	Nothing,
}

/// <param name="From">The text from here is replaced.</param>
/// <param name="Typed">What of it is typed already.</param>
/// <param name="Axis">The one before the sign.</param>
public sealed record FormulaCaret(FormulaPlace Place, int From, int To, string Typed, FormulaTerm? Axis);

/// <summary>A formula that was read.</summary>
public sealed class Formula
{
	private sealed class Mistake(FormulaProblem problem) : Exception
	{
		public FormulaProblem Problem { get; } = problem;
	}

	private readonly FormulaScope _Scope;
	private readonly List<FormulaName> _Names = [];
	private int _At;

	public string Text { get; }

	/// <summary>Null with a mistake.</summary>
	public ButtonSourceDto? Tree { get; }

	public FormulaProblem? Problem { get; }

	/// <summary>In the order of the text, as far as it was understood.</summary>
	public IReadOnlyList<FormulaName> Names => _Names;

	public ImmutableArray<FormulaToken> Tokens { get; }

	private Formula(string text, FormulaScope scope)
	{
		(Text, _Scope, Tokens) = (text, scope, Read(text));
		try
		{
			var tree = Any();
			if (Here is { } left)
			{
				throw Wrong(left, left.Kind == FormulaTokenKind.Close ? "This bracket was never opened." : $"Before “{Say(left)}”, “and” or “or” is missing.");
			}

			Tree = tree;
		}
		catch (Mistake mistake)
		{
			Problem = mistake.Problem;
			// What comes after the mistake is still known, so its boxes stay what they are while somebody writes before them.
			var read = _Names.Count > 0 ? _Names[^1].To : 0;
			foreach (var token in Tokens.Where(token => token.From >= read && token.Kind == FormulaTokenKind.Name && Text[token.From] == '['))
			{
				if (scope.Find(Text[(token.From + 1)..(token.To - 1)]) is [{ Refusal: null } term])
				{
					_Names.Add(new(token.From, token.To, true, term) { Part = term.Source as ButtonSourceDto, PartTo = token.To });
				}
			}
		}
	}

	public static Formula Parse(string text, FormulaScope scope) => new(text, scope);

	/// <summary>Whether a text says more than one name does: it has a word such as "and", a comparison, or a name in brackets.</summary>
	public static bool IsWritten(string text) =>
		text.Contains('[') || Read(text).Any(static token => token.Kind is FormulaTokenKind.And or FormulaTokenKind.Or or FormulaTokenKind.Not or FormulaTokenKind.Sign);

	// ---- The words -------------------------------------------------------------------------------

	private static ImmutableArray<FormulaToken> Read(string text)
	{
		var found = ImmutableArray.CreateBuilder<FormulaToken>();
		for (var at = 0; at < text.Length;)
		{
			var from = at;
			var letter = text[at++];
			if (char.IsWhiteSpace(letter))
			{
				continue;
			}

			var next = at < text.Length ? text[at] : '\0';
			if (letter == '[')
			{
				var end = text.AsSpan(at).IndexOfAny("]\n[");
				var isWhole = end >= 0 && text[at + end] == ']';
				at = isWhole ? at + end + 1 : end >= 0 ? at + end : text.Length;
				found.Add(new(isWhole ? FormulaTokenKind.Name : FormulaTokenKind.Unknown, from, at));
			}
			else if (char.IsLetter(letter) || letter == '_')
			{
				while (at < text.Length && (char.IsLetterOrDigit(text[at]) || text[at] == '_'))
				{
					at++;
				}

				found.Add(new(text[from..at].ToLowerInvariant() switch
				{
					"and" => FormulaTokenKind.And, "or" => FormulaTokenKind.Or, "not" => FormulaTokenKind.Not, "true" => FormulaTokenKind.True, "false" => FormulaTokenKind.False, _ => FormulaTokenKind.Name,
				}, from, at));
			}
			else if (char.IsAsciiDigit(letter) || letter is '.' or '-' or '−' && IsNumberAt(text, at))
			{
				while (at < text.Length && (char.IsAsciiDigit(text[at]) || text[at] == '.' && at + 1 < text.Length && char.IsAsciiDigit(text[at + 1])))
				{
					at++;
				}

				at += at < text.Length && text[at] == '%' ? 1 : 0;
				found.Add(new(FormulaTokenKind.Number, from, at));
			}
			else
			{
				var (kind, sign, length) = (letter, next) switch
				{
					('&', '&') => (FormulaTokenKind.And, default(CompareSign), 2), ('|', '|') => (FormulaTokenKind.Or, default, 2),
					('<', '=') => (FormulaTokenKind.Sign, CompareSign.LessOrEqual, 2), ('>', '=') => (FormulaTokenKind.Sign, CompareSign.GreaterOrEqual, 2),
					('<', '>') or ('!', '=') => (FormulaTokenKind.Sign, CompareSign.NotEqual, 2), ('=', '=') => (FormulaTokenKind.Sign, CompareSign.Equal, 2),
					('<', _) => (FormulaTokenKind.Sign, CompareSign.Less, 1), ('>', _) => (FormulaTokenKind.Sign, CompareSign.Greater, 1), ('=', _) => (FormulaTokenKind.Sign, CompareSign.Equal, 1),
					('≤', _) => (FormulaTokenKind.Sign, CompareSign.LessOrEqual, 1), ('≥', _) => (FormulaTokenKind.Sign, CompareSign.GreaterOrEqual, 1), ('≠', _) => (FormulaTokenKind.Sign, CompareSign.NotEqual, 1),
					('!', _) => (FormulaTokenKind.Not, default, 1), ('(', _) => (FormulaTokenKind.Open, default, 1), (')', _) => (FormulaTokenKind.Close, default, 1), ('.', _) => (FormulaTokenKind.Dot, default, 1),
					_ => (FormulaTokenKind.Unknown, default, char.IsSurrogatePair(letter, next) ? 2 : 1),
				};
				at = from + length;
				found.Add(new(kind, from, at, sign));
			}
		}

		return found.ToImmutable();
	}

	private static bool IsNumberAt(string text, int at) => at < text.Length && (char.IsAsciiDigit(text[at]) || text[at] == '.' && at + 1 < text.Length && char.IsAsciiDigit(text[at + 1]));

	private static double? Number(ReadOnlySpan<char> text)
	{
		var isPercent = text.EndsWith("%");
		return double.TryParse((isPercent ? text[..^1] : text).ToString().Replace('−', '-'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? isPercent ? number / 100.0 : number : null;
	}

	// ---- The meaning -----------------------------------------------------------------------------

	private FormulaToken? Here => _At < Tokens.Length ? Tokens[_At] : null;

	private bool Is(FormulaTokenKind kind) => Here?.Kind == kind;

	private string Say(FormulaToken token) => Text[token.From..token.To];

	private static Mistake Wrong(FormulaToken token, string text) => new(new(token.From, token.To, text, false));

	/// <summary>Something is missing behind what is there.</summary>
	private Mistake Missing(string text)
	{
		var end = Text.TrimEnd().Length;
		return new(new(Math.Max(0, end - 1), end, text, true));
	}

	private ButtonSourceDto Any() => Chain(FormulaTokenKind.Or, CombinationKind.Any, () => Chain(FormulaTokenKind.And, CombinationKind.All, Not));

	private ButtonSourceDto Chain(FormulaTokenKind sign, CombinationKind of, Func<ButtonSourceDto> next)
	{
		var parts = ImmutableArray.Create(next());
		while (Is(sign))
		{
			_At++;
			parts = parts.Add(next());
		}

		return parts is [var only] ? only : new GroupSourceDto { Of = of, Parts = parts };
	}

	private ButtonSourceDto Not()
	{
		if (!Is(FormulaTokenKind.Not))
		{
			return One();
		}

		_At++;
		// Not the opposite sign: that changes back at another place, and somebody who has written "not" finds it again.
		return Not() is var of && of is CompareSourceDto ? new GroupSourceDto { Of = CombinationKind.None, Parts = [of] } : Turn(of);
	}

	/// <summary>A group of one that is turned around is that one again.</summary>
	private static ButtonSourceDto Turn(ButtonSourceDto of) => of is GroupSourceDto { Of: CombinationKind.None, Parts: [CompareSourceDto only] } ? only : Expressions.Not(of);

	private ButtonSourceDto One()
	{
		if (Here is not { } token)
		{
			throw Missing(Tokens.IsEmpty ? "Choose what has to be true." : "Something is missing at the end.");
		}

		switch (token.Kind)
		{
			case FormulaTokenKind.Open:
				_At++;
				var inner = Any();
				if (!Is(FormulaTokenKind.Close))
				{
					throw Here is { } other ? Wrong(other, "Here “and”, “or” or a closing bracket is missing.") : Wrong(token, "This bracket is never closed.");
				}

				_At++;
				return inner;
			case FormulaTokenKind.Name:
				break;
			case FormulaTokenKind.Unknown:
				throw Wrong(token, Text[token.From] == '[' ? "Here a “]” is missing." : $"“{Say(token)}” means nothing here.");
			default:
				throw Wrong(token, $"Before “{Say(token)}”, the name of something is missing.");
		}

		var (name, at) = Operand();
		var term = name.Term;
		if (Here is not { Kind: FormulaTokenKind.Sign } sign)
		{
			return term.Range is { } range
				? throw new Mistake(new(name.From, name.To, $"{term.Label} is an axis. Compare it, such as “> {Write((range.Low + 3.0 * range.High) / 4.0)}”.", false))
				: Done(at, name, (ButtonSourceDto)term.Source, name.To);
		}

		_At++;
		var value = Here;
		if (!term.IsAxis)
		{
			if (sign.Sign is CompareSign.Equal or CompareSign.NotEqual && value is { Kind: FormulaTokenKind.True or FormulaTokenKind.False } wanted)
			{
				_At++;
				var of = Done(at, name, (ButtonSourceDto)term.Source, name.To);
				return sign.Sign == CompareSign.Equal == (wanted.Kind == FormulaTokenKind.True) ? of : Turn(of);
			}

			throw new Mistake(new(sign.From, value?.To ?? sign.To, $"{term.Label} is only true or false, so it can’t be compared.", false));
		}

		if (sign.Sign is CompareSign.Equal or CompareSign.NotEqual)
		{
			throw Wrong(sign, "An axis is hardly ever exactly at one place. Use < or >.");
		}

		switch (value)
		{
			case { Kind: FormulaTokenKind.Name }:
				var (second, atSecond) = Operand();
				var other = second.Term;
				_Names[atSecond] = second with { Beside = term };
				return !other.IsAxis ? throw new Mistake(new(second.From, second.To, $"{other.Label} is only true or false, so it can’t be compared with {term.Label}.", false))
					: other.Source.Equals(term.Source) ? throw new Mistake(new(second.From, second.To, $"This compares {term.Label} with itself.", false))
					: Done(at, name, new CompareSourceDto { Value = (AxisSourceDto)term.Source, Sign = sign.Sign, Other = (AxisSourceDto)other.Source }, second.To);
			case { Kind: FormulaTokenKind.Number } written:
				if (Number(Text.AsSpan(written.From, written.To - written.From)) is not { } number)
				{
					throw Wrong(written, $"“{Say(written)}” is no number.");
				}

				if (term.Range is var (low, high) && (number < low || number > high))
				{
					throw Wrong(written, $"{term.Label} goes from {Write(low)} to {Write(high)}.");
				}

				_At++;
				return Done(at, name, new CompareSourceDto { Value = (AxisSourceDto)term.Source, Sign = sign.Sign, Number = number }, written.To);
			case { } wrong:
				throw Wrong(wrong, $"After “{Say(sign)}”, a number or an axis is missing.");
			default:
				throw Missing($"After “{Say(sign)}”, a number or an axis is missing.");
		}

		ButtonSourceDto Done(int at, FormulaName name, ButtonSourceDto part, int to)
		{
			_Names[at] = name with { Part = part, PartTo = to };
			return part;
		}
	}

	private (FormulaName Name, int At) Operand()
	{
		var first = Tokens[_At++];
		var to = first.To;
		while (Is(FormulaTokenKind.Dot))
		{
			var dot = Tokens[_At++];
			if (Here is not { Kind: FormulaTokenKind.Name or FormulaTokenKind.Number or FormulaTokenKind.And or FormulaTokenKind.Or or FormulaTokenKind.Not or FormulaTokenKind.True or FormulaTokenKind.False } next)
			{
				throw Wrong(dot, "After the dot, a name is missing.");
			}

			to = next.To;
			_At++;
		}

		var isBox = Text[first.From] == '[' && to == first.To;
		var called = isBox ? Text[(first.From + 1)..(to - 1)].Replace('\u00a0', ' ') : Text[first.From..to].Replace("[", "").Replace("]", "");
		var found = _Scope.Find(called);
		if (found.Length != 1)
		{
			throw new Mistake(new(first.From, to, found.IsEmpty ? $"There is no “{called}”." : $"“{called}” is there {(found.Length == 2 ? "twice" : "several times")}. Choose one.", false)
			{
				Fixes = !found.IsEmpty ? found : _Scope.Near(called) is { } near ? [near] : [],
			});
		}

		if (found[0].Refusal is { } refusal)
		{
			throw new Mistake(new(first.From, to, refusal, false));
		}

		var name = new FormulaName(first.From, to, isBox, found[0]);
		_Names.Add(name);
		return (name, _Names.Count - 1);
	}

	// ---- Writing ---------------------------------------------------------------------------------

	public static string Write(ButtonSourceDto tree, FormulaScope scope, FormulaStyle style)
	{
		var (and, or, not) = style == FormulaStyle.Signs ? (" && ", " || ", "!") : (" and ", " or ", "not ");
		return Canonical(tree) is { } known ? Part(known, isInside: false) : string.Empty;

		string Part(ButtonSourceDto part, bool isInside)
		{
			switch (part)
			{
				case GroupSourceDto group:
					var isTurned = group.Of is CombinationKind.None or CombinationKind.NotAll;
					var text = string.Join(group.Of is CombinationKind.All or CombinationKind.NotAll ? and : or, group.Parts.Select(inner => Part(inner, group.Parts.Length > 1)));
					return isTurned ? $"{not}({text})" : isInside ? $"({text})" : text;
				case NotSourceDto inner:
					return $"{not}{Part(inner.Source, isInside: true)}";
				case CompareSourceDto compare:
					return $"{Name(compare.Value)} {Sign(compare.Sign, style)} {(compare.Other is { } other ? Name(other) : Write(compare.Number ?? 0.0))}";
				default:
					return Name(part);
			}
		}

		string Name(object source) => scope.Of(source)?.Written ?? "[?]";
	}

	/// <summary>With a point, and not shortened: the same number comes out when it is read again.</summary>
	public static string Write(double number) => number.ToString("0.#################", CultureInfo.InvariantCulture);

	public static string Sign(CompareSign sign, FormulaStyle style) => sign switch
	{
		CompareSign.Less => "<", CompareSign.LessOrEqual => "<=", CompareSign.Greater => ">", CompareSign.GreaterOrEqual => ">=",
		CompareSign.Equal => style == FormulaStyle.Signs ? "==" : "=", _ => style == FormulaStyle.Signs ? "!=" : "<>",
	};

	/// <summary>
	/// The expression as its formula has it: without groups of one or none, which mean nothing of their own. Null if nothing is left.
	/// </summary>
	public static ButtonSourceDto? Canonical(ButtonSourceDto tree)
	{
		switch (tree)
		{
			case NotSourceDto not:
				return Canonical(not.Source) is { } inner ? Turned(inner) : null;
			case GroupSourceDto group:
				ImmutableArray<ButtonSourceDto> parts = [..group.Parts.OrEmpty().Select(Canonical).OfType<ButtonSourceDto>()];
				return parts switch
				{
					[] => null,
					[var only] => group.Of is CombinationKind.None or CombinationKind.NotAll ? Turned(only) : only,
					_ => group with { Parts = parts },
				};
			default:
				return tree;
		}

		static ButtonSourceDto Turned(ButtonSourceDto of) => of is CompareSourceDto ? new GroupSourceDto { Of = CombinationKind.None, Parts = [of] } : Turn(of);
	}

	// ---- What fits -------------------------------------------------------------------------------

	/// <summary>What can stand where the caret is.</summary>
	public FormulaCaret At(int caret)
	{
		// The word that is being written, also one in a box that isn't closed yet.
		var from = caret;
		while (from > 0 && (char.IsLetterOrDigit(Text[from - 1]) || Text[from - 1] is '_' or '.'))
		{
			from--;
		}

		if (Text.AsSpan(0, caret).LastIndexOf('[') is >= 0 and var open && !Text.AsSpan(open, caret - open).ContainsAny("]\n"))
		{
			from = open;
		}
		else if (from < caret && !char.IsLetter(Text[from]) && Text[from] != '_')
		{
			// A number.
			from = caret;
		}

		var typed = Text[from..caret].TrimStart('[');
		var before = from == Text.Length && Problem is null ? this : Parse(Text[..from], _Scope);
		var left = before._Names.Count > 0 ? before._Names[^1] : null;
		return before.Tokens.IsEmpty ? At(FormulaPlace.Value) : before.Tokens[^1].Kind switch
		{
			FormulaTokenKind.Name when left is { Term.IsAxis: true, Beside: null } && left.To == before.Tokens[^1].To => At(FormulaPlace.Sign, left.Term),
			FormulaTokenKind.Name or FormulaTokenKind.Close or FormulaTokenKind.True or FormulaTokenKind.False => At(FormulaPlace.Join),
			FormulaTokenKind.Number when before.Tokens is [.., { Kind: FormulaTokenKind.Sign }, _] => At(FormulaPlace.Join),
			FormulaTokenKind.Number => At(FormulaPlace.Nothing),
			FormulaTokenKind.Sign => At(FormulaPlace.Beside, left?.Term),
			_ => At(FormulaPlace.Value),
		};

		FormulaCaret At(FormulaPlace place, FormulaTerm? axis = null) => new(place, from, caret, typed, axis);
	}
}
