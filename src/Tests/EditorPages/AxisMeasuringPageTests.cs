using SharpSticks.InputAbstractions;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>An axis that hardly moved while it was measured, and all axes of a device at once.</summary>
public sealed class AxisMeasuringPageTests
{
	private static AxisEndsDto? Ends(EditorPage page, Axis axis) => AxisMeasuring.Of(page.Host.Edited("flight").Devices!["pedals"], axis);

	private static async Task MoveAsync(EditorPage page, LiveRun run, Axis axis, params double[] places)
	{
		foreach (var place in places)
		{
			run.Move("pedals", axis, place);
			await page.PassAsync(200);
		}
	}

	private static Task CanStartAsync(EditorPage page, string start) => page.UntilAsync(() => page.Has(start) && !page.One(start).IsDisabled);

	[Fact]
	public async Task LittleTravel_IsOnlyTakenAfterAQuestion()
	{
		var host = new EditorHost(Flight).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-inputs");
		await page.ClickAsync("[data-device='Pedals']");
		await page.ClickAsync("#controls [data-control='Z']");
		await MeasureAsync("#measure-pedals-z-start");
		Assert.Contains("It moved over only 17 % of its travel. Use that?", page.Text("#measure-pedals-z"), StringComparison.Ordinal);
		Assert.Null(Ends(page, Axis.Z));
		Assert.Equal("measure-pedals-z-use", page.FocusedId);
		await page.ClickAsync("#measure-pedals-z-cancel");
		Assert.Null(Ends(page, Axis.Z));
		Assert.Equal("measure-pedals-z-start", page.FocusedId);
		await MeasureAsync("#measure-pedals-z-start");
		await MeasureAsync("#measure-pedals-z-again");
		await page.ClickAsync("#measure-pedals-z-use");
		await page.UntilAsync(() => Ends(page, Axis.Z) is { Min: -0.17, Max: 0.17 });

		async Task MeasureAsync(string start)
		{
			await CanStartAsync(page, start);
			await page.ClickAsync(start);
			await MoveAsync(page, run, Axis.Z, -0.17, 0.17, 0.0);
			await page.UntilAsync(() => !page.One("#measure-pedals-z-done").IsDisabled);
			await page.ClickAsync("#measure-pedals-z-done");
		}
	}

	[Fact]
	public async Task InDevices_AllAxesAreMeasuredAtOnce()
	{
		var host = new EditorHost(Flight).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-devices");
		await page.ClickAsync("#devices-list [data-device='device/pedals']");
		await CanStartAsync(page, "#measure-pedals-all-start");
		// Nothing below an axis until it is measured.
		Assert.DoesNotContain("Measure", page.Text("[data-axis=Z]"), StringComparison.Ordinal);
		await page.ClickAsync("#measure-pedals-all-start");
		Assert.Contains("Move each axis all the way to both ends, then let go.", page.Text("#measure-pedals-all"), StringComparison.Ordinal);
		Assert.True(page.One("#measure-pedals-all-done").IsDisabled);
		await MoveAsync(page, run, Axis.Z, -0.75, 0.75, 0.25);
		await MoveAsync(page, run, Axis.Slider1, -0.17, 0.17, 0.0);
		await page.UntilAsync(() => page.Text("#measure-pedals-all-now") == "Seesaw 75 %, Left toe 17 %");
		await page.ClickAsync("#measure-pedals-all-done");
		Assert.Equal("Left toe moved over only 17 % of its travel. Use that?", page.Text("#measure-pedals-all-short"));
		Assert.Null(Ends(page, Axis.Z));
		await page.ClickAsync("#measure-pedals-all-cancel");
		Assert.Null(Ends(page, Axis.Z));
		Assert.Equal("measure-pedals-all-start", page.FocusedId);
		await page.ClickAsync("#measure-pedals-all-start");
		await MoveAsync(page, run, Axis.Z, -0.75, 0.75, 0.25);
		await MoveAsync(page, run, Axis.Slider1, -0.17, 0.17, 0.0);
		await page.ClickAsync("#measure-pedals-all-done");
		await page.ClickAsync("#measure-pedals-all-others");
		await page.UntilAsync(() => Ends(page, Axis.Z) == new AxisEndsDto { Min = -0.75, Max = 0.75, Rest = 0.25 });
		Assert.Null(Ends(page, Axis.Slider1));
		Assert.Equal("measure-pedals-all-start", page.FocusedId);
		Assert.Contains("Measured: −0.75 to 0.75", page.Text("[data-axis=Z]"), StringComparison.Ordinal);
		Assert.DoesNotContain("Measure", page.Text("[data-axis=Slider1]"), StringComparison.Ordinal);

		// All of them are one step.
		await page.ClickAsync("#measure-pedals-all-start");
		await MoveAsync(page, run, Axis.Z, -0.875, 0.875, 0.0);
		await MoveAsync(page, run, Axis.Slider1, -0.625, 0.625, -0.625);
		await page.UntilAsync(() => page.Text("#measure-pedals-all-now") == "Seesaw 87 %, Left toe 62 %");
		await page.ClickAsync("#measure-pedals-all-done");
		await page.UntilAsync(() => Ends(page, Axis.Z) is { Min: -0.875 } && Ends(page, Axis.Slider1) is { Min: -0.625 } && Ends(page, Axis.Slider2) is null);
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Ends(page, Axis.Z) is { Min: -0.75 } && Ends(page, Axis.Slider1) is null);
		await page.ClickAsync("#measure-pedals-z-forget");
		await page.UntilAsync(() => Ends(page, Axis.Z) is null);
		Assert.Equal("measure-pedals-all-start", page.FocusedId);
	}
}
