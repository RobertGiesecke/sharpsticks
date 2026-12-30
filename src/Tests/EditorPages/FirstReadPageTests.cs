using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>An axis that has no resting position in the profile is taken to rest where it was when the page read it first, if that was an end.</summary>
public sealed class FirstReadPageTests
{
	private const string Curves = "\"normal\": { \"kind\": \"curve\" }, \"precision\": { \"kind\": \"curve\", \"max\": 0.2 }";

	private static string Lever(string device, string axis) =>
		$$"""{ "kind": "axisValue", "source": { "kind": "axis", "device": "{{device}}", "axis": "{{axis}}", "mode": "unsigned" } }""";

	private static string Blend(params string[] levers) =>
		$$"""{ "kind": "blended", {{Curves}}, "factors": [ {{string.Join(", ", levers)}} ] }""";

	// The details of the first one watch the devices, because the profile says where its lever rests. No other list does here.
	private static readonly ProfileDocument _Profile = EditorProfiles.Change("Rest", """
		"devices": {
		  "left": { "name": "Left stick" },
		  "right": { "name": "Right stick" },
		  "pedals": { "name": "Pedals", "axes": { "slider1": { "neutral": { "kind": "min" } }, "z": { "name": "Seesaw" } } }
		},
		"layerControls": [], "layers": [{ "id": "main" }], "routes": []
		""",
		string.Join(", ",
			EditorProfiles.AxisRoute("one", "pedals", "z", "x", more: $", \"modifier\": {Blend(Lever("pedals", "slider1"))}"),
			EditorProfiles.AxisRoute("two", "left", "x", "y", more: $", \"modifier\": {Blend(Lever("pedals", "z"), Lever("left", "y"))}"),
			EditorProfiles.AxisRoute("inside", "left", "x", "z",
				more: $", \"modifier\": {{ \"kind\": \"whenPressed\", \"buttons\": [ {{ \"kind\": \"button\", \"device\": \"left\", \"button\": 1 }} ], \"notPressed\": {Blend(Lever("pedals", "z"))} }}")));

	private static async Task<(EditorPage Page, LiveInputs Live)> OpenAsync()
	{
		var host = new EditorHost(_Profile);
		var live = new LiveInputs(host.Store);
		host.Services = host.Services with { Telemetry = live };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=one]");
		await page.UntilAsync(() => live.GivesControls);
		return (page, live);
	}

	private static string? Simulated(EditorPage page) => page.One("#sim").Value;

	[Fact]
	public async Task TheInput_StartsWhereItWasReadFirst_AndStaysThere()
	{
		var (page, live) = await OpenAsync();
		await using var _ = page;
		Assert.Equal("0", Simulated(page));

		live.Move("pedals", Axis.Z, -1.0);
		await page.UntilAsync(() => Simulated(page) == "-100");

		live.Move("pedals", Axis.Z, 1.0);
		await page.PassAsync(100);
		Assert.Equal("-100", Simulated(page));
	}

	[Fact]
	public async Task WhereTheUserMovedIt_Counts()
	{
		var (page, live) = await OpenAsync();
		await using var _ = page;
		await page.FillAsync("#sim", "30");

		live.Move("pedals", Axis.Z, -1.0);
		await page.PassAsync(100);

		Assert.Equal("30", Simulated(page));
	}

	/// <summary>In between it says nothing about where the axis rests.</summary>
	[Fact]
	public async Task OneThatWasInBetween_IsAtItsUsualPlace()
	{
		var (page, live) = await OpenAsync();
		await using var _ = page;

		live.Move("pedals", Axis.Z, -0.5);
		await page.PassAsync(100);

		Assert.Equal("0", Simulated(page));
	}

	[Fact]
	public async Task TheLevers_StartThereToo_ButTheRowsKeepTheirShape()
	{
		var (page, live) = await OpenAsync();
		await using var _ = page;
		string? Shape() => page.One("[data-route=inside] svg path")["d"];
		var before = Shape();
		await page.ClickAsync("main [data-route=two]");
		// Two levers in the middle of their travel, read from 0 to 1.
		Assert.Equal("50", page.One("#blend-lever-0").Value);

		await page.ClickAsync("main [data-route=one]");
		await page.UntilAsync(() => live.GivesControls);
		live.Move("pedals", Axis.Z, 1.0);
		await page.UntilAsync(() => Simulated(page) == "100");
		await page.ClickAsync("main [data-route=two]");

		Assert.Equal("100", page.One("#blend-lever-0").Value);
		Assert.Equal(before, Shape());
	}
}
