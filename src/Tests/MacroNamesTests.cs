using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>A macro can have a name of its own, which then comes before what it does. No other kind of route can.</summary>
public sealed class MacroNamesTests
{
	private const string Button = """ "source": { "kind": "button", "device": "stick", "button": 1 } """;
	private const string Axis = """ "source": { "kind": "axis", "device": "stick", "axis": "x" } """;
	private const string X = """{ "output": "vjoy", "axis": "x" }""";
	private const string Y = """{ "output": "vjoy", "axis": "y" }""";
	private const string Gimbals = "Hold for gimbals";

	private const string OnPress = """[ { "kind": "release", "output": "vjoy", "button": 1 }, { "kind": "press", "output": "vjoy", "button": 2 }, { "kind": "wait", "durationMs": 15 }, { "kind": "release", "output": "vjoy", "button": 2 } ]""";

	private static string Macro(string? name = null, string id = "gimbals") =>
		$$"""{ "kind": "macro", "id": "{{id}}", {{(name is null ? null : $"\"name\": \"{name}\", ")}}"layer": "main", {{Button}}, "onPress": {{OnPress}}, "onRelease": [ { "kind": "pressKey", "key": "F9" } ] }""";

	/// <summary>With names for button 1 of the stick, and for the buttons 1 and 2 of the output.</summary>
	private static ProfileDocument Profile(params string[] routes) => ProfileJson.Parse(Json(string.Join(",", routes))
		.Replace("\"name\": \"Right stick\",", """ "name": "Right stick", "buttons": { "1": { "name": "Trigger" } }, """)
		.Replace("\"buttonCount\": 16,", """ "name": "Game", "buttonCount": 16, "buttonNames": { "1": "Fire", "2": "Group 2" }, """));

	private static RouteDto Route(ProfileDocument document) => Assert.Single(document.Routes!.Value);

	public static TheoryData<string> Kinds =>
	[
		$$"""{ "kind": "button", {{Button}}, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } """,
		$$"""{ "kind": "axis", {{Axis}}, "target": {{X}} """,
		$$"""{ "kind": "zones", {{Axis}}, "zones": [] """,
		$$"""{ "kind": "axisToMouse", {{Axis}}, "direction": "x" """,
		$$"""{ "kind": "axisToScroll", {{Axis}}, "axis": "vertical" """,
		$$"""{ "kind": "macro", {{Button}} """,
		$$"""{ "kind": "mergedAxis", "first": { {{Axis}} }, "second": { {{Axis}} }, "target": {{X}} """,
		$$"""{ "kind": "fineAxis", {{Axis}}, "coarse": {{X}}, "fine": {{Y}}, "fineScale": 0.5 """,
		$$"""{ "kind": "absoluteRelative", {{Axis}}, "increase": {{X}}, "decrease": {{Y}} """,
		"""{ "kind": "unsupported", "description": "x" """,
	];

	[Theory]
	[MemberData(nameof(Kinds))]
	public void EveryKind_LoadsWithAName_AndOnlyAMacroKeepsIt(string start)
	{
		string With(string more) => $"{start}, \"id\": \"a\", \"layer\": \"main\"{more} }}";
		var (plain, named) = (Profile(With("")), Profile(With(", \"name\": \"Old name\"")));

		if (Route(named) is MacroRouteDto macro)
		{
			Assert.Equal("Old name", macro.Name);
			Assert.Contains("\"Old name\"", ProfileJson.Write(named), StringComparison.Ordinal);
			Assert.Null(((MacroRouteDto)Route(plain)).Name);
		}
		else
		{
			Assert.Equal(ProfileJson.Write(plain), ProfileJson.Write(named));
		}
	}

	[Theory]
	[InlineData("")]
	[InlineData("   ")]
	public void ANameOfSpaces_IsNone(string name)
	{
		var document = Profile(Macro(name));
		Assert.Null(((MacroRouteDto)Route(document)).Name);
		Assert.Equal(ProfileJson.Write(Profile(Macro())), ProfileJson.Write(document));
	}

	[Fact]
	public void TwoOfTheSameName_AreNoProblem() => Assert.Empty(ProfileValidator.Validate(LoadedProfile.FromDocument(
		Profile(Macro(Gimbals), Macro(Gimbals, "other").Replace("\"button\": 1 } ,", "\"button\": 3 } ,")))));

	[Fact]
	public void ItIsCalledByItsName_AndWithoutOneAsBefore()
	{
		var (named, plain) = (Profile(Macro(Gimbals)), Profile(Macro()));

		Assert.Equal((Gimbals, "Trigger → Hold for gimbals, Main"), (new RouteText(named).Name(Route(named)), new RouteText(named).Title(Route(named))));
		Assert.Equal(("Trigger", "Trigger → 3 steps, Main"), (new RouteText(plain).Name(Route(plain)), new RouteText(plain).Title(Route(plain))));
		Assert.Equal("3 steps", new RouteText(named).Line(Route(named)).Output.Origin);
	}

	[Fact]
	public void Renaming_ChangesOnlyIt()
	{
		var plain = Profile(Macro(), Macro(id: "other"));
		var rename = new RouteText(plain).Line(plain.Routes!.Value[0]).Output.Rename!;

		var named = rename(plain, $" {Gimbals} ");
		Assert.Equal([Gimbals, null], named.Routes!.Value.Cast<MacroRouteDto>().Select(static route => route.Name));
		Assert.Equal(ProfileJson.Write(plain), ProfileJson.Write(rename(named, " ")));
	}

	[Fact]
	public void TheList_HasTheStepsBehindTheName()
	{
		RouteRowView Row(string route) => Assert.Single(new RouteRowsBuilder().Build(new("a", 1, Profile(route))));

		Assert.Equal((Gimbals, "3 steps"), (Row(Macro(Gimbals)).Output, Row(Macro(Gimbals)).Steps));
		Assert.Equal(("3 steps", null), (Row(Macro()).Output, Row(Macro()).Steps));
	}

	[Fact]
	public void TheCard_HasEveryOutputOfItsSteps()
	{
		var work = new Workspace("a", 1, Profile(Macro(Gimbals)));
		var end = Assert.Single(new RouteText(work.Document).Outputs(Route(work.Document)));

		var card = Assert.Single(CardFacts.Of(work, new CardSubject.Control(end)));

		Assert.Equal(Gimbals, card.Name);
		Assert.Equal(["On press: release Fire, tap Group 2", "On release: press F9 key"], card.Lines.Select(static line => $"{line.Label}: {line.Text}"));
		Assert.Equal(["Fire", "Group 2", "F9 key"], card.Lines.SelectMany(static line => line.Words).Where(static word => word.Go is not null).Select(static word => word.Text));
		Assert.Equal(("gimbals", CardField.RouteName), (card.Rename!.Place.Route, card.Rename.Field));
		Assert.Equal("gimbals", CardFacts.PlaceOf(work, new CardSubject.Control(end))?.Route);
	}

	[Fact]
	public void InputsAndOutputs_AreUsedByItsName()
	{
		var work = new Workspace("a", 1, Profile(Macro(Gimbals)));
		var line = ControlsModel.Inputs(work).SelectMany(static group => group.Lines).Single(static line => line.End.Name == "Trigger");

		Assert.Equal(Gimbals, line.Use);
		Assert.Equal(["Main: Hold for gimbals"], ControlsModel.Uses(work, ControlsModel.DeviceGroup("stick"), line.Origin).Select(static use => use.Text));
		Assert.Equal(["Main: Hold for gimbals, from Trigger"], ControlsModel.OutputUses(work, ControlsModel.DeviceGroup("vjoy"), "Button 1").Select(static use => use.Text));
	}

	[Fact]
	public void TheSearch_FindsItByItsNameFirst_AndByItsOutputs()
	{
		var items = SearchItems.Of(new("a", 1, Profile(Macro(Gimbals), Macro(id: "other"))));
		(string, string)[] Found(string query) =>
			[..SearchItems.Find(items, SearchGroup.Macros, query).Select(static hit => (hit.Item.Title, hit.Detail))];

		Assert.Equal([(Gimbals, "macro, from Trigger, Main")], Found("gimbals"));
		Assert.Equal([(Gimbals, "macro with Group 2, from Trigger, Main"), ("Trigger", "macro with Group 2, Main")], Found("group 2"));
		Assert.Equal([("Trigger", "macro, Main"), (Gimbals, "macro, from Trigger, Main")], Found("trigger"));
	}

	[Fact]
	public void WhatMacrosCanHold_AreTheNamedButtons_AndWhatTheirStepsPress() =>
		Assert.Equal(["Button 3", "F9 key", "Fire", "Group 2"], new RouteText(Profile(Macro().Replace("\"press\", \"output\": \"vjoy\", \"button\": 2", "\"press\", \"output\": \"vjoy\", \"button\": 3"))).HeldNames());

	[Fact]
	public void TheSearchForAnOutput_HasTheMacroBeforeTheActionsOnItsSteps()
	{
		static SearchItem Action(string title, string about) => new(SearchGroup.Actions, title, about) { Also = $"{title} {about}", IsHere = true };
		SearchItem[] items =
		[
			Action("Remove step", "On press, step 2: Tap Group 2"),
			..SearchItems.Of(new("a", 1, Profile(Macro(Gimbals)))),
			Action("Go to output Group 2", ""),
		];

		Assert.Equal(["Group 2", "Go to output Group 2", Gimbals, "Remove step"], SearchItems.Find(items, SearchGroup.All, "group 2").Select(static hit => hit.Item.Title));
	}

	[Fact]
	public void AComparison_SaysTheName_AndIsCalledByTheNewerOne()
	{
		static string[] Lines(ProfileDocument before, ProfileDocument after) =>
		[
			..VersionChanges.Compare(new("a", 1, after), before, after).SelectMany(static item => item.Settings.Select(setting => $"{item.Name} | {setting.Name}: {setting.Before} → {setting.After}")),
		];

		Assert.Equal(["Trigger → Hold for gimbals, Main | Name: not named → Hold for gimbals"], Lines(Profile(Macro()), Profile(Macro(Gimbals))));
		Assert.Equal(["Trigger → Zoom, Main | Name: Hold for gimbals → Zoom"], Lines(Profile(Macro(Gimbals)), Profile(Macro("Zoom"))));
		Assert.Equal(["Trigger → 3 steps, Main | Name: Hold for gimbals → not named"], Lines(Profile(Macro(Gimbals)), Profile(Macro())));
	}

	[Fact]
	public void AProblem_SaysTheInputToo()
	{
		var problem = new ProfileProblem { Severity = ProblemSeverity.Warning, Code = "x", Path = "routes[0]", Message = "The route 'gimbals' is odd." };
		var (named, plain) = (new Workspace("a", 1, Profile(Macro(Gimbals))), new Workspace("a", 1, Profile(Macro())));

		Assert.Equal("The route “Trigger → Hold for gimbals” is odd.", ProblemText.Message(named, problem));
		Assert.Equal("The route “Trigger” is odd.", ProblemText.Message(plain, problem));
	}
}