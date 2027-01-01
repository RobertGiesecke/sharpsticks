using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A picker that asks for an input also hears it: what is pressed or moved gets a line at the top. How the app finds that see <see cref="ListenDetectorTests"/>.</summary>
public sealed class PickerListenPageTests
{
	private const int Left = 0;
	private const int Right = 2;

	private readonly MadeUpListener _Listener = new();

	private async Task<EditorPage> OpenAsync(string? route = null)
	{
		var host = new EditorHost(Change("Listen", more: AxisRoute("blend", "right", "rx", "ry", more: """
			, "modifier": { "kind": "blended", "normal": { "kind": "curve" }, "precision": { "kind": "curve", "max": 0.2 }, "factors": [{ "kind": "axisValue", "source": { "kind": "axis", "device": "left", "axis": "slider1" } }] }
			"""))).With(Connected);
		host.Services = host.Services with { Listener = _Listener };
		var page = await EditorPage.OpenAsync(host);
		if (route is not null)
		{
			await page.ClickAsync($"main [data-route={route}]");
			return page;
		}

		await AskAsync(page);
		return page;
	}

	/// <summary>Asks for the input of a new route.</summary>
	private async Task AskAsync(EditorPage page)
	{
		await page.FocusAsync("#routes-list");
		await page.PressAsync("Insert");
		await page.UntilAsync(() => page.Has("#picker-listen") && _Listener.IsListening);
		Assert.Empty(Heard(page));
	}

	// The lines under the first heading, if that is the one for them. Above it is only what is always offered.
	private static string[] Heard(EditorPage page) => page.All("#pick-list .pick-head, #pick-list .pick-row").SkipWhile(static row => row.HasClass("pick-row")).ToArray() is [{ Text: "Detected" }, .. var rows]
		? [..rows.TakeWhile(static row => row.HasClass("pick-row")).Select(static row => row.Text)]
		: [];
	private static string On(EditorPage page) => page.One("#pick-list .pick-row.on").Text;
	private static async Task HearsAsync(EditorPage page, int count) => await page.UntilAsync(() => Heard(page).Length == count, $"{count} heard: {(page.Has("#picker") ? (page.One("#picker").Parts is { Length: > 300 } parts ? parts[..300] : page.One("#picker").Parts) : null)}");

	[Fact]
	public async Task ANewState_HearsAnAxisAsAZone_AndAButtonAsAState()
	{
		await using var page = await OpenAsync("fire");
		await page.ClickAsync("#tab-states");
		await page.ClickAsync("#state-add");
		await page.UntilAsync(() => page.Has("#picker-listen") && _Listener.IsListening);

		_Listener.Move(Left, Axis.X, 0.4);
		await HearsAsync(page, 1);
		Assert.StartsWith("Zone on ", On(page), StringComparison.Ordinal);
		_Listener.Press(Left, 11);
		await HearsAsync(page, 2);
		Assert.Contains("Pinky as a state", string.Join('\n', Heard(page)), StringComparison.Ordinal);
	}

	[Fact]
	public async Task WhatReacts_GetsALine_AndTheLikelyOneIsHighlighted()
	{
		await using var page = await OpenAsync();
		var count = page.All("#pick-list .pick-row").Count;

		_Listener.Move(Left, Axis.X, 0.05);
		await HearsAsync(page, 1);
		Assert.Equal("Detected", page.All("#pick-list .pick-head").First().Text);
		Assert.EndsWith("moved 5 %", On(page), StringComparison.Ordinal);
		_Listener.Move(Left, Axis.X, 0.21);
		await page.UntilAsync(() => Heard(page) is [var only] && only.EndsWith("moved 21 %", StringComparison.Ordinal));

		_Listener.Move(Left, Axis.Y, 0.3);
		await HearsAsync(page, 2);
		Assert.EndsWith("moved 30 %", On(page), StringComparison.Ordinal);
		_Listener.Press(Right, 9);
		await HearsAsync(page, 3);
		_Listener.Press(Right, 9, isHeld: false);
		await page.PassAsync(500);
		Assert.Equal(Heard(page)[2], On(page));
		Assert.Contains("Button 9", On(page), StringComparison.Ordinal);
		Assert.EndsWith("pressed", On(page), StringComparison.Ordinal);
		Assert.Equal(count + 3, page.All("#pick-list .pick-row").Count);

		// It is the input of the new route, and the picker asks for the output.
		await page.PressAsync("Enter");
		Assert.False(page.Has("#picker-listen"));
		Assert.DoesNotContain("in use", On(page), StringComparison.Ordinal);
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Host.Stored("listen").Routes!.Value.OfType<ButtonRouteDto>().Any(static route => route.Source is DeviceButtonSourceDto { Device: "right", Button: 9 }));
		Assert.False(page.Has("#to-fix"));
	}

	/// <summary>Nobody asks for the devices between two pickers, so the page only learns at the second one that the button is up again.</summary>
	[Fact]
	public async Task AButtonThatWasLetGoBetweenTwoPickers_IsHeardAtOnceInTheSecond()
	{
		var host = new EditorHost(Flight).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		await using var page = await EditorPage.OpenAsync(host);
		for (var time = 0; time < 2; time++)
		{
			await page.FocusAsync("#routes-list");
			await page.PressAsync("Insert");
			await page.UntilAsync(() => page.Has("#picker-listen") && run.Asked[^1].Controls);

			run.Press("left", 3);
			await HearsAsync(page, 1);

			await page.PressAsync("Escape");
			await page.UntilAsync(() => !run.Asked[^1].Controls);
			run.Press("left", 3, isPressed: false);
		}
	}

	[Fact]
	public async Task AChosenLine_StaysHighlighted()
	{
		await using var page = await OpenAsync();
		await page.PressAsync("ArrowDown", "ArrowDown", "ArrowDown");
		var chosen = On(page);

		_Listener.Press(Left, 3);
		await HearsAsync(page, 1);
		Assert.Equal(chosen, On(page));
		_Listener.Press(Left, 1);
		await HearsAsync(page, 2);

		Assert.Equal(chosen, On(page));
	}

	[Fact]
	public async Task WhatIsTyped_DecidesWhichOneIsMeant()
	{
		await using var page = await OpenAsync();
		await page.TypeAsync("a");
		var first = On(page);
		_Listener.Press(Left, 3);
		await page.PassAsync(500);
		Assert.Equal(first, On(page));

		await page.FillAsync("#picker-text", "zzqq");
		Assert.Empty(Heard(page));

		// A name typed in full wins over one that was pressed and only has its letters.
		await page.FillAsync("#picker-text", "Button 7");
		Assert.Contains("Button 7", On(page), StringComparison.Ordinal);
		_Listener.Press(Left, 27);
		await page.PassAsync(500);
		await page.FillAsync("#picker-text", "Button 5");
		Assert.DoesNotContain("Button 27", On(page), StringComparison.Ordinal);

		// Of two with that name, it is the one just pressed.
		await page.FillAsync("#picker-text", string.Empty);
		_Listener.Press(Right, 5);
		await HearsAsync(page, 3);
		await page.FillAsync("#picker-text", "Button 5");
		Assert.Contains(On(page), Heard(page));
		Assert.Contains("Right stick", On(page), StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheNextPicker_StartsAnew()
	{
		await using var page = await OpenAsync();
		_Listener.Press(Left, 3);
		await HearsAsync(page, 1);
		await page.PressAsync("Escape");
		await page.UntilAsync(() => !_Listener.IsListening);

		await AskAsync(page);
	}

	[Fact]
	public async Task APickerForAnAxis_HearsNoButtons()
	{
		await using var page = await OpenAsync("blend");
		await page.ClickAsync("#blend-lever");
		await page.UntilAsync(() => page.Has("#picker-listen") && _Listener.IsListening);

		_Listener.Press(Left, 1);
		_Listener.Move(Right, Axis.Ry, 0.9);

		await HearsAsync(page, 1);
		Assert.Contains("Thumb vertical", Heard(page)[0], StringComparison.Ordinal);
	}
}
