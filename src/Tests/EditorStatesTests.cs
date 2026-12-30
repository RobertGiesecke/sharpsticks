using System.Globalization;
using System.Text.Json.Nodes;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;
using Setting = SharpSticks.Profiles.BuiltInSources.Settings;

namespace SharpSticks.Tests;

/// <summary>What the States tab of the editor shows and changes.</summary>
public sealed class EditorStatesTests
{
	private static readonly DeviceAxisSourceDto Twist = new() { Device = "stick", Axis = Axis.Z };
	private static readonly DeviceButtonSourceDto Pinkie = new() { Device = "stick", Button = 5 };

	/// <summary>The stick with a twist and a pinkie. An end is where the twist rests.</summary>
	private static ProfileDocument Profile(NeutralKind? rests = null, string routes = "")
	{
		var document = ProfileJson.Parse(Json(routes));
		var stick = document.Devices!["stick"] with
		{
			Axes = ImmutableSortedDictionary<string, DeviceAxisDto>.Empty.WithComparers(ProfileIds.Comparer)
				.Add("z", new() { Name = "Twist", Neutral = rests is { } kind ? new() { Kind = kind } : null }),
			Buttons = ImmutableSortedDictionary<string, NamedControlDto>.Empty.Add("5", new() { Name = "Pinkie" }),
		};
		return document with { Devices = document.Devices.SetItem("stick", stick) };
	}

	private static string[] Rows(ProfileDocument document) => [..States.All(document).Select(entry => $"{entry.Label}: {States.Name(document, entry.State)}")];

	private static ProfileDocument Change(ProfileDocument document, string id, Func<ComputedSourceDto, ComputedSourceDto> change) => ComputedInputs.Change(document, id, change);

	/// <summary>Without what is said about the programs that start a profile.</summary>
	private static ProfileProblem[] Problems(ProfileDocument document) =>
		[..ProfileValidator.Validate(LoadedProfile.FromDocument(document with { Activation = null }))];

	[Fact]
	public void NewStates_AreNumbered_AndSayWhatTheyAre()
	{
		var document = Profile() with { Activation = new() { Programs = ["InTheBlack.exe", "Other.exe"] } };
		(document, var button) = States.AddButton(document, Pinkie);
		(document, var program) = States.AddProgram(document);
		(document, var zone) = States.AddZone(document, Twist);
		(document, _) = States.CopyZone(document, new(Twist, -1, -0.5, Inverted: true));
		Assert.Equal(["Zone 1: Twist 0.8 to 1", "Zone 2: Twist outside −1 to −0.5", "Program 1: InTheBlack.exe in front", "Button 1: Pinkie switched on"], Rows(document));
		Assert.Empty(Problems(document));

		document = Change(document, button, static state => States.With(state, Setting.How, Setting.Held));
		document = Change(document, program, static state => States.With(state with { Inverted = true }, Setting.When, Setting.Running));
		Assert.Equal(["Program 1: InTheBlack.exe not running", "Button 1: Pinkie held"], Rows(document)[2..]);
		document = Change(document, button, static state => States.With(state with { Inverted = true }, Setting.How, Setting.Toggle));
		Assert.Equal("Button 1: Pinkie switched off", Rows(document)[3]);
		Assert.Empty(Problems(document));

		// The number of one that is gone is free again.
		(document, _) = States.AddZone(ComputedInputs.Remove(document, zone), new DeviceAxisSourceDto { Device = "stick", Axis = Axis.X });
		Assert.Equal($"Zone 1: {document.Devices!["stick"].Name} · X 0.8 to 1", Rows(document)[0]);
	}

	[Fact]
	public void AHatDirection_IsAButtonToo()
	{
		var up = new HatSourceDto { Device = "stick", Hat = 1, Direction = HatDirection.Up };
		var (document, id) = States.AddButton(Profile(), up);
		Assert.Equal(up, States.Input(States.Find(document, id)!));
		Assert.Equal([id], States.Of(document, up).Select(static entry => entry.Id));
		Assert.Equal([$"Button 1: {document.Devices!["stick"].Name} · {new RouteText(document).Source(up).Name} switched on"], Rows(document));
		Assert.Empty(Problems(document));
	}

	[Fact]
	public void TheSameState_IsNotMadeTwice()
	{
		var (document, zone) = States.AddZone(Profile(), Twist);
		Assert.Equal((document, zone), States.AddZone(document, Twist));
		(document, var button) = States.AddButton(document, Pinkie);
		document = Change(document, button, static state => States.With(state, Setting.How, Setting.Held));
		Assert.Equal((document, button), States.AddButton(document, Pinkie));

		document = Change(document, zone, static state => States.WithEdge(state, isEnd: false, 0.5));
		Assert.Equal(3, States.All(States.AddZone(document, Twist).Document).Length);
		Assert.Equal([zone], States.Of(document, Twist).Select(static entry => entry.Id));
		Assert.Equal([button], States.Of(document, Pinkie).Select(static entry => entry.Id));
	}

	[Theory]
	[InlineData(null, 0.8)]
	[InlineData(NeutralKind.Center, 0.8)]
	[InlineData(NeutralKind.Min, 0.9)]
	[InlineData(NeutralKind.Max, 0.9)]
	public void ANewZone_IsAtTheTopOfTheAxis(NeutralKind? rests, double from)
	{
		var (document, id) = States.AddZone(Profile(rests), Twist);
		var state = States.Find(document, id)!;
		Assert.Equal((from, 1.0), (States.Number(state, Setting.Min), States.Number(state, Setting.Max)));
		Assert.Empty(Problems(document));
	}

	[Fact]
	public void TheName_FollowsTheState_UntilTheUserGivesOne()
	{
		var (document, id) = States.AddZone(Profile(), Twist);
		document = States.Rename(document, id, " Brake ");
		document = Change(document, id, static state => States.WithEdge(state, isEnd: false, 0.25));
		var state = States.Find(document, id)!;
		Assert.Equal(("Brake", "Twist 0.25 to 1"), (States.Name(document, state), States.Describe(document, state)));

		// What it is called anyway is no name of its own.
		Assert.Null(States.Find(States.Rename(document, id, "Twist 0.25 to 1"), id)!.Name);
		Assert.Null(States.Find(States.Rename(document, id, ""), id)!.Name);
		Assert.Same(document, States.Rename(document, id, "Brake"));

		var end = new RouteText(document).Source(new ComputedButtonSourceDto { Source = id });
		Assert.Equal(("Brake", "States", "States, Zone 1"), (end.Name, end.Group, end.Origin));
		Assert.Equal("Twist 0.25 to 1", new RouteText(end.Rename!(document, null)).Source(new ComputedButtonSourceDto { Source = id }).Name);
	}

	[Fact]
	public void AStateOfAState_HasItsName_AndACircleHasAnEnd()
	{
		var (document, zone) = States.AddZone(Profile(), Twist);
		(document, var button) = States.AddButton(document, new ComputedButtonSourceDto { Source = zone });
		Assert.Equal("Twist 0.8 to 1 switched on", States.Name(document, States.Find(document, button)!));

		document = States.WithInput(document, button, new ComputedButtonSourceDto { Source = button }, null);
		Assert.Contains("itself", States.Name(document, States.Find(document, button)!));
		Assert.Contains(Problems(document), static problem => problem.Code == "computed.cycle");
	}

	[Fact]
	public void WhatIsMissing_IsSaid()
	{
		var document = Profile() with
		{
			Computed = ImmutableSortedDictionary<string, ComputedSourceDto>.Empty
				.Add("a", new() { Type = BuiltInSources.AxisZone, Settings = new() { [Setting.Min] = 0, [Setting.Max] = 1 } })
				.Add("b", new() { Type = BuiltInSources.ButtonState, Settings = new() })
				.Add("c", new() { Type = BuiltInSources.Program, Settings = new() })
				.Add("own", new() { Type = "Mine", Settings = new() }),
		};
		Assert.Equal(["Zone 1: Missing axis 0 to 1", "Program 1: No program in front", "Button 1: Missing button switched on"], Rows(document));
		Assert.Equal((States.Group, ComputedInputs.Group), (ComputedInputs.GroupOf(document, "a"), ComputedInputs.GroupOf(document, "own")));
	}

	/// <summary>Two branches can both have made a "Zone 1".</summary>
	[Fact]
	public void EveryLabel_IsThereOnce()
	{
		var zone = States.All(States.AddZone(Profile(), Twist).Document)[0].State;
		var document = Profile() with
		{
			Computed = ImmutableSortedDictionary<string, ComputedSourceDto>.Empty.Add("zone1-a", zone).Add("zone1-b", zone).Add("zone3-c", zone).Add("byHand", zone),
		};
		Assert.Equal([("zone1-a", "Zone 1"), ("byHand", "Zone 2"), ("zone3-c", "Zone 3"), ("zone1-b", "Zone 4")],
			States.All(document).Select(static entry => (entry.Id, entry.Label)));
		Assert.StartsWith("zone5-", States.AddZone(document, new DeviceAxisSourceDto { Device = "stick", Axis = Axis.X }).Id);
	}

	[Fact]
	public void AnEdge_StopsAtTheOther()
	{
		var (document, id) = States.AddZone(Profile(), Twist);
		var state = States.Find(document, id)!;
		Assert.Equal(1.0, States.Number(States.WithEdge(state, isEnd: false, 1.5), Setting.Min));
		Assert.Equal(0.8, States.Number(States.WithEdge(state, isEnd: true, -1.0), Setting.Max));
		Assert.Same(state, States.With(state, Setting.Max, States.WithEdge(state, isEnd: true, 1.0).Settings[Setting.Max]!.DeepClone()));
	}

	[Fact]
	public void AnotherAxis_KeepsTheEdgesInItsRange()
	{
		var document = Profile(NeutralKind.Min);
		var x = new DeviceAxisSourceDto { Device = "stick", Axis = Axis.X };
		(document, var id) = States.CopyZone(document, new(x, -0.5, 0.5, Inverted: false));
		(document, var low) = States.CopyZone(document, new(x, -1, -0.5, Inverted: false));
		document = States.WithInput(States.WithInput(document, id, Twist, null), low, Twist, null);
		Assert.Equal(["Zone 1: Twist 0 to 0.5", "Zone 2: Twist 0 to 0"], Rows(document));
		Assert.DoesNotContain(Problems(document), static problem => problem.Code == "state.zone.range");
	}

	private static string Zones(string axis, string zones) =>
		$$"""{ "kind": "zones", "id": "steps", "layer": "main", "source": { "kind": "axis", "device": "stick", "axis": "z"{{axis}} }, "zones": [ {{zones}} ] }""";

	private static string Zone(string edges) => $$"""{ "id": "a", {{edges}}, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } }""";

	/// <summary>The route can turn the axis around or read it from 0 to 1. The state then has the place on the axis itself.</summary>
	[Theory]
	[InlineData(null, "", 0.25, 1.0, 0.25, 1.0)]
	[InlineData(null, """, "invert": true""", 0.25, 1.0, -1.0, -0.25)]
	[InlineData(null, """, "mode": "unsigned" """, 0.0, 0.25, -1.0, -0.5)]
	[InlineData(NeutralKind.Min, """, "base": "axis" """, 0.25, 1.0, 0.25, 1.0)]
	[InlineData(NeutralKind.Max, """, "base": "axis" """, 0.0, 0.25, 0.0, 0.25)]
	[InlineData(NeutralKind.Min, """, "base": "raw" """, 0.0, 1.0, 0.5, 1.0)]
	[InlineData(NeutralKind.Max, """, "base": "raw" """, 0.0, 1.0, 0.0, 0.5)]
	public void AZoneOfARoute_StaysWhereItIsOnTheAxis(NeutralKind? rests, string axis, double from, double to, double min, double max)
	{
		var document = Profile(rests, Zones(axis, Zone(string.Create(CultureInfo.InvariantCulture, $"\"min\": {from}, \"max\": {to}"))));
		var route = (ZonesRouteDto)document.Routes!.Value[0];
		var zone = States.OfRoute(document, route, route.Zones[0], null)!;
		Assert.Equal((min, max, false, new DeviceAxisSourceDto { Device = "stick", Axis = Axis.Z }), (zone.Min, zone.Max, zone.Inverted, (DeviceAxisSourceDto)zone.Axis));

		(document, var id) = States.CopyZone(document, zone);
		Assert.Equal(id, States.FindZone(document, zone)!.Id);
		Assert.Empty(Problems(document));
	}

	[Fact]
	public void AStateThatIsTurnedAround_IsTrueOutside()
	{
		var document = Profile(routes: Zones("", Zone("\"min\": -0.5, \"max\": 0.5, \"inverted\": true")));
		var route = (ZonesRouteDto)document.Routes!.Value[0];
		(document, _) = States.CopyZone(document, States.OfRoute(document, route, route.Zones[0], null)! with { Inverted = true });
		Assert.Equal(["Zone 1: Twist outside −0.5 to 0.5"], Rows(document));
		Assert.True(States.IsInZone(States.All(document)[0].State, 0.75));
		Assert.False(States.IsInZone(States.All(document)[0].State, 0.5));
	}

	[Theory]
	[InlineData("intheblack", null, true)]
	[InlineData("InTheBlack.exe", UnfocusedBehavior.Pause, true)]
	[InlineData("InTheBlack.exe", UnfocusedBehavior.KeepRunning, false)]
	[InlineData("Discord.exe", null, false)]
	public void AProfileThatPauses_DoesNotSeeItsProgramLeave(string program, UnfocusedBehavior? whenUnfocused, bool isUnseen)
	{
		var (document, id) = States.AddProgram(Profile() with { Activation = new() { Programs = ["InTheBlack.exe"], WhenUnfocused = whenUnfocused } });
		var state = States.With(States.Find(document, id)!, Setting.Program, program);
		Assert.Equal(isUnseen, States.IsUnseen(document, state));
		Assert.False(States.IsUnseen(document, States.With(state, Setting.When, Setting.Running)));

		// With a second one the profile goes on while that is in front.
		Assert.False(States.IsUnseen(document with { Activation = document.Activation! with { Programs = ["InTheBlack.exe", "Discord.exe"] } }, state));
	}

	[Fact]
	public void TheFieldsOfAState_AreThoseOfItsSettings()
	{
		var (document, id) = States.AddZone(Profile(), Twist);
		var work = new Workspace("test", 1, document);
		var field = CustomText.FieldId($"{ComputedInputs.Path(id)}.settings.{Setting.Min}");
		Assert.Equal(["computed", id, "settings", "min"], EditedValue.PathOf(work, field));

		// The one place where a problem with it is fixed.
		var wrong = Change(document, id, static state => States.With(state, Setting.Min, JsonValue.Create(-3.0)));
		Assert.Equal(field, CustomText.FieldOf(Assert.Single(Problems(wrong))));
	}

	[Fact]
	public void Same_IsWhatWorksTheSame()
	{
		var (document, id) = States.AddZone(Profile(), Twist);
		var state = States.Find(document, id)!;
		Assert.True(States.IsSame(state, States.Find(ProfileJson.Parse(ProfileJson.Write(document)), id)! with { Name = "Other", Inverted = false }));
		Assert.False(States.IsSame(state, state with { Inverted = true }));
		Assert.False(States.IsSame(state, States.WithEdge(state, isEnd: false, 0.5)));
		Assert.False(States.IsSame(state, null));
	}

	[Fact]
	public void AStateWaitsForTheDeviceItReads_AlsoThroughOthers_ButNotATogglesOne()
	{
		var (document, zone) = States.AddZone(Profile(), Twist);
		(document, var toggle) = States.AddButton(document, Pinkie);
		(document, var program) = States.AddProgram(document);
		// A button of its own for each of these, and then what it reads.
		(document, var held) = States.AddButton(document, new DeviceButtonSourceDto { Device = "stick", Button = 6 });
		(document, var onZone) = States.AddButton(document, new ComputedButtonSourceDto { Source = zone });
		(document, var onToggle) = States.AddButton(document, new ComputedButtonSourceDto { Source = toggle });
		foreach (var id in (string[])[held, onZone, onToggle])
		{
			document = Change(document, id, static state => States.With(state with { Inverted = true }, Setting.How, Setting.Held));
		}

		Assert.Equal(["stick", null, null, "stick", "stick", null],
			((string[])[zone, toggle, program, held, onZone, onToggle]).Select(id => States.DeviceOf(document, id)));

		// What a toggle reads can be missing on its device all the same.
		Assert.Equal([Twist, Pinkie, null, Twist, Pinkie],
			((string[])[zone, toggle, program, onZone, onToggle]).Select(id => States.ControlOf(document, id, withToggles: true)));

		// Two that read each other end nowhere.
		document = Change(document, onZone, state => States.With(state, Setting.Button, JsonNode.Parse($$"""{ "kind": "computed", "source": "{{onZone}}" }""")!));
		Assert.Null(States.DeviceOf(document, onZone));
	}

	[Fact]
	public void AnInputThatTheDeviceLacks_IsNamed_UnlessNobodyKnows()
	{
		ImmutableArray<Axis> axes = [Axis.X, Axis.Slider1];
		Assert.Equal("Z", RouteText.Lacking(new DeviceAxisSourceDto { Device = "stick", Axis = Axis.Z }, axes, 17, 1));
		Assert.Equal("Slider 2", RouteText.Lacking(new DeviceAxisSourceDto { Device = "stick", Axis = Axis.Slider2 }, axes, 17, 1));
		Assert.Null(RouteText.Lacking(new DeviceAxisSourceDto { Device = "stick", Axis = Axis.Slider1 }, axes, 17, 1));
		Assert.Equal("Button 18", RouteText.Lacking(new DeviceButtonSourceDto { Device = "stick", Button = 18 }, axes, 17, 1));
		Assert.Null(RouteText.Lacking(new DeviceButtonSourceDto { Device = "stick", Button = 17 }, axes, 17, 1));
		var hat = new HatSourceDto { Device = "stick", Hat = 2, Direction = HatDirection.Up };
		Assert.Equal("Hat 2", RouteText.Lacking(hat, axes, 17, 1));
		Assert.Null(RouteText.Lacking(hat, null, null, null));
		Assert.Null(RouteText.Lacking(new DeviceAxisSourceDto { Device = "stick", Axis = Axis.Z }, null, null, null));
		Assert.Null(RouteText.Lacking(null, axes, 17, 1));
	}

	[Fact]
	public void TwoStatesThatReadEachOther_BothHaveTheProblem()
	{
		var (document, boost) = States.AddButton(Profile(), Pinkie);
		(document, var latch) = States.AddButton(document, new ComputedButtonSourceDto { Source = boost });
		(document, var other) = States.AddZone(document, Twist);
		document = Change(document, boost, state => States.With(state, Setting.Button, JsonNode.Parse($$"""{ "kind": "computed", "source": "{{latch}}" }""")!));

		// The validator says it once, at one of the two.
		ImmutableArray<ProfileProblem> problems = [..Problems(document)];
		var circle = Assert.Single(problems);
		Assert.Equal([circle], ComputedInputs.ProblemsOf(problems, boost));
		Assert.Equal([circle], ComputedInputs.ProblemsOf(problems, latch));
		Assert.Empty(ComputedInputs.ProblemsOf(problems, other));
		Assert.Empty(ComputedInputs.ProblemsOf(default, boost));
	}

	[Theory]
	[InlineData(-0.3, 0.3, false, new[] { 139.4, 109.2 })]
	[InlineData(-0.3, 0.3, true, new[] { 12.0, 127.4, 248.6, 127.4 })]
	[InlineData(0.5, 1.0, true, new[] { 12.0, 273.0 })]
	[InlineData(-1.0, 1.0, true, new double[0])]
	public void TheStripOfAZone_IsFilledWhereTheStateIsTrue(double min, double max, bool isInverted, double[] parts) =>
		Assert.Equal(parts, ZoneStrip.Of(Twist).TrueParts(min, max, isInverted).SelectMany(static part => new[] { Math.Round(part.X, 1), Math.Round(part.Width, 1) }));
}
