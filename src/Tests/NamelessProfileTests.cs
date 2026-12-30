using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Which changes of a file say nothing new to a profile that runs.</summary>
public sealed class NamelessProfileTests
{
	private static readonly string _Text = Json(
		AxisRoute(extra: """, "modifier": { "kind": "whenPressed", "buttons": [], "pressed": { "kind": "curve", "name": "Slow", "max": 0.5 } }""") + "," +
		AxisRoute("own", extra: """, "modifier": { "kind": "custom", "type": "Mine", "values": { "name": "inner" } }""") + "," +
		"""
		{ "kind": "macro", "id": "macro", "name": "Hold", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 5 }, "onPress": [ { "kind": "wait", "durationMs": 15 } ] },
		{ "kind": "zones", "id": "zones", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "y" },
		  "zones": [ { "id": "low", "name": "Low", "min": -1, "max": 0, "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } } ] }
		""",
		"""{ "id": "landing", "name": "Landing" }""", curves: """ "name": { "kind": "curve", "name": "Soft", "max": 0.7 } """)
		.Replace("\"name\": \"Right stick\",", """ "name": "Right stick", "axes": { "x": { "name": "Roll" }, "y": { "name": "Lever", "neutral": { "kind": "min" } } }, "buttons": { "1": { "name": "Trigger" } }, """)
		.Replace("\"deviceId\": 1,", """ "deviceId": 1, "name": "Game", "axisNames": { "x": "Wing" }, "buttonNames": { "1": "Fire" }, """);

	private static bool IsSame(string before, string after)
	{
		Assert.Contains(before, _Text, StringComparison.Ordinal);
		return NamelessProfile.Of(Load(_Text)) == NamelessProfile.Of(Load(_Text.Replace(before, after)));
	}

	[Theory]
	[InlineData("Test profile")]
	[InlineData("Right stick")]
	[InlineData("Roll")]
	[InlineData("Lever")]
	[InlineData("Trigger")]
	[InlineData("Game")]
	[InlineData("Wing")]
	[InlineData("Fire")]
	[InlineData("Landing")]
	[InlineData("Slow")]
	[InlineData("Soft")]
	[InlineData("Hold")]
	[InlineData("Low")]
	public void AName_ChangesNothing(string name) => Assert.True(IsSame($"\"{name}\"", "\"Another\""));

	[Theory]
	[InlineData("\"name\": \"Hold\", ", "")]
	[InlineData("\"buttons\": { \"1\": { \"name\": \"Trigger\" } }, ", "")]
	[InlineData("\"x\": { \"name\": \"Roll\" }, ", "")]
	public void NoName_IsTheSameAsOne(string before, string after) => Assert.True(IsSame(before, after));

	[Theory]
	[InlineData("\"max\": 0.5", "\"max\": 0.6")]
	// A curve can have the id "name".
	[InlineData("\"max\": 0.7", "\"max\": 0.6")]
	// What a name in the settings of a custom type does is known only to that.
	[InlineData("\"inner\"", "\"other\"")]
	[InlineData("\"kind\": \"min\"", "\"kind\": \"max\"")]
	[InlineData("\"durationMs\": 15", "\"durationMs\": 20")]
	[InlineData("\"button\": 5", "\"button\": 6")]
	[InlineData("\"id\": \"landing\"", "\"id\": \"final\"")]
	[InlineData("\"productName\": \"Stick\"", "\"productName\": \"Other\"")]
	public void ASetting_IsAChange(string before, string after) => Assert.False(IsSame(before, after));
}
