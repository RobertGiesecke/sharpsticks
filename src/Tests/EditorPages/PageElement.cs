using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace SharpSticks.Tests.EditorPages;

/// <summary>
/// Which element it is: the same object for the same element after the page has changed, as long as Blazor would keep the element.
/// </summary>
internal sealed class ElementPath
{
	private Dictionary<(int Sequence, int Time, object? Key), ElementPath>? _Below;

	/// <param name="sequence">The place in the source.</param>
	/// <param name="time">Without a key, elements of one place are told apart by their order, as Blazor does it.</param>
	/// <param name="key">See @key.</param>
	public ElementPath Below(int sequence, int time, object? key = null)
	{
		_Below ??= [];
		if (!_Below.TryGetValue((sequence, time, key), out var path))
		{
			_Below[(sequence, time, key)] = path = new();
		}

		return path;
	}
}

/// <summary>An element of a rendered page, as it was at one moment. After a change, ask the page for it again.</summary>
/// <remarks>A page has thousands of them and is read after every change, so they are made of as little as possible.</remarks>
internal sealed partial class PageElement(string tag, PageElement? parent, ElementPath path, int componentId)
{
	private readonly List<object> _Content = [];
	private List<KeyValuePair<string, string>>? _Attributes;
	private List<KeyValuePair<string, ulong>>? _Handlers;
	private List<string>? _Stops;

	public string Tag { get; } = tag;
	public PageElement? Parent { get; } = parent;

	public ElementPath Path { get; } = path;
	public int ComponentId { get; } = componentId;

	public void Set(string attribute, string value)
	{
		// A new list, because that of finished HTML is used again.
		_Attributes = [..(_Attributes ?? []).Where(known => known.Key != attribute), new(attribute, value)];
	}

	/// <summary>Adds one that isn't there yet.</summary>
	public void Add(string attribute, string value) => (_Attributes ??= []).Add(new(attribute, value));

	public bool Has(string attribute) => this[attribute] is not null;

	/// <param name="name">Such as "onclick".</param>
	/// <param name="id">Blazor's number for the handler.</param>
	public void Handle(string name, ulong id) => (_Handlers ??= []).Add(new(name, id));

	/// <returns>Zero if it has none.</returns>
	public ulong HandlerOf(string name)
	{
		foreach (var handler in _Handlers ?? [])
		{
			if (handler.Key == name)
			{
				return handler.Value;
			}
		}

		return 0;
	}

	/// <summary>The event goes no further than this element.</summary>
	public void Stop(string name) => (_Stops ??= []).Add(name);

	public bool Stops(string name) => _Stops?.Contains(name) == true;

	/// <summary>The id of its <see cref="Microsoft.AspNetCore.Components.ElementReference"/>.</summary>
	public string? ReferenceId { get; set; }

	public string? Id => this["id"];
	public string? this[string attribute]
	{
		get
		{
			if (_Attributes is not null)
			{
				foreach (var known in _Attributes)
				{
					if (known.Key == attribute)
					{
						return known.Value;
					}
				}
			}

			return null;
		}
	}

	public bool IsDisabled => Has("disabled");
	public bool IsChecked => Has("checked");

	public bool HasClass(string name)
	{
		if (this["class"] is not { } classes)
		{
			return false;
		}

		foreach (var part in classes.AsSpan().Split(' '))
		{
			if (classes.AsSpan(part).SequenceEqual(name))
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>What an input, or a select, shows.</summary>
	public string Value => this["value"]
		?? (Tag == "select" ? All("option").FirstOrDefault()?.Value ?? string.Empty : Tag == "option" ? Text : string.Empty);

	public IEnumerable<PageElement> Children => _Content.OfType<PageElement>();

	/// <summary>All elements in it, in the order of the page.</summary>
	public IReadOnlyList<PageElement> Descendants
	{
		get
		{
			if (_Descendants is null)
			{
				_Descendants = [];
				Collect(this, _Descendants);
			}

			return _Descendants;

			static void Collect(PageElement element, List<PageElement> all)
			{
				foreach (var part in element._Content)
				{
					if (part is PageElement child)
					{
						all.Add(child);
						Collect(child, all);
					}
				}
			}
		}
	}

	// Only asked for when the page has been read, which makes all of its elements anew.
	private List<PageElement>? _Descendants;

	public void Add(PageElement child) => _Content.Add(child);
	public void Add(string text) => _Content.Add(text);

	/// <summary>As textContent.</summary>
	public string RawText
	{
		get
		{
			var text = new StringBuilder();
			Append(this, text);
			return text.ToString();

			static void Append(PageElement element, StringBuilder text)
			{
				foreach (var part in element._Content)
				{
					if (part is PageElement child)
					{
						Append(child, text);
					}
					else
					{
						text.Append((string)part);
					}
				}
			}
		}
	}

	/// <summary>The texts of the parts of the element, with " | " between them. For what is laid out in lines or columns.</summary>
	public string Parts
	{
		get
		{
			var parts = new List<string>();
			Collect(this, parts);
			return string.Join(" | ", parts);

			static void Collect(PageElement element, List<string> parts)
			{
				var text = string.Empty;
				foreach (var part in element._Content)
				{
					if (part is PageElement cut && cut.HasClass("cut"))
					{
						// One name, in the parts that it is cut into where it doesn't fit.
						text += cut.RawText;
					}
					else if (part is PageElement child)
					{
						Add(ref text, parts);
						Collect(child, parts);
					}
					else
					{
						text += (string)part;
					}
				}

				Add(ref text, parts);
			}

			static void Add(ref string text, List<string> parts)
			{
				if (Spaces().Replace(text, " ").Trim() is { Length: > 0 } words)
				{
					parts.Add(words);
				}

				text = string.Empty;
			}
		}
	}

	/// <summary>The text with single spaces.</summary>
	public string Text => Spaces().Replace(RawText, " ").Trim();

	public IEnumerable<PageElement> All(string selector) => Selector.Parse(selector) is var parsed ? Descendants.Where(element => parsed.Fits(element)) : [];
	public PageElement? Find(string selector) => All(selector).FirstOrDefault();
	public PageElement One(string selector) => Find(selector) ?? throw new InvalidOperationException($"There is no element “{selector}”.");
	public bool Matches(string selector) => Selector.Parse(selector).Fits(this);

	public PageElement? Closest(string selector)
	{
		var parsed = Selector.Parse(selector);
		for (var element = this; element is not null; element = element.Parent)
		{
			if (parsed.Fits(element))
			{
				return element;
			}
		}

		return null;
	}

	/// <summary>Whether the page has the focus here, for selectors.</summary>
	public bool IsFocused { get; set; }

	/// <summary>Adds the parts of the page that Razor has written as finished HTML.</summary>
	public void AddMarkup(string html)
	{
		var at = this;
		var number = 0;
		foreach (var part in _Markup.GetOrAdd(html, static html => [..Parse(html)]))
		{
			if (part.Text is { } text)
			{
				at.Add(text);
			}
			else if (part.Tag is not { } tag)
			{
				at = at.Parent!;
			}
			else
			{
				// No other child of this element has a place below zero in the source.
				var child = new PageElement(tag, at, at.Path.Below(-1, number++), ComponentId) { _Attributes = part.Attributes };
				at.Add(child);
				if (part.IsOpen)
				{
					at = child;
				}
			}
		}
	}

	// The same few texts come again each time the page is read. See Set for the attributes.
	private static readonly ConcurrentDictionary<string, MarkupStep[]> _Markup = new(StringComparer.Ordinal);

	/// <summary>A text, the start of an element, or without either the end of one.</summary>
	private sealed record MarkupStep(string? Text, string? Tag = null, List<KeyValuePair<string, string>>? Attributes = null, bool IsOpen = false);

	private static IEnumerable<MarkupStep> Parse(string html)
	{
		foreach (Match part in MarkupPart().Matches(html))
		{
			if (part.Groups["text"].Success)
			{
				yield return new(WebUtility.HtmlDecode(part.Value));
			}
			else if (part.Groups["end"].Success)
			{
				yield return new(null);
			}
			else if (part.Groups["tag"] is { Success: true, Value: var tag })
			{
				yield return new(null, tag,
					[..MarkupAttribute().Matches(part.Groups["attributes"].Value).Select(static attribute => KeyValuePair.Create(attribute.Groups["name"].Value, WebUtility.HtmlDecode(attribute.Groups["value"].Value)))],
					!part.Groups["closed"].Success && tag is not ("input" or "br" or "hr" or "img"));
			}
		}
	}

	public override string ToString() => $"<{Tag}{string.Concat((_Attributes ?? []).Select(static attribute => $" {attribute.Key}=\"{attribute.Value}\""))}>{Text}";

	[GeneratedRegex("""<!--.*?-->|</(?<end>[\w-]+)>|<(?<tag>[\w-]+)(?<attributes>(?:\s+[\w:-]+(?:="[^"]*")?)*)\s*(?<closed>/)?>|(?<text>[^<]+)""", RegexOptions.Singleline)]
	private static partial Regex MarkupPart();

	[GeneratedRegex("""(?<name>[\w:-]+)(?:="(?<value>[^"]*)")?""")]
	private static partial Regex MarkupAttribute();

	[GeneratedRegex(@"\s+")]
	private static partial Regex Spaces();
}
