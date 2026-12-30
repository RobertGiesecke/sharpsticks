using System.Diagnostics;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Where a modifier or a computed input is tried without the device. The app makes it and the page steps it.</summary>
public sealed class TryPageTests
{
	/// <summary>In <see cref="App.SimulatedBuilds"/> it is a cube as high as its limit, and adds what the mouse has moved.</summary>
	private const string Kinds =
		"""
		{ "type": "globals.steps", "category": "modifier", "properties": [ { "name": "limit", "value": "number" }, { "name": "hold", "value": "buttonSource" }, { "name": "mouseDelta", "value": "axisSource" } ] },
		{ "type": "globals.either", "category": "source", "output": "button", "properties": [ { "name": "first", "value": "buttonSource" }, { "name": "second", "value": "buttonSource" } ] }
		""";

	private static readonly ProfileDocument _Modifier = Change("Modifier", more: AxisRoute("own", "left", "slider1", "rz", more:
		"""
		, "modifier": { "kind": "custom", "type": "globals.steps", "values": {
		  "limit": 0.5, "hold": { "kind": "button", "device": "left", "button": 3 }, "mouseDelta": { "kind": "mouseAxis", "axis": "x", "mode": "delta" } } }
		"""));

	private static readonly ProfileDocument _Input = Change("Input",
		"""
		"computed": { "either": { "name": "Either", "type": "globals.either", "settings": {
		  "first": { "kind": "button", "device": "left", "button": 3 }, "second": { "kind": "button", "device": "left", "button": 5 } } } },
		"routes": [{ "kind": "button", "id": "computed", "layer": "main", "source": { "kind": "computed", "source": "either" }, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }]
		""");

	[Fact]
	public async Task ACurveOfOwnCode_FollowsItsOtherInputs_UntilTheCodeThrows()
	{
		var host = new EditorHost(Kinds, _Modifier).With(Connected);
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=own]");
		await page.UntilAsync(() => page.Has("#custom-dot"));
		var (path, dot) = (page.One("#custom-path")["d"], page.One("#custom-dot")["cy"]);

		// The second of two inputs, so its place counts.
		await page.ClickAsync("#custom-try button[title='Move the mouse']");
		await page.UntilAsync(() => page.One("#custom-dot")["cy"] != dot);
		await page.UntilAsync(() => page.One("#custom-path")["d"] != path);
		await page.ClickAsync("#custom-try button[title='Move the mouse back']");
		await page.UntilAsync(() => page.One("#custom-path")["d"] == path);

		host.SetBuild(more: """, "throws": { "message": "Too much", "file": "globals/Steps.cs", "line": 5 }""");
		// The next step after the made-up program has read that.
		for (var since = Stopwatch.StartNew(); !page.One("#custom-curve-note").HasClass("bad") && since.Elapsed < Patience.Limit;)
		{
			// The error can come at any moment, and it takes the button away.
			if (page.All("#custom-try button[title='Move the mouse']") is [var button, ..])
			{
				await page.ClickAsync(button);
			}

			await page.PassAsync(100);
		}

		Assert.StartsWith("Stopped by an error.", page.Text("#custom-curve-note"), StringComparison.Ordinal);
	}

	/// <summary>The app makes it once, so it remembers what has happened. It gets other settings, and is closed when nothing shows it anymore.</summary>
	[Fact]
	public async Task AnOpenModifier_IsKept_FollowsTheInput_AndIsClosedWithItsDetails()
	{
		var asked = new List<string>();
		var host = new EditorHost(Kinds, _Modifier).With(Connected);
		host.Instead = (request, ask) =>
		{
			asked.Add(request["type"]!.GetValue<string>());
			return ask();
		};
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=own]");
		await page.UntilAsync(() => page.Has("#custom-dot"));
		var first = page.One("#custom-path")["d"];
		await page.ClickAsync("#custom-try button[title='Move the mouse']");
		await page.UntilAsync(() => page.One("#custom-path")["d"] != first);
		var path = page.One("#custom-path")["d"];

		var low = await MoveAsync("20");
		var high = await MoveAsync("80");
		Assert.True(low < high, $"{low} is not left of {high}.");
		Assert.Equal(path, page.One("#custom-path")["d"]);

		var parts = host.PartsAsked;
		await page.PassAsync(1000);
		Assert.Equal(parts, host.PartsAsked);

		await page.EnterAsync("aside [data-setting=limit] input[type=number]", "0.25");
		await page.UntilAsync(() => page.One("#custom-path")["d"] != path);
		Assert.Contains("modifier.set", asked);
		await page.ClickAsync("#undo");
		// What the mouse has moved is still in it.
		await page.UntilAsync(() => page.One("#custom-path")["d"] == path);
		Assert.Single(asked, static type => type == "modifier.open");
		Assert.DoesNotContain("modifier.close", asked);

		await page.ClickAsync(page.All("main [data-route]").First(static route => route["data-route"] != "own"));
		await page.UntilAsync(() => asked.Contains("modifier.close"));
		Assert.Single(asked, static type => type == "modifier.close");

		async Task<double> MoveAsync(string percent)
		{
			var before = page.One("#custom-dot")["cx"];
			await page.FillAsync("#sim", percent);
			await page.UntilAsync(() => page.One("#custom-dot")["cx"] != before);
			return double.Parse(page.One("#custom-dot")["cx"]!, System.Globalization.CultureInfo.InvariantCulture);
		}
	}

	[Fact]
	public async Task AComputedInput_IsTriedWithItsButtons()
	{
		await using var page = await EditorPage.OpenAsync(new EditorHost(Kinds, _Input).With(Connected));
		await page.UntilAsync(() => page.Has("main [data-route=computed] .link"));
		await page.ClickAsync("main [data-route=computed]");
		await page.ClickAsync(page.All("aside .q, aside .b").First(static link => link.Text == "Settings of Either"));
		await page.UntilAsync(() => page.Has("#source-out") && page.Text("#source-out") == "not pressed");

		await page.ClickAsync("#source-try [data-try=second] input");
		await page.UntilAsync(() => page.Text("#source-out") == "pressed");
		await page.ClickAsync("#source-try [data-try=second] input");
		await page.UntilAsync(() => page.Text("#source-out") == "not pressed");
	}
}
