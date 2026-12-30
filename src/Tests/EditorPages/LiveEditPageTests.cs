using System.Globalization;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>
/// Edits of a profile that doesn't run are stored at once. What reads its inputs takes them over a moment later, and nothing
/// goes blank in between.
/// </summary>
public sealed class LiveEditPageTests
{
	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync()
	{
		var host = new EditorHost(Change("Edit", more: AxisRoute("plain", "left", "x", "slider2")));
		var run = new LiveRun(host) { IsWatch = true };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=plain]");
		await page.UntilAsync(() => run.Asked.Count > 0);
		run.Set("plain", LiveRun.Axis(0.5));
		await page.UntilAsync(() => IsLive(page) && Stages(page)[0] == 0.5);
		return (page, run);
	}

	private static bool IsLive(EditorPage page) => page.Has("#live-note") && page.Has("main [data-route=plain] .live-bar i");
	private static double[] Stages(EditorPage page) => [..page.All("#stages .m").Select(static stage => double.TryParse(stage.Text.Replace('−', '-'), CultureInfo.InvariantCulture, out var value) ? value : double.NaN)];

	private static async Task ScaleAsync(EditorPage page, double scale)
	{
		await page.EnterAsync("#p-scale", scale.ToString(CultureInfo.InvariantCulture));
		Assert.True(IsLive(page));
		await page.UntilAsync(() => ((AxisRouteDto)page.Host.Stored("edit").Routes!.Value.Single(static route => route.Id == "plain")).Scale == scale);
		Assert.True(IsLive(page));
	}

	[Fact]
	public async Task TheValuesGoOn_ThroughTheEditedSettings()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;

		await ScaleAsync(page, 0.5);
		// Of the old state, whose scale was 1.
		run.Set("plain", LiveRun.Axis(0.8));
		await page.UntilAsync(() => Stages(page)[..3] is [0.8, 0.8, 0.4]);
		Assert.False(page.Has("#unapplied"));

		run.Restart();
		run.Set("plain", LiveRun.Axis(0.6) with { Scaled = 0.3, Modified = 0.3, Output = 0.3 });
		await page.UntilAsync(() => Stages(page) is [0.6, 0.6, 0.3, 0.3, 0.3]);

		foreach (var scale in new[] { 0.6, 0.7, 0.8 })
		{
			await ScaleAsync(page, scale);
		}

		await page.PassAsync(2000);
		Assert.True(IsLive(page));
	}

	/// <summary>It may not get to the new state at all, for example if that needs a device that isn't connected.</summary>
	[Fact]
	public async Task WhereNothingTakesTheEditOver_ItIsNotLiveAnymore_UntilSomethingDoes()
	{
		var (page, run) = await OpenAsync();
		await using var _ = page;

		run.IsStuck = true;
		await ScaleAsync(page, 0.5);
		await page.PassAsync(2000);
		Assert.True(IsLive(page));
		await page.PassAsync(1500);
		Assert.False(page.Has("#live-note"));
		Assert.False(page.Has(".live-bar i"));

		run.IsStuck = false;
		run.Restart();
		await page.UntilAsync(() => IsLive(page));
	}
}