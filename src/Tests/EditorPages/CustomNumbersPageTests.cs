using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>The settings of own code that are numbers or programs: sliders, steps, and what a device or the PC can tell.</summary>
public sealed class CustomNumbersPageTests
{
	private const string Kind =
		"""
		{ "type": "test.everything", "category": "modifier", "properties": [
		  { "name": "ratio", "value": "ratio", "required": false, "default": 0.5, "min": 0, "max": 1 }, { "name": "position", "value": "axisPosition", "required": false, "default": 0, "min": -1, "max": 1 },
		  { "name": "exponent", "value": "exponent", "required": false, "default": 1, "minExclusive": 0, "max": 5 }, { "name": "factor", "value": "factor", "required": false, "default": 1 },
		  { "name": "counts", "value": "mouseCounts", "required": false, "default": 100 }, { "name": "rate", "value": "perSecond", "required": false }, { "name": "timeMs", "value": "duration", "required": false, "default": 100, "min": 0 },
		  { "name": "number", "value": "number", "required": false, "default": 0 }, { "name": "whole", "value": "integer", "required": false, "integer": true, "default": 0 }, { "name": "text", "value": "text", "required": false, "default": "" },
		  { "name": "stick", "value": "inputDevice", "required": false, "nullable": true }, { "name": "button", "value": "buttonNumber", "required": false, "integer": true, "default": 0, "min": 1, "device": "stick" },
		  { "name": "program", "value": "process", "required": false, "nullable": true } ] }
		""";

	private static readonly ProfileDocument _Profile = Change("Numbers", more: AxisRoute("own", "left", "x", "slider2", more: """, "modifier": { "kind": "custom", "type": "test.everything", "values": {} }"""));

	/// <summary>The devices and the mouse, as the app hears them.</summary>
	private sealed class Listener : IInputListener
	{
		private Action<string>? _Send;
		private int _Number;

		public bool IsListening => _Send is not null;

		public void Start(object receiver, ImmutableArray<RuntimeControlKind> accept, Action<string> send, IgnoredHardware? ignored = null)
		{
			_Send = send;
			send(ListenMessages.Listening(1, "windows", Connected.Devices!.Value));
		}

		public bool Restart(object receiver) => IsListening;

		public bool Stop(object receiver)
		{
			var listened = IsListening;
			_Send = null;
			return listened;
		}

		public void Press(int device, int button) =>
			_Send?.Invoke(ListenMessages.Candidate(new(1, ++_Number, new(RuntimeControlKind.Button, device, button)) { Held = true, Presses = 1 }, Connected.Devices!.Value[device]));

		/// <param name="counts">How far it went since the start.</param>
		public void MoveMouse(MouseAxis axis, int counts) =>
			_Send?.Invoke(ListenMessages.Candidate(new(1, (int)axis + 1, new(RuntimeControlKind.MouseAxis, 0, (int)axis)) { Counts = counts }, null));
	}

	private readonly Listener _Listener = new();

	private async Task<EditorPage> OpenAsync()
	{
		var host = new EditorHost(Kind, _Profile).With(Connected);
		host.Services = host.Services with { Listener = _Listener };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("main [data-route=own]");
		await page.UntilAsync(() => page.Has(Setting("ratio")));
		return page;
	}

	private static string Setting(string name, string part = "") => $".custom-setting[data-setting={name}] {part}".Trim();
	private static string Number(string name) => Setting(name, "input[type=number]");
	private static string Slider(string name) => Setting(name, "input[type=range]");
	private static string Step(string name) => Setting(name, ".custom-step");
	private static string? Value(EditorPage page, string name) => page.One(Number(name)).Value;

	[Fact]
	public async Task OnlyWhatHasARange_HasASlider_AndEachSaysItsStep()
	{
		await using var page = await OpenAsync();

		Assert.Equal(["ratio", "position", "exponent"], Names(Slider));
		Assert.Equal(["ratio", "position", "exponent", "factor", "timeMs", "number"], Names(Step));
		Assert.Equal(["ratio", "position", "exponent", "factor", "counts", "rate", "timeMs", "number", "whole", "button"], Names(Number));
		Assert.Equal(("50", "±1%", "±10 ms"), (page.One(Number("ratio"))["placeholder"], page.Text(Step("ratio")), page.Text(Step("timeMs"))));
		Assert.Equal(("-100", "100"), (page.One(Slider("position"))["min"], page.One(Slider("position"))["max"]));

		string[] Names(Func<string, string> part) => [..page.All(".custom-setting").Select(static setting => setting["data-setting"]!).Where(name => page.Has(part(name)))];
	}

	[Fact]
	public async Task AShare_IsTypedInPercent_AndTheKeysGoByItsStep()
	{
		await using var page = await OpenAsync();

		await page.EnterAsync(Number("ratio"), "35");
		Assert.Equal("35", page.One(Slider("ratio")).Value);
		await page.EnterAsync(Number("ratio"), "35.123");
		Assert.Equal("35.123", Value(page, "ratio"));

		await PressAsync(Slider("ratio"), "ArrowRight", "36");
		await PressAsync(Slider("ratio"), "Shift+ArrowRight", "36.1");
		await PressAsync(Number("ratio"), "ArrowUp", "37");
		await page.ClickAsync(Step("ratio"));
		Assert.Equal("±0.1%", page.Text(Step("ratio")));
		Assert.Contains("Click for finer steps", page.One(Step("ratio"))["title"], StringComparison.Ordinal);
		await PressAsync(Slider("ratio"), "ArrowRight", "37.1");
		await page.ClickAsync(Step("ratio"));
		Assert.Equal("±0.01%", page.Text(Step("ratio")));
		await page.ClickAsync(Step("ratio"));
		Assert.Equal("±1%", page.Text(Step("ratio")));
		Assert.Contains("Finer steps for Ratio", await page.ActionsAsync("finer steps"));
		await page.UntilAsync(() => Stored(page, "ratio") == "0.371");

		await page.EnterAsync(Number("ratio"), "");
		await page.UntilAsync(() => Stored(page, "ratio") is null);

		async Task PressAsync(string where, string key, string value)
		{
			await page.FocusAsync(where);
			await page.PressAsync(key);
			Assert.Equal(value, Value(page, "ratio"));
		}
	}

	[Fact]
	public async Task AnExponent_HasALogarithmicSlider_AndACurve()
	{
		const string curve = "svg.custom-mini path";
		await using var page = await OpenAsync();
		Assert.Equal(("-100", "0"), (page.One(Slider("exponent"))["min"], page.One(Slider("exponent")).Value));

		await page.EnterAsync(Number("exponent"), "2");
		Assert.Equal(30.103, double.Parse(page.One(Slider("exponent")).Value!, System.Globalization.CultureInfo.InvariantCulture), 0.01);
		var before = page.One(Setting("exponent", curve))["d"];
		await page.FocusAsync(Slider("exponent"));
		await page.PressAsync("ArrowRight");

		// A step of the value and not of the slider.
		Assert.Equal("2.1", Value(page, "exponent"));
		Assert.NotEqual(before, page.One(Setting("exponent", curve))["d"]);
	}

	[Fact]
	public async Task OtherNumbers_AreTakenAsTyped()
	{
		await using var page = await OpenAsync();

		await page.EnterAsync(Number("position"), "-25");
		await page.EnterAsync(Number("number"), "123456.789");
		await page.EnterAsync(Number("whole"), "7");
		await page.FocusAsync(Number("timeMs"));
		await page.PressAsync("ArrowUp");

		await page.UntilAsync(() => (Stored(page, "position"), Stored(page, "number"), Stored(page, "whole"), Stored(page, "timeMs")) == ("-0.25", "123456.789", "7", "110"));

		await page.FillAsync("#sim", "40");
		await page.ClickAsync(Setting("position", ".custom-now"));
		Assert.Equal("40", Value(page, "position"));
		Assert.Single(await page.ActionsAsync("where the input is now"));
	}

	[Fact]
	public async Task TheNumberOfAButton_IsTakenFromAPress_OfTheChosenDevice()
	{
		await using var page = await OpenAsync();
		var hear = Setting("button", ".custom-hear");
		Assert.Equal(["counts", "button", "program"], page.All(".custom-setting").Where(static setting => setting.Find(".custom-hear") is not null).Select(static setting => setting["data-setting"]!));
		Assert.Contains("its number is taken", page.One(hear)["title"], StringComparison.Ordinal);
		Assert.Contains(await page.ActionsAsync("press the button for"), static title => title.StartsWith("Press the button for", StringComparison.Ordinal));

		await ListenAsync();
		_Listener.Press(1, 6);
		await page.UntilAsync(() => page.Text(hear) == "Press it");
		Assert.Equal("6", Value(page, "button"));
		await page.ClickAsync("#undo");
		Assert.Equal("", Value(page, "button") ?? "");
		await page.ClickAsync("#redo");

		await page.ChooseAsync(Setting("stick", "select"), "Left stick");
		Assert.Contains("Left stick", page.One(hear)["title"], StringComparison.Ordinal);
		await ListenAsync();
		_Listener.Press(1, 9);
		await page.UntilAsync(() => page.Text(hear).StartsWith("That was Pedals", StringComparison.Ordinal));
		Assert.Equal("6", Value(page, "button"));
		_Listener.Press(0, 4);
		await page.UntilAsync(() => page.Text(hear) == "Press it");
		Assert.Equal("4", Value(page, "button"));

		await ListenAsync();
		await page.PressAsync("Escape");
		await page.UntilAsync(() => !_Listener.IsListening);
		Assert.Equal(("Press it", "4"), (page.Text(hear), Value(page, "button")));
		await page.UntilAsync(() => (Stored(page, "button"), Stored(page, "stick")) == ("4", "left"));

		async Task ListenAsync()
		{
			await page.ClickAsync(hear);
			await page.UntilAsync(() => page.Text(hear) == "Press it now…");
		}
	}

	[Fact]
	public async Task HowFarTheMouseGoes_IsMeasuredByMovingIt()
	{
		await using var page = await OpenAsync();
		var hear = Setting("counts", ".custom-hear");
		Assert.Contains("Move the mouse as far as one unit", page.One(hear)["title"], StringComparison.Ordinal);
		Assert.Contains(await page.ActionsAsync("measure"), static title => title.Contains("by moving the mouse", StringComparison.Ordinal));

		await MeasureAsync();
		_Listener.MoveMouse(MouseAxis.X, 300);
		await page.UntilAsync(() => page.Text(hear) == "Use 300");
		_Listener.MoveMouse(MouseAxis.Y, 40);
		_Listener.MoveMouse(MouseAxis.X, 520);
		await page.UntilAsync(() => page.Text(hear) == "Use 520");
		_Listener.MoveMouse(MouseAxis.Wheel, 5000);
		await page.PassAsync(200);
		Assert.Equal("Use 520", page.Text(hear));
		await page.ClickAsync(hear);
		Assert.Equal(("Measure", "520"), (page.Text(hear), Value(page, "counts")));
		await page.ClickAsync("#undo");
		Assert.Equal("", Value(page, "counts") ?? "");

		await MeasureAsync();
		_Listener.MoveMouse(MouseAxis.X, 50);
		await page.UntilAsync(() => page.Text(hear) == "Use 50");
		await page.PressAsync("Escape");
		Assert.Equal(("Measure", ""), (page.Text(hear), Value(page, "counts") ?? ""));

		await MeasureAsync();
		await page.FocusAsync(Number("whole"));
		await page.UntilAsync(() => page.Text(hear) == "Measure");

		async Task MeasureAsync()
		{
			await page.ClickAsync(hear);
			await page.UntilAsync(() => page.Text(hear) == "Move the mouse…");
		}
	}

	/// <summary>What is saved. The code isn't built here, so the change waits for it as a draft.</summary>
	private static string? Stored(EditorPage page, string setting)
	{
		var profile = page.Host.Edited("numbers");
		return ((CustomModifierDto)((AxisRouteDto)profile.Routes!.Value.Single(static route => route.Id == "own")).Modifier!).Values[setting]?.ToString();
	}
}
