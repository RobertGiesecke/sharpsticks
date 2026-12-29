using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SharpSticks.Generators.CustomTypes;

/// <summary>The doc comment of a declaration as plain text: the summary, then the remarks.</summary>
/// <remarks>
/// Reads the source and not <see cref="ISymbol.GetDocumentationCommentXml"/>: that is empty as long as the
/// project doesn't generate a documentation file, because the compiler takes <c>///</c> for an ordinary
/// comment then. The text is the same in both cases.
/// </remarks>
internal static class DocComment
{
	/// <summary>Between paragraphs. Not a line break, because those in the source mean nothing.</summary>
	private const char Break = '\u2029';

	/// <summary>
	/// The symbol's own text, or with <c>inheritdoc</c> that of what it names, or else of what it overrides, implements or
	/// derives from.
	/// </summary>
	/// <returns>Null if there is none, if it isn't valid XML, or if the source is in another assembly.</returns>
	public static string? Of(ISymbol symbol, Compilation compilation, CancellationToken cancellation)
	{
		// The code can be wrong, so a type could derive from itself.
		var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
		return Find(symbol);

		string? Find(ISymbol from)
		{
			if (!seen.Add(from.OriginalDefinition))
			{
				return null;
			}

			var declarations = DeclarationsOf(from, compilation, cancellation);
			return declarations.Select(static declaration => ToPlainText(declaration.Comment)).FirstOrDefault(static text => text is not null)
			       ?? declarations.Where(static declaration => declaration.Comment.Contains("<inheritdoc"))
				       .SelectMany(declaration => ReferenceIn(declaration.Comment) is { } name ? Named(name, declaration.Node, compilation) : Bases(from))
				       .Select(Find).FirstOrDefault(static text => text is not null);
		}
	}

	/// <summary>The <c>cref</c> of the <c>inheritdoc</c>. Null without one, or if the comment isn't valid XML.</summary>
	private static string? ReferenceIn(string xml)
	{
		try
		{
			return XElement.Parse($"<doc>{xml}</doc>").Element("inheritdoc")?.Attribute("cref")?.Value;
		}
		catch (XmlException)
		{
			return null;
		}
	}

	/// <summary>What a <c>cref</c> means where it is written: a type, or a property of one.</summary>
	private static IEnumerable<ISymbol> Named(string name, SyntaxNode from, Compilation compilation)
	{
		// The prefix is what the compiler writes itself, such as "T:".
		var text = (name.Length > 2 && name[1] == ':' ? name.Substring(2) : name).Replace('{', '<').Replace('}', '>');
		var expression = SyntaxFactory.ParseExpression(text);
		if (expression.ContainsDiagnostics)
		{
			return [];
		}

		var model = compilation.GetSemanticModel(from.SyntaxTree);
		return new[] { SpeculativeBindingOption.BindAsTypeOrNamespace, SpeculativeBindingOption.BindAsExpression }
			.Select(option => model.GetSpeculativeSymbolInfo(from.SpanStart, expression, option))
			// A property isn't static, so naming it like this is wrong for the compiler, but it knows which one is meant.
			.SelectMany(static found => found.Symbol is { } symbol ? [symbol] : found.CandidateSymbols.AsEnumerable())
			.Where(static symbol => symbol is INamedTypeSymbol or IPropertySymbol);
	}

	/// <summary>Where a comment can come from, in the order of the compiler: what it overrides, then the interfaces.</summary>
	private static IEnumerable<ISymbol> Bases(ISymbol symbol) => symbol switch
	{
		INamedTypeSymbol type => (type.BaseType is { } parent ? new ISymbol[] { parent } : []).Concat(type.Interfaces),
		IPropertySymbol property => (property.OverriddenProperty is { } parent ? new ISymbol[] { parent } : [])
			.Concat(property.ContainingType.AllInterfaces.SelectMany(static type => type.GetMembers().OfType<IPropertySymbol>())
				.Where(member => SymbolEqualityComparer.Default.Equals(property.ContainingType.FindImplementationForInterfaceMember(member), property))),
		_ => [],
	};

	private static (SyntaxNode Node, string Comment)[] DeclarationsOf(ISymbol symbol, Compilation compilation, CancellationToken cancellation) =>
	[
		..symbol.DeclaringSyntaxReferences
			// The code of a referenced project is only there in an IDE, and the build has to give the same.
			.Where(reference => compilation.ContainsSyntaxTree(reference.SyntaxTree))
			.Select(reference => reference.GetSyntax(cancellation))
			.Where(static node => node is BaseTypeDeclarationSyntax or BasePropertyDeclarationSyntax)
			.Select(static node => (node, XmlOf(node))),
	];

	private static string XmlOf(SyntaxNode declaration)
	{
		var xml = new StringBuilder();
		foreach (var trivia in declaration.GetLeadingTrivia())
		{
			var isDelimited = trivia.IsKind(SyntaxKind.MultiLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia);
			if (!isDelimited && !trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) && !trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia))
			{
				continue;
			}

			var text = trivia.ToFullString().Trim();
			if (!isDelimited)
			{
				// One line each without documentation, all of them together with it.
				foreach (var line in Lines(text).Where(static line => line.StartsWith("///", StringComparison.Ordinal)
				                                                      && !line.StartsWith("////", StringComparison.Ordinal)))
				{
					xml.Append(line, 3, line.Length - 3).Append('\n');
				}
			}
			else if (text.StartsWith("/**", StringComparison.Ordinal) && text.Length > 5 && text[3] != '*')
			{
				foreach (var line in Lines(text.Substring(3, text.Length - 5)))
				{
					xml.Append(line.StartsWith("*", StringComparison.Ordinal) ? line.Substring(1) : line).Append('\n');
				}
			}
		}

		return xml.ToString();
	}

	private static IEnumerable<string> Lines(string text) => text.Split('\n').Select(static line => line.Trim());

	internal static string? ToPlainText(string xml)
	{
		if (string.IsNullOrWhiteSpace(xml))
		{
			return null;
		}

		XElement root;
		try
		{
			root = XElement.Parse($"<doc>{xml}</doc>", LoadOptions.PreserveWhitespace);
		}
		catch (XmlException)
		{
			// The compiler warns about it if the project wants documentation.
			return null;
		}

		var text = new StringBuilder();
		foreach (var part in root.Elements("summary").Concat(root.Elements("remarks")))
		{
			AppendContent(text, part);
			text.Append(Break);
		}

		var paragraphs = text.ToString().Split(Break)
			.Select(static paragraph => string.Join(" ", paragraph.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
			.Where(static paragraph => paragraph.Length > 0);
		return string.Join("\n\n", paragraphs) is { Length: > 0 } result ? result : null;
	}

	private static void AppendContent(StringBuilder text, XElement element)
	{
		foreach (var node in element.Nodes())
		{
			switch (node)
			{
				case XText part:
					text.Append(part.Value);
					break;
				case XElement inner:
					Append(text, inner);
					break;
			}
		}
	}

	private static void Append(StringBuilder text, XElement element)
	{
		switch (element.Name.LocalName)
		{
			case "see" or "seealso" or "paramref" or "typeparamref" when string.IsNullOrWhiteSpace(element.Value):
				text.Append(element.Attribute("cref") is { } reference
					? NameOf(reference.Value)
					: (element.Attribute("name") ?? element.Attribute("langword") ?? element.Attribute("href"))?.Value);
				break;
			case "para" or "code" or "list":
				text.Append(Break);
				AppendContent(text, element);
				text.Append(Break);
				break;
			case "br":
				text.Append(Break);
				break;
			case "item":
				text.Append(Break).Append("- ");
				AppendContent(text, element);
				break;
			default:
				AppendContent(text, element);
				break;
		}
	}

	/// <summary><c>Some.Type{T}.Member(int)</c> becomes <c>Member</c>.</summary>
	private static string NameOf(string reference)
	{
		var end = reference.IndexOf('(');
		var name = new StringBuilder();
		var depth = 0;
		foreach (var c in end < 0 ? reference : reference.Substring(0, end))
		{
			switch (c)
			{
				case '{' or '<':
					depth++;
					break;
				case '}' or '>':
					depth--;
					break;
				case '.' or ':' when depth == 0:
					name.Clear();
					break;
				default:
					if (depth == 0)
					{
						name.Append(c);
					}

					break;
			}
		}

		return name.ToString().Trim();
	}
}
