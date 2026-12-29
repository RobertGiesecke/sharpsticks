using SharpSticks.App;

namespace SharpSticks.Tests;

public sealed class ContentPolicyTests
{
	[Fact]
	public void Scripts_InThePage_AreAllowedByTheirHash()
	{
		var policy = ContentPolicy.For("<head><script type=\"importmap\">\r\nalert(1)\r\n</script></head><script src=\"a.js\"></script>", "localhost:1234");

		// The hash of "\nalert(1)\n", as a browser reads it.
		var expected = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData("\nalert(1)\n"u8));
		Assert.Contains($"script-src 'self' 'wasm-unsafe-eval' 'sha256-{expected}';", policy, StringComparison.Ordinal);
		Assert.Contains("connect-src 'self' ws://localhost:1234;", policy, StringComparison.Ordinal);
		Assert.Contains("manifest-src 'self';", policy, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("")]
	[InlineData("<script src=\"a.js\"></script>")]
	[InlineData("<script>never ends")]
	public void Page_WithoutScripts_AllowsOnlyFiles(string html) =>
		Assert.Contains("script-src 'self' 'wasm-unsafe-eval';", ContentPolicy.For(html, "localhost:1"), StringComparison.Ordinal);
}
