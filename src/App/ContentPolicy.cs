using System.Security.Cryptography;
using System.Text;

namespace SharpSticks.App;

/// <summary>
/// Tells the browser what the editor page may load and run: only what this app serves. A text from a profile
/// or an extension that somehow ends up as markup can then do nothing.
/// </summary>
internal static class ContentPolicy
{
	/// <summary>The value of the header Content-Security-Policy.</summary>
	/// <param name="html">The page. The scripts written in it, such as its import map, are allowed by their hash.</param>
	/// <param name="authority">Host and port. Not every browser counts a WebSocket to them as the page's own.</param>
	public static string For(string html, string authority) =>
		string.Join("; ",
			"default-src 'none'",
			$"script-src 'self' 'wasm-unsafe-eval'{string.Concat(InlineScripts(html).Select(static script => $" '{Hash(script)}'"))}",
			"style-src 'self'",
			// Blazor writes the style attributes of the page.
			"style-src-attr 'unsafe-inline'",
			"img-src 'self' data: blob:",
			"font-src 'self'",
			"manifest-src 'self'",
			$"connect-src 'self' ws://{authority}",
			"base-uri 'self'",
			"form-action 'none'",
			"frame-ancestors 'none'");

	// Browsers read every line end as a line feed, before they take the hash.
	private static string Hash(string script) =>
		$"sha256-{Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script.ReplaceLineEndings("\n"))))}";

	private static IEnumerable<string> InlineScripts(string html)
	{
		const string end = "</script>";
		for (var at = 0; (at = html.IndexOf("<script", at, StringComparison.OrdinalIgnoreCase)) >= 0;)
		{
			var start = html.IndexOf('>', at) + 1;
			var stop = start == 0 ? -1 : html.IndexOf(end, start, StringComparison.OrdinalIgnoreCase);
			if (stop < 0)
			{
				yield break;
			}

			if (stop > start)
			{
				yield return html[start..stop];
			}

			at = stop + end.Length;
		}
	}
}
