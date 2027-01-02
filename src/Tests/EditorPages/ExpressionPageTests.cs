using System.Globalization;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>A state made of others, buttons, modes and axes, as a list.</summary>
public sealed class ExpressionPageTests
{
	// not Gear down and (Brake lever < 0.2 or Landing)
	internal const string Ready =
		"""
		"gear": { "type": "buttonState", "name": "Gear down", "settings": { "button": { "kind": "button", "device": "left", "button": 1 }, "how": "held" } },
		"ready": { "type": "expression", "settings": { "condition": { "kind": "group", "of": "all", "parts": [
		  { "kind": "not", "source": { "kind": "computed", "source": "gear" } },
		  { "kind": "group", "of": "any", "parts": [{ "kind": "compare", "value": { "kind": "axis", "device": "left", "axis": "slider1" }, "sign": "less", "number": 0.2 }, { "kind": "mode", "layer": "landing" }] }] } } }
		""";

	private const string Id = "#custom-computed-ready-settings-condition";

	private static async Task<(EditorPage Page, LiveRun Run)> OpenAsync(string computed = Ready)
	{
		var host = new EditorHost("", Change("Expression", $$""" "computed": { {{computed}} } """)).With(Connected);
		var run = new LiveRun(host) { IsWatch = true };
		var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-states");
		if (page.All("main .row.ctl").FirstOrDefault(static row => row["data-control"] == "READY") is { } ready)
		{
			await page.ClickAsync(ready);
		}

		return (page, run);
	}

	private static string Text(EditorPage page) => page.Host.Edited("expression") is var profile && profile.Computed?.Values.SingleOrDefault(static source => source.Type == BuiltInSources.Expression) is { } state
		? ExpressionText.Describe(profile, BuiltInSources.ConditionIn(state)!) : "";

	private static Task UntilAsync(EditorPage page, string text) => page.UntilAsync(() => Text(page) == text);

	private static string Row(params int[] path) => path.Length == 0 ? $"{Id}-all" : $"{Id}-{string.Join('-', path.Select(static index => index.ToString(CultureInfo.InvariantCulture)))}";

	[Fact]
	public async Task AnExpression_IsCalledByItsFormula_AndListsItsParts()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		Assert.Equal(("", "not Gear down and (Brake lever < 0.2 or Landing)"), (page.One("#state-name").Value, page.One("#state-name")["placeholder"]));
		Assert.Equal(["Gear down", "Brake leverLeft stick", "LandingMode"], page.All(".term .pick-what").Select(static what => what.Text));
		Assert.Equal(5, page.All(".term").Count);
		Assert.Equal("false", page.One($"{Row(0)}-is")["value"]);
		Assert.Equal("0.2", page.One($"{Row(1, 0)}-number")["value"]);
		// Its groups can be turned around themselves.
		Assert.False(page.Has("#state-invert"));
		Assert.Contains("0.22", page.One($"{Row(1, 0)}-sign")["title"], StringComparison.Ordinal);
	}

	[Fact]
	public async Task EachRow_SaysWhetherItIsTrueNow()
	{
		var (page, run) = await OpenAsync();
		await using var closes = page;
		await page.UntilAsync(() => run.Asked is [.., { Controls: true }]);
		run.SetComputed("gear", false);
		run.Move("left", InputAbstractions.Axis.Slider1, 1.0);
		await page.UntilAsync(() => Lit() == "1000");
		run.Move("left", InputAbstractions.Axis.Slider1, -1.0);
		await page.UntilAsync(() => Lit() == "1110");
		run.SetComputed("gear", true);
		await page.UntilAsync(() => Lit() == "0110");
		// Without data it is neither, so a "not" isn't true either.
		run.SetComputed("gear", null);
		await page.UntilAsync(() => Lit() == "0110" && page.All(".term .live-dot").First()["title"] == "No data, so it counts as off.");
		run.Move("left", InputAbstractions.Axis.Slider1, 1.0);
		run.Enter("landing");
		await page.UntilAsync(() => Lit() == "0101");

		string Lit() => string.Concat(page.All(".term .live-dot").Select(static dot => dot["class"]!.Contains("lit", StringComparison.Ordinal) ? '1' : '0'));
	}

	[Fact]
	public async Task EachPart_CanBeChanged()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await page.ChooseAsync($"{Row(0)}-is", "is true");
		await UntilAsync(page, "Gear down and (Brake lever < 0.2 or Landing)");
		await page.ChooseAsync($"{Row()}-of", "Not all of these");
		await UntilAsync(page, "not (Gear down and (Brake lever < 0.2 or Landing))");
		await page.ChooseAsync($"{Row(1, 0)}-sign", ">");
		await page.EnterAsync($"{Row(1, 0)}-number", "0.35");
		await UntilAsync(page, "not (Gear down and (Brake lever > 0.35 or Landing))");

		await page.ClickAsync($"{Row(1, 0)}-other");
		await page.FillAsync("#picker-text", "twist");
		await page.PressAsync("Enter");
		await UntilAsync(page, "not (Gear down and (Brake lever > Twist or Landing))");
		Assert.False(page.Has($"{Row(1, 0)}-number"));
		// The list begins with what is there, and choosing that changes nothing.
		await page.ClickAsync($"{Row(1, 0)}-other");
		await page.PressAsync("Enter");
		await UntilAsync(page, "not (Gear down and (Brake lever > Twist or Landing))");
		await page.ClickAsync($"{Row(1, 0)}-other");
		await page.FillAsync("#picker-text", "a number");
		await page.PressAsync("Enter");
		await UntilAsync(page, "not (Gear down and (Brake lever > 0.5 or Landing))");

		await page.ClickAsync($"{Row(1, 1)}-what");
		await page.FillAsync("#picker-text", "pinky");
		await page.PressAsync("Enter");
		await UntilAsync(page, "not (Gear down and (Brake lever > 0.5 or Pinky))");
		await page.ClickAsync($"{Row(0)}-remove");
		await UntilAsync(page, "not (Brake lever > 0.5 or Pinky)");
		for (var steps = 0; steps < 20 && Text(page) != "not Gear down and (Brake lever < 0.2 or Landing)"; steps++)
		{
			await page.ClickAsync("#undo");
			await page.PassAsync(500);
		}

		Assert.Equal("not Gear down and (Brake lever < 0.2 or Landing)", Text(page));
	}

	[Fact]
	public async Task PartsAndGroups_AreAdded_AndMovedWithTheKeyboard()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await page.ClickAsync($"{Row()}-add");
		// The state itself can't be a part of itself, and the main mode is always active.
		Assert.DoesNotContain(await page.OfferedAsync(""), static text => text.StartsWith("not Gear", StringComparison.Ordinal) || text.StartsWith("Main", StringComparison.Ordinal));
		await page.FillAsync("#picker-text", "twist");
		await page.PressAsync("Enter");
		await UntilAsync(page, "not Gear down and (Brake lever < 0.2 or Landing) and Twist > 0.5");
		await page.ClickAsync($"{Row()}-group");
		await page.FillAsync("#picker-text", "trigger");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Has(Row(3, 0)));
		await page.ClickAsync($"{Row(3)}-add");
		await page.FillAsync("#picker-text", "gimbals fine");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => Text(page).EndsWith(" and Twist > 0.5 and (Left trigger or Gimbals fine)", StringComparison.Ordinal) || Text(page).EndsWith(" and Twist > 0.5 and (Trigger or Gimbals fine)", StringComparison.Ordinal));

		await page.FocusAsync($"{Row(0)}-grip");
		await page.PressAsync("Alt+ArrowDown");
		await page.UntilAsync(() => Text(page).StartsWith("(not Gear down or Brake lever < 0.2 or Landing) and ", StringComparison.Ordinal));
		await page.UntilAsync(() => page.FocusedId == $"{Row(0, 0)}-grip"[1..]);
		Assert.False(page.Has("#history-list"));
		await page.PressAsync("Ctrl+d");
		await page.UntilAsync(() => Text(page).StartsWith("(not Gear down or not Gear down or ", StringComparison.Ordinal));
		await page.PressAsync("Delete");
		await page.UntilAsync(() => Text(page).StartsWith("(not Gear down or Brake lever", StringComparison.Ordinal));
	}

	[Fact]
	public async Task APart_IsDraggedIntoAGroup()
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await PlaceAsync(page);
		await page.PointerAsync(Row(0), "down", 41);
		await page.PointerAsync(Id, "move", 97);
		// Below the group's row.
		await page.PointerAsync(Id, "move", 75);
		Assert.Contains("Move: not Gear down", page.Text($"{Id}-ghost"), StringComparison.Ordinal);
		Assert.Contains("drop below", page.One(Row(1))["class"], StringComparison.Ordinal);
		await page.PointerAsync(Id, "up", 75);
		await UntilAsync(page, "not Gear down or Brake lever < 0.2 or Landing");

		await PlaceAsync(page);
		await page.PointerAsync(Row(0), "down", 41);
		await page.PointerAsync(Id, "move", 97);
		await page.PointerAsync(Id, "move", 75);
		Assert.Contains("into itself", page.Text($"{Id}-ghost"), StringComparison.Ordinal);
		await page.PointerAsync(Id, "up", 75);
		await page.PassAsync(500);
		Assert.Equal("not Gear down or Brake lever < 0.2 or Landing", Text(page));

	}

	[Theory]
	[InlineData(100.0, 0.0, "Brake lever < 0.2 or Landing or not Gear down")]
	[InlineData(20.0, -16.0, "(Brake lever < 0.2 or Landing) and not Gear down")]
	public async Task BelowTheLastPartOfAGroup_ThePlaceOfThePointerChoosesTheLevel(double x, double line, string expected)
	{
		var (page, _) = await OpenAsync();
		await using var closes = page;
		await PlaceAsync(page);
		await page.PointerAsync(Row(0), "down", 41, x: x);
		await page.PointerAsync(Id, "move", 97, x: x);
		await page.PointerAsync(Id, "move", 145, x: x);
		Assert.Contains("drop below", page.One(Row(1, 1))["class"], StringComparison.Ordinal);
		Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"--drop-left: {line:0.#}px"), page.One(Row(1, 1))["style"], StringComparison.Ordinal);
		await page.PointerAsync(Id, "up", 145, x: x);
		await UntilAsync(page, expected);
	}

	/// <summary>Each row is 28 px high, with 2 px between them, and each level starts 16 px further to the right.</summary>
	private static async Task PlaceAsync(EditorPage page)
	{
		var rows = page.All(".term").Select(static row => row["id"]!).ToArray();
		await page.PlaceAsync(Id, 0, rows.Length * 30, 380);
		for (var index = 0; index < rows.Length; index++)
		{
			var path = rows[index][Id.Length..];
			await page.PlaceAsync($"#{rows[index]}", index * 30, 28, 380, path == "all" ? 0.0 : 16.0 * path.Split('-').Length);
		}
	}

	[Fact]
	public async Task AddState_AsksForTheFirstPart()
	{
		var (page, _) = await OpenAsync(computed: "");
		await using var closes = page;
		await page.ClickAsync("#state-add");
		await page.FillAsync("#picker-text", "custom exp");
		await page.PressAsync("Enter");
		Assert.StartsWith("Choose the first part.", page.Question(), StringComparison.Ordinal);
		await page.FillAsync("#picker-text", "pinky");
		await page.PressAsync("Enter");
		await UntilAsync(page, "Pinky");
		Assert.Equal("Pinky", page.One("#state-name")["placeholder"]);
		Assert.Equal(["All", "true"], page.All(".term select").Select(static choice => choice["value"]));
		// Nothing is left of a group without a part, and the outermost one stays.
		await page.ClickAsync(page.One(".term-remove"));
		await page.UntilAsync(() => page.Text(".terms").Contains("Nothing in it yet", StringComparison.Ordinal));
		await page.UntilAsync(() => page.Text(".terms").Contains("has no parts", StringComparison.Ordinal));
	}

	[Fact]
	public async Task AComparison_BecomesARange_AndAComparisonAgain()
	{
		var (page, run) = await OpenAsync();
		await using var closes = page;
		await page.ChooseAsync($"{Row(1, 0)}-sign", "in a range");
		await UntilAsync(page, "not Gear down and (0 ≤ Brake lever < 0.2 or Landing)");
		await page.EnterAsync($"{Row(1, 0)}-lower", "0.1");
		await page.ChooseAsync($"{Row(1, 0)}-lower-sign", "<");
		await page.ChooseAsync($"{Row(1, 0)}-upper-sign", "≤");
		await UntilAsync(page, "not Gear down and (0.1 < Brake lever ≤ 0.2 or Landing)");
		Assert.Contains("0.22", page.One($"{Row(1, 0)}-upper-sign")["title"], StringComparison.Ordinal);
		Assert.Contains("0.08", page.One($"{Row(1, 0)}-lower-sign")["title"], StringComparison.Ordinal);

		await page.ClickAsync($"{Row(1, 0)}-upper-other");
		await page.FillAsync("#picker-text", "twist");
		await page.PressAsync("Enter");
		await UntilAsync(page, "not Gear down and (0.1 < Brake lever ≤ Twist or Landing)");
		await page.ClickAsync($"{Row(1, 0)}-upper-other");
		await page.FillAsync("#picker-text", "a number");
		await page.PressAsync("Enter");
		await UntilAsync(page, "not Gear down and (0.1 < Brake lever ≤ 1 or Landing)");

		await page.EnterAsync($"{Row(1, 0)}-upper", "0.05");
		await page.UntilAsync(() => page.Has($"{Row(1, 0)}-swap"));
		await page.ClickAsync($"{Row(1, 0)}-swap");
		await UntilAsync(page, "not Gear down and (0.05 < Brake lever ≤ 0.1 or Landing)");
		await page.UntilAsync(() => !page.Has(".term-problem"));

		await page.ChooseAsync($"{Row(1, 0)}-lower-sign", "no lower limit");
		await UntilAsync(page, "not Gear down and (Brake lever ≤ 0.1 or Landing)");
	}

	[Fact]
	public async Task AProblemOfAPart_StandsBelowIt()
	{
		var (page, _) = await OpenAsync(Ready.Replace("\"landing\"", "\"gone\"", StringComparison.Ordinal));
		await using var closes = page;
		await page.UntilAsync(() => page.All(".term-problem").Count == 1);
		Assert.Contains("Missing mode", page.Text(Row(1, 1)), StringComparison.Ordinal);
		Assert.Contains("missing", page.One($"{Row(1, 1)}-what")["class"], StringComparison.Ordinal);
		Assert.False(page.Has(".state-problem"));
	}
}
