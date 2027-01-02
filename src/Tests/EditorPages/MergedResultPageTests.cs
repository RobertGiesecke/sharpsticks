using SharpSticks.InputAbstractions;
using SharpSticks.OutputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>"Comes out" of a merged axis is opened like its two inputs and has a modifier of its own.</summary>
public sealed class MergedResultPageTests
{
	private static ProfileDocument Brakes(string? modifier = null, string second = "") => Change("Pedals", more: $$"""
		{ "kind": "mergedAxis", "id": "rudder", "layer": "main", "first": { "source": { "kind": "axis", "device": "pedals", "axis": "slider1", "mode": "unsigned" }, "scale": -1 },
		  "second": { "source": { "kind": "axis", "device": "pedals", "axis": "slider2", "mode": "unsigned" }{{second}} }, "target": { "output": "vjoy", "axis": "rx" }{{(modifier is null ? "" : $", \"modifier\": {modifier}")}} }
		""");

	private static async Task<EditorPage> OpenAsync(ProfileDocument profile)
	{
		var page = await EditorPage.OpenAsync(profile);
		await page.ClickAsync("main [data-route=rudder]");
		return page;
	}

	private static MergedAxisRouteDto Edited(EditorPage page) => page.Host.Edited("pedals").Routes!.Value.OfType<MergedAxisRouteDto>().Single(static route => route.Id == "rudder");

	[Fact]
	public async Task ComesOut_HasTheSameEditor_AndOneStepBack()
	{
		await using var page = await OpenAsync(Brakes());
		Assert.Equal("on", page.One("#tab-first")["class"]?.Split(' ')[^1]);
		await page.ClickAsync("#tab-result");
		Assert.True(page.Has("#stage-select-result") && page.Has("#stage-add-step-result"));
		// The settings of an input are not those of both.
		Assert.False(page.Has("#p-scale"));
		await page.ClickAsync("#tab-second");
		Assert.True(page.Has("#p-scale") && page.Has("#stage-select-second"));

		await page.ClickAsync("#tab-result");
		await page.ChooseAsync("#stage-select-result", "Smoothing");
		await page.UntilAsync(() => Edited(page).Modifier is SmoothingDto);
		Assert.True(Edited(page) is { First.Modifier: null, Second.Modifier: null });
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Edited(page).Modifier is null);
		Assert.True(page.Has("#stage-select-result"));
	}

	[Fact]
	public async Task TheRow_SaysItAsTheLast()
	{
		await using var page = await OpenAsync(Brakes("""{ "kind": "curve", "name": "Soft rudder", "exponent": 2 }"""));
		Assert.Contains("Linear / Linear, then Soft rudder", page.Text("main [data-route=rudder]"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task Live_BothGoThroughTheCurve_AndTheFirstShowsOnlyItsOwn()
	{
		var host = new EditorHost(Brakes("""{ "kind": "curve", "exponent": 2 }""")) { IsRunning = true };
		var run = new LiveRun(host);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=rudder]");
		await page.UntilAsync(() => run.Asked.Count > 0 && run.Asked[^1].Controls);

		// As the running profile reports it: the whole result is the value after the modifier.
		run.SetSteps("rudder", LiveRun.Axis(-0.5) with { Normalized = 0.25, Scaled = -0.25, Modified = 0.25, Output = 0.25 }, new(-0.25, 0.5, null), new(0.5, 0.25, null));
		run.Move("pedals", Axis.Slider2, 0.5);
		await page.UntilAsync(() => (page.Text("#merge-first"), page.Text("#merge-second"), page.Text("#merge-result")) is ("−0.250", "0.750", "0.250"));

		await page.ClickAsync("#tab-result");
		await page.UntilAsync(() => page.Text("#merge-together") == "0.500");
		Assert.True(page.Has("#tune"));
		// The second input alone moves it too.
		run.SetSteps("rudder", LiveRun.Axis(-0.5) with { Normalized = 0.25, Scaled = -0.25, Modified = 0.5625, Output = 0.5625 }, new(-0.25, 0.75, null), new(0.75, 0.5625, null));
		run.Move("pedals", Axis.Slider2, 1.0);
		await page.UntilAsync(() => (page.Text("#merge-together"), page.Text("#merge-result")) is ("0.750", "0.562" or "0.563"));
	}

	[Fact]
	public async Task AnUnappliedCurve_IsWorkedOut_FromBothInputs()
	{
		var host = new EditorHost(Brakes()) { IsRunning = true };
		var run = new LiveRun(host);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=rudder]");
		await page.UntilAsync(() => run.Asked.Count > 0 && run.Asked[^1].Controls);
		run.Set("rudder", LiveRun.Axis(-0.5) with { Normalized = 0.25, Scaled = -0.25, Modified = 0.5, Output = 0.5 });
		run.Move("pedals", Axis.Slider2, 0.5);
		await page.ClickAsync("#tab-result");
		await page.UntilAsync(() => (page.Text("#merge-together"), page.Text("#merge-result")) is ("0.500", "0.500"));

		await page.FillAsync("#p-exponent-result", "2");
		await page.UntilAsync(() => page.Text("#merge-result") == "0.250" && page.Text("#merge-together") == "0.500");
	}
}
