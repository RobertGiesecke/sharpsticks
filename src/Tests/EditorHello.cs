using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>What a page says first, with the key "secret".</summary>
internal static class EditorHello
{
	public static readonly string Text = $$"""{ "type": "hello", "id": 1, "protocol": {{EditorSession.ProtocolVersion}}, "token": "secret" }""";
}
