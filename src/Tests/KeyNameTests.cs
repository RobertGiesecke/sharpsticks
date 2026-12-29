using SharpSticks.InputSynthesis.Keyboard;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

public sealed class KeyNameTests
{
	[Theory]
	[InlineData(NamedKey.F9, "F9 key")]
	[InlineData(NamedKey.G, "G key")]
	[InlineData(NamedKey.D5, "5 key")]
	public void AKey_HasOneName_AsInputAsOutputAndInAMacro(NamedKey key, string expected)
	{
		var text = new RouteText(new() { FormatVersion = 1, Id = "test" });

		Assert.Equal(expected, RouteText.Label(key));
		Assert.Equal(expected, text.Source(new KeySourceDto { Key = key }).Name);
		Assert.Equal(expected, text.Target(new KeyTargetDto { Key = key }).Name);
		Assert.Equal(("Press", expected), text.Step(new PressKeyDto { Key = key }));
	}
}
