using System.Text;
using System.Text.RegularExpressions;

namespace SharpSticks.Profiles;

/// <summary>A package that a script asks for.</summary>
/// <param name="Version">As the script says it, without the brackets of an exact one. Null if it says none.</param>
public sealed record ScriptPackage(string Id, string? Version);

/// <summary>
/// The types that a script declares itself, for a project of their own. In C#, they all come after the statements that
/// run, so this only has to find where the first one begins. Nothing of it runs or is compiled here.
/// </summary>
public sealed partial record ScriptClasses
{
	/// <summary>The whole path of the script.</summary>
	public required string Path { get; init; }

	/// <summary>What profiles call its types: the names in <c>[DeriveConfig]</c>.</summary>
	public required ImmutableArray<string> Types { get; init; }

	/// <summary>The using directives of the script.</summary>
	public required ImmutableArray<string> Usings { get; init; }

	/// <summary>The packages of others that the script uses. Those of the library aren't in it.</summary>
	public required ImmutableArray<ScriptPackage> Packages { get; init; }

	public bool AllowsUnsafe { get; init; }

	/// <summary>All type declarations, as they are written.</summary>
	public required string Code { get; init; }

	public string FileName => System.IO.Path.GetFileName(Path);

	/// <returns>Null if the script has no type that a profile can store.</returns>
	public static ScriptClasses? Read(string path, string text)
	{
		text = text.TrimStart('\uFEFF').ReplaceLineEndings("\n");
		var (start, usings) = Scan(text);
		if (start is not { } begin)
		{
			return null;
		}

		var code = text[begin..].TrimEnd() + "\n";
		ImmutableArray<string> types = [..DeriveConfig().Matches(code).Where(match => !IsComment(code, match.Index)).Select(static match => match.Groups[1].Value).Distinct()];
		return types.IsEmpty ? null : new()
		{
			Path = path, Types = types, Usings = usings, Code = code,
			Packages =
			[
				..PackageLine().Matches(text[..begin]).Select(static match => new ScriptPackage(match.Groups[1].Value, match.Groups[2] is { Success: true, Value: var version } ? ScriptPackages.VersionIn(version) : null))
					.Where(static package => !package.Id.StartsWith("SharpSticks.", StringComparison.OrdinalIgnoreCase)),
			],
			AllowsUnsafe = UnsafeLine().IsMatch(text[..begin]),
		};
	}

	/// <summary>One file with everything, in the namespace of the package.</summary>
	/// <param name="header">Said at the top, a line each.</param>
	public string ToFile(string @namespace, params ReadOnlySpan<string> header)
	{
		var file = new StringBuilder();
		foreach (var line in header)
		{
			file.Append("// ").Append(line).Append('\n');
		}

		foreach (var line in Usings)
		{
			file.Append(line).Append('\n');
		}

		// One of its own can't be inside of this one.
		if (!NamespaceLine().IsMatch(Code))
		{
			file.Append("\nnamespace ").Append(@namespace).Append(";\n");
		}

		return file.Append('\n').Append(Code).ToString();
	}

	/// <summary>Only whole lines: there is no need to know more, because the names are only searched in declarations.</summary>
	private static bool IsComment(string code, int at) => code.AsSpan((code.LastIndexOf('\n', at) + 1)..at).TrimStart().StartsWith("//");

	/// <summary>Goes through the statements up to the first declaration of a type.</summary>
	private static (int? Start, ImmutableArray<string> Usings) Scan(string text)
	{
		var usings = ImmutableArray.CreateBuilder<string>();
		var at = 0;
		while (at < text.Length)
		{
			// The comments above a declaration belong to it, but not one behind the last statement.
			var statement = at;
			var first = SkipSpace(text, at);
			if (first >= text.Length)
			{
				break;
			}

			if (IsDeclaration(text, first))
			{
				var line = text.IndexOf('\n', statement, first - statement);
				var begin = statement == 0 ? 0 : line < 0 ? first : line + 1;

				// An #endif belongs to what is before it, and the lines for packages to the script.
				if (ScriptDirective().Matches(text[begin..first]) is [.., var last])
				{
					begin = Math.Min(begin + last.Index + last.Length + 1, first);
				}

				return (begin, usings.ToImmutable());
			}

			at = SkipStatement(text, first);
			var words = text[first..at];
			if (UsingDirective().IsMatch(words))
			{
				usings.Add(words);
			}
		}

		return (null, usings.ToImmutable());
	}

	/// <summary>Attributes and modifiers, and then a word that only a type begins with.</summary>
	private static bool IsDeclaration(string text, int at)
	{
		while (at < text.Length)
		{
			if (text[at] == '[')
			{
				at = SkipSpace(text, SkipGroup(text, at));
				continue;
			}

			var end = at;
			while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
			{
				end++;
			}

			switch (text[at..end])
			{
				case "class" or "struct" or "interface" or "enum" or "namespace" or "delegate" or "record":
					var next = SkipSpace(text, end);

					// "record = …" and "delegate { … }" are statements.
					return next > end && next < text.Length && (char.IsLetter(text[next]) || text[next] is '_' or '@');
				case "public" or "internal" or "private" or "protected" or "file" or "sealed" or "static" or "abstract" or "partial" or "readonly" or "ref" or "unsafe" or "new":
					at = SkipSpace(text, end);
					break;
				default:
					return false;
			}
		}

		return false;
	}

	/// <returns>After the semicolon or the closing brace that ends it.</returns>
	private static int SkipStatement(string text, int at)
	{
		while (at < text.Length)
		{
			switch (text[at])
			{
				case ';':
					return at + 1;
				case '{':
					at = SkipGroup(text, at);

					// "new() { … }.Run();" and "if (…) { … } else { … }" go on. The first is one statement, and the second does no harm as two.
					var next = SkipSpace(text, at);
					if (next >= text.Length || text[next] is not (';' or '.' or ',' or ')' or ']' or '?' or '!' or '+' or '-' or '*' or '/' or '<' or '>' or '=' or '&' or '|'))
					{
						return at;
					}

					at = next;
					break;
				case '(' or '[':
					at = SkipGroup(text, at);
					break;
				default:
					at = SkipToken(text, at);
					break;
			}
		}

		return at;
	}

	/// <summary>From an opening bracket to behind the closing one.</summary>
	private static int SkipGroup(string text, int at)
	{
		var depth = 0;
		while (at < text.Length)
		{
			switch (text[at])
			{
				case '(' or '[' or '{':
					depth++;
					at++;
					break;
				case ')' or ']' or '}':
					at++;
					if (--depth == 0)
					{
						return at;
					}

					break;
				default:
					at = SkipToken(text, at);
					break;
			}
		}

		return at;
	}

	/// <summary>One character, or a whole comment or text with everything in it.</summary>
	private static int SkipToken(string text, int at) => text[at] switch
	{
		'/' when IsAt(text, at, "//") => EndOfLine(text, at),
		'/' when IsAt(text, at, "/*") => After(text, "*/", at + 2),
		'\'' => SkipCharacter(text, at),
		'"' or '$' or '@' => SkipText(text, at),
		_ => at + 1,
	};

	private static int SkipSpace(string text, int at)
	{
		while (at < text.Length)
		{
			if (char.IsWhiteSpace(text[at]))
			{
				at++;
			}
			else if (IsAt(text, at, "//") || text[at] == '#' && text.AsSpan((text.LastIndexOf('\n', at) + 1)..at).IsWhiteSpace())
			{
				at = EndOfLine(text, at);
			}
			else if (IsAt(text, at, "/*"))
			{
				at = After(text, "*/", at + 2);
			}
			else
			{
				break;
			}
		}

		return at;
	}

	private static int SkipCharacter(string text, int at)
	{
		for (at++; at < text.Length && text[at] != '\''; at++)
		{
			if (text[at] == '\\')
			{
				at++;
			}
		}

		return Math.Min(at + 1, text.Length);
	}

	/// <summary>All kinds of text: plain, with @, with $ and with three quotes or more.</summary>
	private static int SkipText(string text, int at)
	{
		var (dollars, isVerbatim) = (0, false);
		for (; at < text.Length && text[at] is '$' or '@'; at++)
		{
			dollars += text[at] == '$' ? 1 : 0;
			isVerbatim |= text[at] == '@';
		}

		if (at >= text.Length || text[at] != '"')
		{
			// "@class", a name.
			return at;
		}

		var quotes = Count(text, at, '"');
		if (quotes >= 3 && !isVerbatim)
		{
			return SkipRaw(text, at + quotes, quotes, dollars);
		}

		for (at++; at < text.Length; at++)
		{
			switch (text[at])
			{
				case '"' when isVerbatim && IsAt(text, at, "\"\""):
				case '\\' when !isVerbatim:
				case '{' when dollars > 0 && IsAt(text, at, "{{"):
					at++;
					break;
				case '"':
					return at + 1;
				case '{' when dollars > 0:
					at = SkipGroup(text, at) - 1;
					break;
			}
		}

		return text.Length;
	}

	private static int SkipRaw(string text, int at, int quotes, int dollars)
	{
		while (at < text.Length)
		{
			if (text[at] == '"')
			{
				var count = Count(text, at, '"');
				at += count;
				if (count >= quotes)
				{
					return at;
				}
			}
			else if (dollars > 0 && text[at] == '{')
			{
				// Fewer braces than dollars are text. Of more, the first ones are.
				var count = Count(text, at, '{');
				at = count < dollars ? at + count : SkipGroup(text, at + count - dollars);
			}
			else
			{
				at++;
			}
		}

		return text.Length;
	}

	private static int Count(string text, int at, char letter)
	{
		var end = at;
		while (end < text.Length && text[end] == letter)
		{
			end++;
		}

		return end - at;
	}

	private static bool IsAt(string text, int at, string part) => text.AsSpan(at).StartsWith(part, StringComparison.Ordinal);

	private static int EndOfLine(string text, int at) => text.IndexOf('\n', at) is >= 0 and var end ? end : text.Length;

	private static int After(string text, string part, int at) => at < text.Length && text.IndexOf(part, at, StringComparison.Ordinal) is >= 0 and var found ? found + part.Length : text.Length;

	[GeneratedRegex(@"\[\s*(?:[\w.]+\.)?DeriveConfig(?:Attribute)?\s*\(\s*""((?:[^""\\\n]|\\.)+)""")]
	private static partial Regex DeriveConfig();

	/// <summary>Not "using var file = …;" and "using (…)".</summary>
	[GeneratedRegex(@"^(?:global\s+)?using\s+(?:static\s+[\w.:<>,\s]+|(?:unsafe\s+)?\w+\s*=[^""]+|[\w.:]+)\s*;$")]
	private static partial Regex UsingDirective();

	[GeneratedRegex(@"^#:package[ \t]+([A-Za-z0-9_.\-]+)(?:@([^\s]+))?[ \t]*$", RegexOptions.Multiline)]
	private static partial Regex PackageLine();

	[GeneratedRegex(@"^[ \t]*#(?:endif|endregion|:|!).*$", RegexOptions.Multiline)]
	private static partial Regex ScriptDirective();

	[GeneratedRegex(@"^#:property[ \t]+AllowUnsafeBlocks[ \t]*=[ \t]*true", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
	private static partial Regex UnsafeLine();

	[GeneratedRegex(@"^\s*namespace\s", RegexOptions.Multiline)]
	private static partial Regex NamespaceLine();
}
