using System.Text.Json.Nodes;
using SharpSticks.App;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.EditorPages.EditorProfiles;

namespace SharpSticks.Tests.EditorPages;

/// <summary>Settings that are set once, on the page: what a field that follows them shows, and where they are changed.</summary>
public sealed class SharedSettingsPageTests : IDisposable
{
	/// <summary>A made up extension with a state that uses the times of taps, and one that has settings of its own.</summary>
	internal const string Kinds =
		"""
		{ "type": "demo.tapped", "category": "source", "output": "button", "package": "Demo.Taps", "label": "Tapped", "properties": [
			{ "name": "within", "value": "duration", "holds": "number", "required": false, "nullable": true, "default": null, "label": "Within", "settingsFrom": "times", "inPlaceOf": "longestMs" },
			{ "name": "pulse", "value": "duration", "holds": "number", "required": false, "nullable": true, "default": null, "label": "Sent for", "settingsFrom": "times", "inPlaceOf": "pulseMs" },
			{ "name": "times", "value": "sharedSettings", "sharedSettings": "tapTimes", "required": false, "nullable": true, "default": null, "label": "Times" } ] },
		{ "type": "demo.pace", "category": "sharedSettings", "package": "Demo.Taps", "label": "Pace", "description": "How fast it goes.", "properties": [
			{ "name": "share", "value": "ratio", "required": false, "default": 0.5, "min": 0, "max": 1, "label": "Share" },
			{ "name": "name", "value": "text", "required": false, "default": "calm", "label": "Name" } ] }
		""";

	internal const string Extensions = """ "packages": [{ "package": "Demo.Taps", "version": "1.0.0" }] """;

	private const string Within = ".custom-setting[data-setting=within] input[type=number]";
	private const string WithinLabel = ".custom-setting[data-setting=within] label";
	private const string WithinNote = ".custom-setting[data-setting=within] .shared-note";
	private const string Times = ".custom-setting[data-setting=times] select";
	private const string ProfileLine = "#custom-defaults-profile-tapTimes";
	private const string Longest = ".defaults-fields [data-setting=longestMs] input[type=number]";

	private readonly string _Home = Directory.CreateTempSubdirectory("sharpsticks page defaults").FullName;
	private readonly DefaultsStore _Pc;

	public SharedSettingsPageTests() => _Pc = new(Path.Combine(_Home, "library.defaults.json"));
	public void Dispose() => Directory.Delete(_Home, recursive: true);

	private static string Taps(double longest) => FormattableString.Invariant($$"""[{ "type": "tapTimes", "values": { "longestMs": {{longest}} } }]""");

	private static string Layers(string gimbals = "", string fine = "") =>
		$$""" "layers": [{ "id": "main" }, { "id": "gimbals", "name": "Gimbals"{{(gimbals == "" ? "" : ", \"defaults\": " + gimbals)}} }, { "id": "gimbals-fine", "name": "Gimbals fine", "base": "gimbals"{{(fine == "" ? "" : ", \"defaults\": " + fine)}} }, { "id": "landing", "name": "Landing" }] """;

	private const string Quick = """ "namedSettings": { "quick": { "type": "tapTimes", "name": "Quick", "values": { "longestMs": 120 } } } """;

	private static ProfileDocument Profile(string settings = "", string parts = "") =>
		Change("Taps", $$""" "computed": { "tapped": { "name": "Tapped once", "type": "demo.tapped", "package": "Demo.Taps", "settings": { {{settings}} } } }{{(parts == "" ? "" : "," + parts)}} """);

	private async Task<EditorPage> OpenAsync(ProfileDocument profile, Action<EditorHost>? prepare = null)
	{
		var host = new EditorHost(Kinds, Extensions, [profile]);
		host.Services = host.Services with { Defaults = _Pc };
		prepare?.Invoke(host);
		return await EditorPage.OpenAsync(host);
	}

	private async Task<EditorPage> OpenStateAsync(ProfileDocument profile, string mode = "main", Action<EditorHost>? prepare = null)
	{
		var page = await OpenAsync(profile, prepare);
		await ShowStateAsync(page, mode);
		return page;
	}

	private static async Task ShowStateAsync(EditorPage page, string mode = "main")
	{
		await page.ClickAsync($"[data-mode={mode}]");
		await page.ClickAsync("#tab-states");
		await page.ClickAsync("main [data-control=TAPPED]");
		await page.UntilAsync(() => page.Has(Within));
	}

	private void SetForThisPc(double longest) => _Pc.Change(all => all.With("tapTimes", null, "longestMs", JsonValue.Create(longest)));

	private double? OfThisPc => _Pc.Read().Find("tapTimes", null)?.Values?["longestMs"]?.GetValue<double>();

	private static JsonNode? Own(EditorPage page, string setting = "within") => page.Host.Edited("taps").Computed!["tapped"].Settings?[setting];
	private static double? Longest_(JsonObject? values) => values?["longestMs"]?.GetValue<double>();
	private static double? OfProfile(EditorPage page) => Longest_(page.Host.Edited("taps").Defaults is [var one, ..] ? one.Values : null);
	private static double? OfMode(EditorPage page, string mode) => Longest_(page.Host.Edited("taps").Layers!.Value.Single(layer => layer.Id == mode).Defaults is [var one, ..] ? one.Values : null);

	/// <summary>What a field shows without an own value, and where it says that is from.</summary>
	private static (string? Value, string From) Shown(EditorPage page) => (page.One(Within)["placeholder"], page.One($"{WithinNote} > button").Text);

	private static PageElement Found(EditorPage page, string title)
	{
		var rows = page.All("#search-list .row");
		return rows.FirstOrDefault(row => row.Text.StartsWith(title, StringComparison.Ordinal)) ?? throw new Xunit.Sdk.XunitException(string.Join("\n", rows.Select(static row => row.Text)));
	}

	// ---- The field -------------------------------------------------------------------------------

	[Theory]
	[InlineData(true, true, true, true, "180", "from Gimbals fine")]
	[InlineData(false, true, true, true, "200", "from Gimbals")]
	[InlineData(false, false, true, true, "250", "from this profile")]
	[InlineData(false, false, false, true, "400", "from all profiles")]
	[InlineData(false, false, false, false, "300", "usual")]
	public async Task AFieldWithoutAnOwnValue_ShowsTheOneThatCounts(bool isInMode, bool isInBase, bool isInProfile, bool isOnPc, string value, string from)
	{
		if (isOnPc)
		{
			SetForThisPc(400);
		}

		await using var page = await OpenStateAsync(Profile(parts: Layers(isInBase ? Taps(200) : "", isInMode ? Taps(180) : "") + (isInProfile ? $", \"defaults\": {Taps(250)}" : "")), "gimbals-fine");
		await page.UntilAsync(() => Shown(page) == (value, from));
		Assert.Equal("", page.One(Within).Value);
	}

	[Fact]
	public async Task WhatIsTyped_CountsOnlyHere_AlsoIfItIsTheSame_AndTheCrossGoesBack()
	{
		await using var page = await OpenStateAsync(Profile(parts: $"\"defaults\": {Taps(250)}"));
		Assert.False(page.Has($"{WithinNote} [data-menu=setting-back]"));

		await page.EnterAsync(Within, "250");
		await page.UntilAsync(() => Own(page)?.GetValue<double>() == 250.0);
		Assert.Equal("only here", Shown(page).From);

		await page.ClickAsync($"{WithinNote} [data-menu=setting-back]");
		await page.UntilAsync(() => Own(page) is null);
		Assert.Equal(("250", "from this profile"), Shown(page));
		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Own(page)?.GetValue<double>() == 250.0);

		// An empty field follows too.
		await page.EnterAsync(Within, "");
		await page.UntilAsync(() => Own(page) is null);
	}

	[Fact]
	public async Task TheOrigin_LeadsToWhereTheValueIsSet()
	{
		await using var page = await OpenStateAsync(Profile(parts: $"\"defaults\": {Taps(250)}"));
		await page.ClickAsync($"{WithinNote} > button");
		await page.UntilAsync(() => page.Has(Longest));
		Assert.Equal("250", page.One(Longest).Value);
		Assert.Equal(page.One(ProfileLine).Id, page.FocusedId);
	}

	[Fact]
	public async Task TheOriginFromAllProfiles_LeadsToTheSettingsOfTheApp()
	{
		SetForThisPc(400);
		await using var page = await OpenStateAsync(Profile());
		await page.UntilAsync(() => Shown(page) == ("400", "from all profiles"));
		await page.ClickAsync($"{WithinNote} > button");
		await page.UntilAsync(() => page.Has($"#settings-defaults {Longest}"));
		Assert.Equal("400", page.One($"#settings-defaults {Longest}").Value);
	}

	// ---- The right click -------------------------------------------------------------------------

	[Fact]
	public async Task TheRightClick_MovesTheValueToTheProfile_InOneStep()
	{
		await using var page = await OpenStateAsync(Profile("\"within\": 220, \"pulse\": 70"));
		Assert.Equal(["Use for the whole profile", "Use for all profiles", "/ Go back to 300 ms as usual"], await page.MenuAsync(WithinLabel));

		await page.ChooseInMenuAsync("Use for the whole profile");
		await page.UntilAsync(() => (Own(page)?.ToString(), OfProfile(page)) == (null, 220.0));
		Assert.Equal(("220", "from this profile"), Shown(page));
		// Only this value, and not that of the field beside it.
		Assert.Equal(70.0, Own(page, "pulse")!.GetValue<double>());

		await page.ClickAsync("#undo");
		await page.UntilAsync(() => (Own(page)?.ToString(), OfProfile(page)) == ("220", null));
	}

	/// <summary>In the field itself the browser has the better menu, with Paste in it.</summary>
	[Fact]
	public async Task TheMenu_IsThatOfTheLabelAndTheOrigin_AndOpensWithAClickOnOnlyHere()
	{
		await using var page = await OpenStateAsync(Profile("\"within\": 220"));
		Assert.Empty(await page.MenuAsync(Within));
		string[] entries = ["Use for the whole profile", "Use for all profiles", "/ Go back to 300 ms as usual"];
		Assert.Equal(entries, await page.MenuAsync($"{WithinNote} > button"));
		await page.PressAsync("Escape");

		await page.ClickAsync($"{WithinNote} > button");
		await page.UntilAsync(() => page.Menu.Length == 3);
		Assert.Equal(entries, page.Menu);
		await page.ChooseInMenuAsync("Use for the whole profile");
		await page.UntilAsync(() => (Own(page)?.ToString(), OfProfile(page)) == (null, 220.0));
	}

	/// <summary>What counts for all profiles isn't in this one, so undo can't take it back.</summary>
	[Fact]
	public async Task AfterUndo_ItSaysThatTheValueForAllProfilesIsStillThere()
	{
		await using var page = await OpenStateAsync(Profile("\"within\": 220"));
		await page.MenuAsync(WithinLabel);
		await page.ChooseInMenuAsync("Use for all profiles");
		await page.UntilAsync(() => Shown(page) == ("220", "from all profiles"));
		Assert.DoesNotContain("is still", page.Text("#frame"), StringComparison.Ordinal);

		await page.ClickAsync("#undo");
		await page.UntilAsync(() => Own(page)?.ToString() == "220");
		await page.UntilAsync(() => page.Text("#frame").Contains("The value for all profiles is still 220 ms.", StringComparison.Ordinal));
	}

	[Fact]
	public async Task InAMode_ItCanGoToTheMode()
	{
		await using var page = await OpenStateAsync(Profile("\"within\": 220", $"{Layers()}, \"defaults\": {Taps(250)}"), "gimbals");
		Assert.Equal(["Use for the whole mode Gimbals", "Use for the whole profile", "Use for all profiles", "/ Go back to 250 ms, from this profile"], await page.MenuAsync(WithinLabel));
		await page.ChooseInMenuAsync("Use for the whole mode Gimbals");
		await page.UntilAsync(() => (Own(page)?.ToString(), OfMode(page, "gimbals"), OfProfile(page)) == (null, 220.0, 250.0));
		Assert.Equal(("220", "from Gimbals"), Shown(page));
	}

	/// <summary>Otherwise this place would get the value of the mode, which nobody asked for.</summary>
	[Fact]
	public async Task WhereSomethingNearerCounts_TheValueAlsoStaysHere()
	{
		await using var page = await OpenStateAsync(Profile("\"within\": 220", Layers(Taps(180))), "gimbals");
		await page.MenuAsync(WithinLabel);
		await page.ChooseInMenuAsync("Use for the whole profile");
		await page.UntilAsync(() => (Own(page)?.ToString(), OfProfile(page)) == ("220", 220.0));
		Assert.Contains("It also stays here", page.Text("#frame"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task ItCanGoToAllProfiles()
	{
		await using var page = await OpenStateAsync(Profile("\"within\": 220"));
		await page.MenuAsync(WithinLabel);
		await page.ChooseInMenuAsync("Use for all profiles");
		await page.UntilAsync(() => Shown(page) == ("220", "from all profiles"));
		await page.UntilAsync(() => (OfThisPc, Own(page)?.ToString()) == (220.0, null));
	}

	[Fact]
	public async Task WithoutAnOwnValue_NothingCanBeMoved()
	{
		await using var page = await OpenStateAsync(Profile());
		Assert.All(await page.MenuAsync(WithinLabel), static entry => Assert.Contains("it has no value of its own here", entry, StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	public async Task TheSearch_HasTheSame()
	{
		await using var page = await OpenStateAsync(Profile("\"within\": 220"));
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("use this longest tap");
		await page.ClickAsync(Found(page, "Use this longest tap for the whole profile"));
		await page.UntilAsync(() => (Own(page)?.ToString(), OfProfile(page)) == (null, 220.0));
	}

	// ---- Named ones ------------------------------------------------------------------------------

	[Fact]
	public async Task NamedOnes_CountBeforeTheMode_AndAreChosenByTheirName()
	{
		await using var page = await OpenStateAsync(Profile(parts: $"{Quick}, {Layers(Taps(180))}"), "gimbals");
		Assert.Equal(["The defaults", "Quick", "New…"], page.All($"{Times} option").Select(static option => option.Text));
		await page.ChooseAsync(Times, "Quick");
		await page.UntilAsync(() => Own(page, "times")?.GetValue<string>() == "quick");
		Assert.Equal(("120", "from Quick"), Shown(page));

		await page.ChooseAsync(Times, "The defaults");
		await page.UntilAsync(() => Own(page, "times") is null);
		Assert.Equal(("180", "from Gimbals"), Shown(page));
	}

	[Fact]
	public async Task NewOnes_TakeTheValuesOfThePlace_InOneStep()
	{
		await using var page = await OpenStateAsync(Profile("\"within\": 220"));
		await page.ChooseAsync(Times, "New…");
		await page.UntilAsync(() => page.FocusedId?.EndsWith("-name", StringComparison.Ordinal) == true);
		await page.TypeAsync("Fast ones");
		await page.PressAsync("Enter");

		await page.UntilAsync(() => page.Host.Edited("taps").NamedSettings is not null);
		var (id, named) = Assert.Single(page.Host.Edited("taps").NamedSettings!);
		Assert.Equal(("Fast ones", "tapTimes", 220.0), (named.Name, named.Type, Longest_(named.Values)));
		await page.UntilAsync(() => (Own(page)?.ToString(), Own(page, "times")?.GetValue<string>()) == (null, id));
		Assert.Equal(("220", "from Fast ones"), Shown(page));

		await page.ClickAsync("#undo");
		await page.UntilAsync(() => page.Host.Edited("taps").NamedSettings is null);
		await page.UntilAsync(() => Own(page)?.ToString() == "220");
	}

	[Fact]
	public async Task NewOnes_BeginWithTheChosenOnes()
	{
		await using var page = await OpenStateAsync(Profile("\"times\": \"quick\", \"pulse\": 70", Quick));
		await page.ChooseAsync(Times, "New…");
		await page.UntilAsync(() => page.FocusedId?.EndsWith("-name", StringComparison.Ordinal) == true);
		Assert.Equal("Add", page.Text(".new-named .b"));
		await page.TypeAsync("Quicker");
		await page.PressAsync("Enter");
		await page.UntilAsync(() => page.Host.Edited("taps").NamedSettings!.Count == 2);
		var made = page.Host.Edited("taps").NamedSettings!.Single(static named => named.Key != "quick").Value.Values!;
		Assert.Equal((120.0, 70.0), (Longest_(made), made["pulseMs"]!.GetValue<double>()));
	}

	/// <summary>The extension has it below its times.</summary>
	[Fact]
	public async Task TheChoice_IsAboveTheValuesThatItDecidesAbout()
	{
		await using var page = await OpenStateAsync(Profile());
		Assert.Equal(["times", "within", "pulse"], page.All(".custom-form .custom-setting").Select(static setting => setting["data-setting"]!));
	}

	[Fact]
	public async Task Esc_LeavesTheChoiceAsItWas()
	{
		await using var page = await OpenStateAsync(Profile());
		await page.ChooseAsync(Times, "New…");
		await page.UntilAsync(() => page.FocusedId?.EndsWith("-name", StringComparison.Ordinal) == true);
		await page.PressAsync("Escape");
		Assert.True(page.Has(Times));
		await page.UntilAsync(() => page.Host.Edited("taps").NamedSettings is null);
	}

	// ---- Defaults --------------------------------------------------------------------------------

	private async Task<EditorPage> OpenDefaultsAsync(ProfileDocument profile, Action<EditorHost>? prepare = null)
	{
		var page = await OpenAsync(profile, prepare);
		await page.ClickAsync("#tab-profile");
		return page;
	}

	[Fact]
	public async Task OnlyWhatIsUsed_IsListed_WithWhatIsNotUsual()
	{
		await using var page = await OpenDefaultsAsync(Profile(parts: "\"defaults\": [{ \"type\": \"tapTimes\", \"values\": { \"longestMs\": 250, \"pulseMs\": 80 } }]"));
		var line = page.One(Assert.Single(page.All("#pf-defaults .def-line")).Id is { } id ? $"#{id}" : ProfileLine);
		Assert.Contains("Taps", line.Text, StringComparison.Ordinal);
		Assert.Contains("longest tap 250 ms, pulse 80 ms", line.Text, StringComparison.Ordinal);
		Assert.Contains("1 place follows it", line.Text, StringComparison.Ordinal);

		await using var without = await OpenDefaultsAsync(Flight);
		Assert.False(without.Has("#pf-defaults"));
	}

	[Fact]
	public async Task AValueForTheProfile_IsChangedThere_AndGoneWithTheCross()
	{
		await using var page = await OpenDefaultsAsync(Profile());
		Assert.Contains("usual values", page.Text(ProfileLine), StringComparison.Ordinal);
		await page.ClickAsync(ProfileLine);
		Assert.Equal(("", "300"), (page.One(Longest).Value, page.One(Longest)["placeholder"]));

		// Also the usual one: it counts over what is set for all profiles.
		await page.EnterAsync(Longest, "300");
		await page.UntilAsync(() => OfProfile(page) == 300.0);
		await page.ClickAsync(".defaults-fields [data-setting=longestMs] [data-menu=setting-back]");
		await page.UntilAsync(() => page.Host.Edited("taps").Defaults is null);

		// It stays closed when it was closed.
		await page.ClickAsync(ProfileLine);
		Assert.False(page.Has(Longest));
	}

	[Fact]
	public async Task NamedOnes_AreBelow_AndOnlyGoneIfNothingUsesThem()
	{
		await using var page = await OpenDefaultsAsync(Profile("\"times\": \"quick\"", Quick));
		await page.ClickAsync(ProfileLine);
		var line = page.One("[data-named=quick] .def-line");
		Assert.Contains("longest tap 120 ms", line.Text, StringComparison.Ordinal);
		Assert.Contains("1 place uses it", line.Text, StringComparison.Ordinal);
		await page.ClickAsync(line);
		Assert.True(page.One("[data-named=quick] [id$=-remove]").IsDisabled);
		await page.EnterAsync("[data-named=quick] .def-name input", "Very quick");
		await page.EnterAsync($"[data-named=quick] {Longest}", "90");
		await page.UntilAsync(() => page.Host.Edited("taps").NamedSettings!["quick"] is var quick && (quick.Name, Longest_(quick.Values)) == ("Very quick", 90.0));

		await page.ClickAsync("[id$=-add].def-add");
		await page.UntilAsync(() => page.Host.Edited("taps").NamedSettings!.Count == 2);
		var added = page.Host.Edited("taps").NamedSettings!.Keys.Single(static id => id != "quick");
		await page.ClickAsync($"[data-named={added}] [id$=-remove]");
		await page.UntilAsync(() => page.Host.Edited("taps").NamedSettings!.Count == 1);
	}

	[Fact]
	public async Task AMode_ShowsOnlyWhatItChanges_AndCanGetMore()
	{
		await using var page = await OpenAsync(Profile(parts: $"{Layers()}, \"defaults\": {Taps(250)}"));
		Assert.False(page.Has("#mode-default-add"));
		await page.ClickAsync("[data-mode=gimbals]");
		Assert.False(page.Has(".mode-defaults"));
		Assert.Equal("Add…", page.Text("#mode-default-add"));
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("change a default for mode gim");
		Found(page, "Change a default for mode Gimbals");
		await page.PressAsync("Escape");

		await page.ClickAsync("#mode-default-add");
		var rows = page.All("#pick-list .pick-row");
		Assert.Contains("now 250 ms, from this profile", rows.Single(static row => row.Text.Contains("Longest tap", StringComparison.Ordinal)).Text, StringComparison.Ordinal);
		await page.ClickAsync(rows.Single(static row => row.Text.Contains("Longest tap", StringComparison.Ordinal)));
		await page.UntilAsync(() => OfMode(page, "gimbals") == 250.0);

		await page.EnterAsync($".mode-defaults {Longest}", "180");
		await page.UntilAsync(() => OfMode(page, "gimbals") == 180.0);
		Assert.Single(page.All(".mode-defaults .custom-setting"));
		await page.ClickAsync(".mode-defaults [data-menu=setting-back]");
		await page.UntilAsync(() => page.Host.Edited("taps").Layers!.Value.Single(static layer => layer.Id == "gimbals").Defaults is null);
		Assert.False(page.Has(".mode-defaults"));
	}

	[Fact]
	public async Task ForAllProfiles_ItCounts_WhenTheFieldIsLeft()
	{
		await using var page = await OpenAsync(Profile());
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("settings: defaults for all");
		await page.ClickAsync(page.All("#search-list .row").First(static row => row.Text.StartsWith("Settings: defaults for all profiles", StringComparison.Ordinal)));
		await page.ClickAsync("#custom-defaults-pc-tapTimes");
		await page.FillAsync($"#settings-defaults {Longest}", "410");
		Assert.Null(OfThisPc);
		await page.EnterAsync($"#settings-defaults {Longest}", "420");
		await page.UntilAsync(() => OfThisPc == 420.0);

		// Another window, or somebody with a text editor.
		SetForThisPc(430);
		page.Host.Tell($$"""{ "type": "defaults.changed", "defaults": {{DefaultsFile.ToJson(_Pc.Read())}} }""");
		await page.UntilAsync(() => page.One($"#settings-defaults {Longest}").Value == "430");
	}

	[Fact]
	public async Task AFileThatCantBeRead_IsSaid_AndNotChanged()
	{
		var file = Path.Combine(_Home, "library.defaults.json");
		await File.WriteAllTextAsync(file, "{ nonsense", TestContext.Current.CancellationToken);
		await using var page = await OpenStateAsync(Profile("\"within\": 220"));
		await page.UntilAsync(() => !page.Has("[data-menu=setting-pc]"));
		await page.PressAsync("Ctrl+k");
		await page.TypeAsync("settings: defaults for all");
		await page.ClickAsync(page.All("#search-list .row").First(static row => row.Text.StartsWith("Settings: defaults for all profiles", StringComparison.Ordinal)));
		Assert.NotEqual("", page.Text("#settings-defaults-problem"));
		await page.ClickAsync("#custom-defaults-pc-tapTimes");
		Assert.True(page.One($"#settings-defaults {Longest}").IsDisabled);
		Assert.Equal("{ nonsense", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
	}

	// ---- Cards, problems, comparison, zones ------------------------------------------------------

	[Fact]
	public async Task TheCard_HasTheWholeOrder_AndSaysWhichOneCounts()
	{
		SetForThisPc(400);
		await using var page = await OpenStateAsync(Profile("\"times\": \"quick\"", $"{Quick}, {Layers(Taps(200))}, \"defaults\": {Taps(250)}"), "gimbals-fine");
		await page.UntilAsync(() => page.One(Times).Value == "quick");
		await page.CardAsync($"{WithinNote} > button");
		// The lines of the card are in the order in which they count.
		var last = -1;
		foreach (var part in (string[])["Here", "Quick", "120 ms, counts", "Gimbals fine", "Gimbals", "200 ms", "This profile", "250 ms", "All profiles", "400 ms", "Usual", "300 ms"])
		{
			var at = page.Card.IndexOf(part, last + 1, StringComparison.Ordinal);
			Assert.True(at > last, $"{part} in {page.Card}");
			last = at;
		}

		// The field has another name than what it stands in place of.
		Assert.Contains("Within, in place of Longest tap", page.Card, StringComparison.Ordinal);
	}

	[Fact]
	public async Task TheCountOfPlaces_HasThemInItsCard()
	{
		await using var page = await OpenDefaultsAsync(Profile());
		await page.CardAsync($"{ProfileLine} .right [data-card], {ProfileLine} .right *");
		Assert.Contains("Tapped once", page.Text("#control-card-uses"), StringComparison.Ordinal);
	}

	[Fact]
	public async Task AProblem_LeadsToItsField()
	{
		await using var page = await OpenAsync(Profile(parts: $"\"defaults\": {Taps(-5)}"));
		await page.ClickAsync("#to-fix");
		await page.UntilAsync(() => page.Has(".problem"));
		Assert.Contains("Defaults, taps, longest tap", page.Text("aside"), StringComparison.Ordinal);
		await page.ClickAsync(page.All(".problem")[0]);
		await page.UntilAsync(() => page.Has(Longest));
		Assert.True(page.Has(".defaults-fields [data-setting=longestMs] .custom-problem"));
	}

	[Fact]
	public void AComparison_HasEachValue()
	{
		var before = Profile(parts: $"{Quick}, {Layers()}, \"defaults\": {Taps(250)}");
		var after = Profile(parts: $"{Quick.Replace("120", "90", StringComparison.Ordinal)}, {Layers(Taps(180))}, \"defaults\": [{{ \"type\": \"tapTimes\", \"named\": \"quick\" }}]");
		var lines = VersionChanges.Compare(new("taps", 1, after), before, after).SelectMany(static item => item.Settings.Select(setting => $"{setting.Name}: {setting.Before} → {setting.After}")).ToList();
		Assert.Contains("Taps, longest tap: 250 ms → not set", lines);
		Assert.Contains("Taps, named settings: none → Quick", lines);
		Assert.Contains("Taps, longest tap: not set → 180 ms", lines);
		Assert.Contains("Longest tap: 120 ms → 90 ms", lines);
	}

	[Fact]
	public async Task AZoneThatTaps_FollowsToo()
	{
		await using var page = await EditorPage.OpenAsync(Change("Zones", """ "defaults": [{ "type": "zoneSettings", "values": { "pulseMs": 80 } }] """,
			"""
			{ "kind": "zones", "id": "zones", "layer": "gimbals", "source": { "kind": "axis", "device": "left", "axis": "x" }, "zones": [
			  { "id": "z1", "min": -1, "max": 0, "mode": "pulse", "pulseMs": 120, "target": { "kind": "outputButton", "output": "vjoy", "button": 20 } }, { "id": "z2", "min": 0.5, "max": 1, "mode": "pulse", "target": { "kind": "outputButton", "output": "vjoy", "button": 21 } }] }
			"""));
		await page.ClickAsync("[data-mode=gimbals]");
		await page.ClickAsync("main [data-route=zones]");
		Assert.Equal(("80", "from this profile"), (page.One("#zone-1-tap")["placeholder"], page.Text("#zone-1-tap-from")));
		Assert.Equal(("120", "only here"), (page.One("#zone-0-tap").Value, page.Text("#zone-0-tap-from")));

		await page.MenuAsync("#zone-0-tap-from");
		await page.ChooseInMenuAsync("Use for the whole mode Gimbals");
		await page.UntilAsync(() => page.Host.Edited("zones").Layers!.Value.Single(static layer => layer.Id == "gimbals").Defaults is not null);
		var zones = page.Host.Edited("zones");
		Assert.Equal(120.0, zones.Layers!.Value.Single(static layer => layer.Id == "gimbals").Defaults!.Value[0].Values!["pulseMs"]!.GetValue<double>());
		Assert.All(zones.Routes!.Value.OfType<ZonesRouteDto>().Single().Zones, static zone => Assert.Null(zone.PulseMs));
		Assert.Equal(("120", "from Gimbals"), (page.One("#zone-1-tap")["placeholder"], page.Text("#zone-1-tap-from")));
	}

	// ---- While it runs ---------------------------------------------------------------------------

	[Fact]
	public async Task WhileItRuns_ADefaultCanBeTuned()
	{
		List<string> sent = [];
		var host = new EditorHost(Kinds, Extensions, [Profile()]) { IsRunning = true };
		_ = new LiveRun(host);
		host.Instead = (request, ask) =>
		{
			if (request["type"]!.ToString() == "curve.tune")
			{
				sent.Add(request.ToJsonString());
			}

			return ask();
		};
		await using var page = await EditorPage.OpenAsync(host);
		await page.ClickAsync("#tab-profile");
		await page.ClickAsync(ProfileLine);
		await page.UntilAsync(() => page.Has("#tune-defaults"));
		await page.ClickAsync("#tune-defaults");
		await page.EnterAsync(Longest, "260");
		await page.UntilAsync(() => sent.Any(static request => request.Contains("longestMs", StringComparison.Ordinal) && request.Contains("260", StringComparison.Ordinal)));
	}
}
