using System.Collections.Concurrent;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The CSS selectors that the editor and its tests use. Any other throws, so that no test passes by a selector that fits nothing.</summary>
internal sealed class Selector
{
	private static readonly ConcurrentDictionary<string, Selector> _Known = new(StringComparer.Ordinal);

	// The last part is that of the element itself. The combinator stands before its part: ' ' or '>'.
	private readonly List<List<(char Combinator, List<Func<PageElement, bool>> Tests)>> _Choices = [];
	private readonly string _Text;
	private int _At;

	private Selector(string text)
	{
		_Text = text;
		do
		{
			_Choices.Add(ReadChoice());
		} while (Take(','));

		if (_At < text.Length)
		{
			throw Unknown();
		}
	}

	public static Selector Parse(string text) => _Known.GetOrAdd(text, static text => new(text));

	public bool Fits(PageElement element) => _Choices.Exists(parts => Fits(element, parts, parts.Count - 1));

	private static bool Fits(PageElement element, List<(char Combinator, List<Func<PageElement, bool>> Tests)> parts, int at)
	{
		if (!parts[at].Tests.TrueForAll(test => test(element)))
		{
			return false;
		}

		if (at == 0)
		{
			return true;
		}

		for (var above = element.Parent; above is not null; above = above.Parent)
		{
			if (Fits(above, parts, at - 1))
			{
				return true;
			}

			if (parts[at].Combinator == '>')
			{
				return false;
			}
		}

		return false;
	}

	private List<(char, List<Func<PageElement, bool>>)> ReadChoice()
	{
		var parts = new List<(char, List<Func<PageElement, bool>>)>();
		var combinator = ' ';
		while (true)
		{
			while (Take(' '))
			{
			}

			if (Take('>'))
			{
				combinator = '>';
				continue;
			}

			if (_At == _Text.Length || _Text[_At] == ',')
			{
				return parts.Count > 0 ? parts : throw Unknown();
			}

			parts.Add((combinator, ReadPart()));
			combinator = ' ';
		}
	}

	private List<Func<PageElement, bool>> ReadPart()
	{
		var tests = new List<Func<PageElement, bool>>();
		while (_At < _Text.Length)
		{
			if (Take('*'))
			{
				tests.Add(static _ => true);
			}
			else if (Take('#'))
			{
				var id = Name();
				tests.Add(element => element.Id == id);
			}
			else if (Take('.'))
			{
				var name = Name();
				tests.Add(element => element.HasClass(name));
			}
			else if (Take('['))
			{
				tests.Add(ReadAttribute());
			}
			else if (Take(':'))
			{
				tests.Add(ReadState());
			}
			else if (char.IsLetter(_Text[_At]))
			{
				var tag = Name();
				tests.Add(element => element.Tag == tag);
			}
			else
			{
				break;
			}
		}

		return tests.Count > 0 ? tests : throw Unknown();
	}

	private Func<PageElement, bool> ReadAttribute()
	{
		var name = Name();
		if (Take(']'))
		{
			return element => element.Has(name);
		}

		var how = _Text[_At] is '^' or '*' or '$' ? _Text[_At++] : '=';
		if (!Take('='))
		{
			throw Unknown();
		}

		string value;
		if (_Text[_At] is '"' or '\'')
		{
			var end = _Text.IndexOf(_Text[_At], _At + 1);
			value = _Text[(_At + 1)..end];
			_At = end + 1;
		}
		else
		{
			value = Name();
		}

		return !Take(']') ? throw Unknown() : element => element[name] is { } own && how switch
		{
			'^' => own.StartsWith(value, StringComparison.Ordinal),
			'*' => own.Contains(value, StringComparison.Ordinal),
			'$' => own.EndsWith(value, StringComparison.Ordinal),
			_ => own == value,
		};
	}

	private Func<PageElement, bool> ReadState()
	{
		var name = Name();
		if (name is "not" or "is" or "has" && Take('('))
		{
			var end = _At;
			for (var depth = 1; depth > 0; end++)
			{
				depth += _Text[end] switch { '(' => 1, ')' => -1, _ => 0 };
			}

			var inner = Parse(_Text[_At..(end - 1)]);
			_At = end;
			return name switch
			{
				"not" => element => !inner.Fits(element),
				"is" => inner.Fits,
				_ => element => element.Descendants.Any(inner.Fits),
			};
		}

		return name switch
		{
			"disabled" => static element => element.IsDisabled,
			"checked" => static element => element.IsChecked,
			"focus" or "focus-visible" => static element => element.IsFocused,
			_ => throw Unknown(),
		};
	}

	private string Name()
	{
		var start = _At;
		while (_At < _Text.Length && (char.IsLetterOrDigit(_Text[_At]) || _Text[_At] is '-' or '_'))
		{
			_At++;
		}

		return _At > start ? _Text[start.._At] : throw Unknown();
	}

	private bool Take(char next)
	{
		if (_At < _Text.Length && _Text[_At] == next)
		{
			_At++;
			return true;
		}

		return false;
	}

	private NotSupportedException Unknown() => new($"The tests can't read the selector “{_Text}” at {_At}.");
}
