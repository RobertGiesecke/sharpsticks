using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests;

/// <summary>A name and how its button counts, as two parts.</summary>
public sealed class NameWayTests
{
	[Theory]
	[InlineData("Trigger, tapped", "tapped", "Trigger", ", ")]
	[InlineData("Trigger, tapped, inverted", "tapped, inverted", "Trigger", ", ")]
	[InlineData("Button 13, inverted", "inverted", "Button 13", ", ")]
	[InlineData("Main: from Trigger, pressed while not Pinky", "pressed while not Pinky", "Main: from Trigger", ", ")]
	public void ANameIsSplit_BeforeTheWay(string text, string way, string name, string between)
	{
		var split = NameWay.Of(text, way);
		Assert.NotNull(split);
		Assert.Equal((name, between, way), (split.Name, split.Between, split.Way));
	}

	[Theory]
	[InlineData("Trigger", null)]
	[InlineData("tapped", "tapped")]
	[InlineData("Trigger, tapped, Main", "tapped")]
	[InlineData("Retapped", "tapped")]
	public void EverythingElse_StaysWhole(string text, string? way) => Assert.Null(NameWay.Of(text, way));
}
