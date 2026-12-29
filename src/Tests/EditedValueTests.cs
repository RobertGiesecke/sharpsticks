using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Which value of the profile a field of the page is for, so that it can be marked when another window changes that too.</summary>
public sealed class EditedValueTests
{
	private const string Blend =
		""", "modifier": { "kind": "blended", "normal": { "kind": "curve", "exponent": 2 }, "precision": { "kind": "ref", "curve": "slow" }, "factors": [ { "kind": "axisValue", "source": { "kind": "axis", "device": "stick", "axis": "z" } } ] }""";

	private const string Zones =
		"""
		{ "kind": "zones", "id": "steps", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "z" }, "zones": [
		  { "id": "low", "min": -1, "max": 0, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } },
		  { "id": "high", "min": 0, "max": 1, "target": { "kind": "outputButton", "output": "vjoy", "button": 2 } } ] }
		""";

	private const string Macro =
		"""
		{ "kind": "macro", "id": "burst", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 2 },
		  "onPress": [ { "kind": "custom", "type": "Fire", "values": { "count": 3 } } ] }
		""";

	private static string PathOf(string route, string elementId, bool isPrecision = false)
	{
		var routes = string.Join(", ", AxisRoute("roll", extra: Blend), Zones, Macro, AxisRoute("pitch", source: "y", target: "y",
			extra: """, "modifier": { "kind": "custom", "type": "Soft", "values": { "strength": 1 } }"""));
		var work = new Workspace("test", 1, ProfileJson.Parse(Json(routes, curves: """ "slow": { "kind": "curve", "name": "Slow", "max": 0.3 } """)));
		work.SelectRoute(route);
		return string.Join('/', EditedValue.PathOf(work, elementId, isPrecision));
	}

	[Theory]
	[InlineData("roll", "p-exponent", "routes/roll/modifier/normal/exponent")]
	[InlineData("roll", "p-scale", "routes/roll/scale")]
	[InlineData("steps", "zone-1-from", "routes/steps/zones/high/min")]
	[InlineData("steps", "zone-0-to", "routes/steps/zones/low/max")]
	[InlineData("steps", "zone-7-to", "")]
	[InlineData("steps", "p-max", "")]
	[InlineData("pitch", "custom-routes-3--modifier-values-strength", "routes/pitch/modifier/values/strength")]
	[InlineData("pitch", "custom-routes-3--modifier-values-curve-max", "routes/pitch/modifier/values/curve")]
	[InlineData("burst", "custom-routes-2--onPress-0--values-count", "routes/burst/onPress")]
	[InlineData("roll", "pf-name", "name")]
	[InlineData("roll", "something", "")]
	public void Path_IsThatOfTheChange(string route, string elementId, string path) => Assert.Equal(path, PathOf(route, elementId));

	[Theory]
	[InlineData("p-max", "curves/slow/max")]
	[InlineData("side-name", "curves/slow/name")]
	public void Path_InABlend_IsThatOfTheShownSide(string elementId, string path) => Assert.Equal(path, PathOf("roll", elementId, isPrecision: true));

	[Fact]
	public void Path_InAComputedInput_IsThatOfItsSetting()
	{
		var document = ProfileJson.Parse(Json(AxisRoute("roll")));
		var computed = document.Computed ?? System.Collections.Immutable.ImmutableSortedDictionary<string, ComputedSourceDto>.Empty;
		var work = new Workspace("test", 1, document with { Computed = computed.Add("cs-1", new() { Type = "Pull", Settings = [] }) });
		Assert.Equal(["computed", "cs-1", "settings", "limit"], EditedValue.PathOf(work, "custom-computed-cs-1-settings-limit"));
	}
}
