using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The details of the axis routes with more than two ends.</summary>
public sealed class DetailsKindsPageTests
{
	private const string Input = """{ "kind": "axis", "device": "left", "axis": "x" }""";

	private static async Task<EditorPage> OpenAsync(string id, string route)
	{
		var page = await EditorPage.OpenAsync(new EditorHost(Change("Kinds", more: $$"""{ "id": "{{id}}", "layer": "main", {{route}} }""")).With(Connected));
		await page.ClickAsync($"main [data-route={id}]");
		return page;
	}

	private static string[] Labels(EditorPage page, string row) => [..page.All($"{row} .d.small").Select(static label => label.Text)];

	[Theory]
	[InlineData("", false)]
	[InlineData(""", "switchAxes": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1", "mode": "unsigned" } }]""", true)]
	public async Task AFineAxis_HasBothOutputsInTheRowOfItsValues(string levers, bool saysWhetherPulled)
	{
		await using var page = await OpenAsync("fine", $$""" "kind": "fineAxis", "source": {{Input}}, "coarse": { "output": "vjoy", "axis": "rx" }, "fine": { "output": "vjoy", "axis": "ry" }, "fineScale": 0.1 {{levers}} """);

		Assert.Equal(["Raw", "Normalized", "Scaled", "Curved", "Coarse", "Fine"], Labels(page, "#stages"));
		Assert.False(page.Has("#live-parts"));
		Assert.Equal(saysWhetherPulled, page.Has("#fine-state"));
		await page.FillAsync("#sim", "50");
		Assert.Equal("0.500", page.Text("#stages [data-part=coarse]"));
	}

	[Fact]
	public async Task ARelativeRoute_HasTheEndsOfItsInput_InTheSettingsOfTheInput()
	{
		await using var page = await OpenAsync("relative", $$""" "kind": "absoluteRelative", "source": {{Input}}, "increase": { "output": "vjoy", "axis": "rx" }, "decrease": { "output": "vjoy", "axis": "ry" } """);

		Assert.Equal(["Input at lowest", "Input at highest"], Labels(page, "#settings .setting-pair"));
		Assert.DoesNotContain("Input", page.All(".group-head").Select(static head => head.Text));

		await page.EnterAsync("#r-sourceInputMinimum", "-1");
		await page.UntilAsync(() => page.Host.Stored("kinds").Routes!.Value.OfType<AbsoluteRelativeRouteDto>().Single().SourceInputMinimum == -1.0);
	}
}
