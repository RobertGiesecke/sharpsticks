using System.Globalization;
using System.Text;

namespace SharpSticks.Profiles;

/// <summary>
/// Puts the free text of a profile into C# code. The result gets run, and a profile can come from somebody else, so no
/// text may end the place where it stands.
/// </summary>
internal sealed class ScriptNames
{
	// Also those that are only special in some places, and the names that every script has already.
	private static readonly HashSet<string> _Keywords =
	[
		"abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class", "const", "continue", "decimal",
		"default", "delegate", "do", "double", "else", "enum", "event", "explicit", "extern", "false", "finally", "fixed", "float", "for",
		"foreach", "goto", "if", "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new", "null", "object",
		"operator", "out", "override", "params", "private", "protected", "public", "readonly", "ref", "return", "sbyte", "sealed", "short",
		"sizeof", "stackalloc", "static", "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong", "unchecked",
		"unsafe", "ushort", "using", "virtual", "void", "volatile", "while",
		"await", "extension", "field", "file", "nameof", "partial", "record", "required", "scoped", "union", "value", "var", "when", "where", "with", "yield",
	];

	private readonly HashSet<string> _Used = ["args"];

	/// <summary>A variable's name that no other one has.</summary>
	/// <param name="name">What it is made from.</param>
	/// <param name="fallback">What it is called, with a number, if no letter or digit is left.</param>
	public string Unique(string? name, string fallback)
	{
		var words = Words(name);
		var isNamed = words.Length > 0;
		var text = isNamed ? char.ToLowerInvariant(words[0]) + words[1..] : fallback;
		var unique = isNamed ? Escape(text) : text + "1";
		for (var number = 2; !_Used.Add(unique); number++)
		{
			unique = Escape(text + number.ToString(CultureInfo.InvariantCulture));
		}

		return unique;
	}

	/// <summary>The name of a type or a property.</summary>
	public static string Pascal(string? name, string fallback)
	{
		var words = Words(name);
		return words.Length == 0 ? fallback : Escape(char.ToUpperInvariant(words[0]) + words[1..]);
	}

	/// <summary>Letters and digits only. A letter after something else begins a word.</summary>
	private static string Words(string? name)
	{
		var text = new StringBuilder();
		var startsWord = false;
		foreach (var c in name ?? string.Empty)
		{
			if (!char.IsLetterOrDigit(c))
			{
				startsWord = text.Length > 0;
				continue;
			}

			text.Append(startsWord ? char.ToUpperInvariant(c) : c);
			startsWord = false;
		}

		return text.ToString();
	}

	private static string Escape(string name) => char.IsDigit(name[0]) ? "_" + name : _Keywords.Contains(name) ? "@" + name : name;

	/// <summary>A string literal.</summary>
	public static string Literal(string text)
	{
		var literal = new StringBuilder("\"");
		foreach (var c in text)
		{
			_ = c switch
			{
				'"' => literal.Append("\\\""),
				'\\' => literal.Append(@"\\"),
				_ when IsPlain(c) => literal.Append(c),
				_ => literal.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:X4}"),
			};
		}

		return literal.Append('"').ToString();
	}

	/// <summary>For the end of a line that is a comment.</summary>
	public static string Comment(string text) => string.Concat(text.Select(static c => IsPlain(c) ? c : ' ')).Trim();

	// Whatever could end a line, and what an editor doesn't show, such as a mark that turns the direction of the text around.
	private static bool IsPlain(char c) => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format
		or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned);

	public static string Number(double number) => number.ToString("R", CultureInfo.InvariantCulture);

	public static string Duration(double milliseconds) => $"TimeSpan.FromMilliseconds({Number(milliseconds)})";
}
