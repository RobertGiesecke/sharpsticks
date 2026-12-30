using System.Text.Json.Nodes;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;
using Setting = SharpSticks.Profiles.BuiltInSources.Settings;

namespace SharpSticks.Tests;

/// <summary>A zone of a route that is a state too: both have the same edges, wherever somebody moves them.</summary>
public sealed class ZoneLinksTests
{
	private const string Pressing = """, "target": { "kind": "outputButton", "output": "vjoy", "button": 1 }""";

	private static string Route(string id, string layer, string axis, params string[] zones) =>
		$$"""{ "kind": "zones", "id": "{{id}}", "layer": "{{layer}}", "source": { "kind": "axis", "device": "stick", {{axis}} }, "zones": [ {{string.Join(", ", zones)}} ] }""";

	/// <summary>The same axis in two modes. The second one reads it from 0 to 1 and the other way round.</summary>
	private static Workspace Open()
	{
		var work = new Workspace("test", 1, ProfileJson.Parse(Json(string.Join(", ",
			Route("one", "main", "\"axis\": \"x\"", """{ "id": "low", "min": -1, "max": -0.5 }""", $$"""{ "id": "high", "min": 0.5, "max": 1, "inverted": true{{Pressing}} }"""),
			Route("two", "a", "\"axis\": \"x\", \"mode\": \"unsigned\", \"invert\": true", """{ "id": "turned", "min": 0, "max": 0.25 }""")), """{ "id": "a" }""")));
		Link(work, "one", "high");
		Link(work, "two", "turned");
		return work;
	}

	private static void Link(Workspace work, string route, string zone) => work.Edit(document => ZoneLinks.Link(document, route, zone, work.Kinds));

	private static ZoneDto Zone(Workspace work, string id) => work.Document.Routes!.Value.OfType<ZonesRouteDto>().SelectMany(static route => route.Zones).Single(zone => zone.Id == id);
	private static (double, double) Edges(Workspace work, string zone) => (Zone(work, zone).Min, Zone(work, zone).Max);

	private static string StateId(Workspace work) => Assert.Single(work.Document.Computed!).Key;
	private static (double?, double?) Edges(Workspace work) => States.Find(work.Document, StateId(work)) is { } state ? (States.Number(state, Setting.Min), States.Number(state, Setting.Max)) : default;

	private static void Change(Workspace work, string zone, Func<ZoneDto, ZoneDto> change) => work.Edit(document => document with
	{
		Routes = [..document.Routes!.Value.Select(route => route is ZonesRouteDto zones ? zones with { Zones = [..zones.Zones.Select(other => other.Id == zone ? change(other) : other)] } : route)],
	});

	private static void ChangeState(Workspace work, Func<ComputedSourceDto, ComputedSourceDto> change) => work.Edit(document => ComputedInputs.Change(document, StateId(work), change));
	private static void MoveState(Workspace work, bool isEnd, double value) => ChangeState(work, state => States.WithEdge(state, isEnd, value));

	private static void ChangeSource(Workspace work, string route, Func<DeviceAxisSourceDto, AxisSourceDto> change) => work.Edit(document => RouteModifier.Replace(document, route,
		current => current is ZonesRouteDto { Source: DeviceAxisSourceDto source } zones ? zones with { Source = change(source) } : current));

	[Fact]
	public void TheSamePlaceOnTheAxis_IsOneState()
	{
		var work = Open();
		Assert.Equal(StateId(work), Zone(work, "high").State);
		Assert.Equal(StateId(work), Zone(work, "turned").State);
		// The route presses outside of the zone. The state says whether the axis is in it.
		Assert.Null(States.Find(work.Document, StateId(work))!.Inverted);
		Assert.Equal((0.5, 1), Edges(work));
		Assert.Empty(ProfileValidator.Validate(LoadedProfile.FromDocument(work.Document)));

		// Also one that is turned around.
		ChangeState(work, static state => state with { Inverted = true });
		Change(work, "high", static zone => zone with { State = null });
		Link(work, "one", "high");
		Assert.Equal(StateId(work), Zone(work, "high").State);
	}

	/// <summary>A file that somebody wrote can have the same id twice. That is a problem to fix, but no reason to change the other zone.</summary>
	[Fact]
	public void OnlyTheZoneOfTheRoute_IsLinked()
	{
		var work = new Workspace("test", 1, ProfileJson.Parse(Json(string.Join(", ",
			Route("one", "main", "\"axis\": \"x\"", """{ "id": "z1", "min": -1, "max": -0.5 }"""),
			Route("two", "a", "\"axis\": \"x\"", """{ "id": "z1", "min": 0.5, "max": 1 }""")), """{ "id": "a" }""")));
		Link(work, "two", "z1");
		Assert.Equal([(null, -1, -0.5), (StateId(work), 0.5, 1)], work.Document.Routes!.Value.OfType<ZonesRouteDto>().Select(static route => (route.Zones[0].State, route.Zones[0].Min, route.Zones[0].Max)));
	}

	[Fact]
	public void AnEdge_MovesInTheStateAndInAllZonesThatFollowIt()
	{
		var work = Open();
		MoveState(work, isEnd: false, 0.6);
		Assert.Equal((0.6, 1), Edges(work, "high"));
		Assert.Equal((0, 0.2), Edges(work, "turned"));

		Change(work, "turned", static zone => zone with { Max = 0.1 });
		Assert.Equal((0.8, 1), Edges(work));
		Assert.Equal((0.8, 1), Edges(work, "high"));

		// More digits than the state has.
		Change(work, "turned", static zone => zone with { Max = 0.12345 });
		Assert.Equal((0, 0.12345), Edges(work, "turned"));
		Assert.Equal((0.7531, 1), Edges(work));

		// One step takes all of it back.
		work.Undo();
		Assert.Equal((0.8, 1), Edges(work));
		Assert.Equal([(0.8, 1), (0, 0.1), (-1, -0.5)], [Edges(work, "high"), Edges(work, "turned"), Edges(work, "low")]);
	}

	[Fact]
	public void WhatIsNoEdge_StaysWhereItIs()
	{
		var work = Open();
		ChangeState(work, static state => States.With(state with { Inverted = true }, Setting.Margin, JsonValue.Create(0.05)));
		Assert.Equal([true, null], [Zone(work, "high").Inverted, Zone(work, "turned").Inverted]);
		Change(work, "high", static zone => zone with { Inverted = null });
		Assert.True(States.Find(work.Document, StateId(work))!.Inverted);

		Change(work, "high", static zone => zone with { State = null });
		MoveState(work, isEnd: false, 0.9);
		Assert.Equal([(0.5, 1), (0, 0.05)], [Edges(work, "high"), Edges(work, "turned")]);
	}

	[Fact]
	public void AnotherRangeOfTheRoute_MovesNoEdge()
	{
		var work = Open();
		ChangeSource(work, "two", static source => source with { Invert = null });
		Assert.Equal((0.75, 1), Edges(work, "turned"));
		Assert.Equal((0.5, 1), Edges(work));
		// The zone starts where the state does, and the route sees that behind its deadzone.
		ChangeSource(work, "one", static source => source with { Deadzone = 0.2 });
		Assert.Equal((0.375, 1), Edges(work, "high"));
		Assert.Equal((0.5, 1), Edges(work));
	}

	/// <summary>The zone doesn't go along to an axis that its route doesn't read.</summary>
	[Fact]
	public void AnotherAxis_EndsIt()
	{
		var work = Open();
		ChangeSource(work, "two", static source => source with { Axis = Axis.Y });
		Assert.Null(Zone(work, "turned").State);
		Assert.Equal((0, 0.25), Edges(work, "turned"));
		Assert.NotNull(Zone(work, "high").State);

		work.Edit(document => States.WithInput(document, StateId(work), new DeviceAxisSourceDto { Device = "stick", Axis = Axis.Y }, work.Kinds));
		MoveState(work, isEnd: false, 0.9);
		Assert.Null(Zone(work, "high").State);
		Assert.Equal((0.5, 1), Edges(work, "high"));
	}

	[Fact]
	public void AStateThatIsGone_LeavesTheZoneWithItsEdges()
	{
		var work = Open();
		var id = StateId(work);
		Assert.False(ComputedInputs.IsReferred(work.Document, id));
		Assert.True(ComputedInputs.IsReferred(work.Document with { Routes = work.Document.Routes!.Value.Add(new ButtonRouteDto
		{
			Id = "b", Layer = "main", Source = new ComputedButtonSourceDto { Source = id }, Target = new OutputButtonTargetDto { Output = "vjoy", Button = 2 },
		}) }, id));

		// In a file, by hand: it goes on with the edges that it has.
		var alone = ComputedInputs.Remove(work.Document, id);
		Assert.Empty(ProfileValidator.Validate(LoadedProfile.FromDocument(alone)));
		Assert.Null(ZoneLinks.Of(alone, Zone(work, "high")));
		Assert.Single(ProfileCompiler.Compile(LoadedProfile.FromDocument(alone), new Dictionary<string, int> { ["stick"] = 0 }).Routes);

		work.Edit(document => ComputedInputs.Remove(document, id));
		Assert.Null(Zone(work, "high").State);
		Assert.Equal((0.5, 1), Edges(work, "high"));
	}

	/// <summary>One side moved the edge in the route and the other one in the state. That is one question, and either answer is for both.</summary>
	[Theory]
	[InlineData("routes")]
	[InlineData("computed")]
	public void TwoSidesThatMovedTheSameEdge_AreAskedOnce(string taken)
	{
		var start = Open().Document;
		var (ours, theirs) = (Copy(), Copy());
		Change(ours, "high", static zone => zone with { Min = 0.6 });
		MoveState(theirs, isEnd: false, 0.7);

		var conflicts = ProfileMerge.Compare(start, theirs.Document, ours.Document).Where(static change => change.IsConflict).ToList();
		Assert.Equal(["computed", "routes", "routes"], conflicts.Select(static change => change.Theirs.Path[0]).Order());
		ours.Edit(document => ProfileDiff.Apply(document, [conflicts.First(change => change.Theirs.Path[0] == taken).Theirs]));
		Assert.Equal((0.7, 1), Edges(ours));
		Assert.Equal([(0.7, 1), (0, 0.15)], [Edges(ours, "high"), Edges(ours, "turned")]);
		Assert.Empty(ProfileMerge.Compare(start, theirs.Document, ours.Document));

		Workspace Copy() => new("test", 1, start);
	}

	/// <summary>A route from the other side comes with the edges as they were there. This side has moved the state meanwhile.</summary>
	[Fact]
	public void WhatComesFromTheOtherSide_FollowsTheStateHere()
	{
		var start = Open().Document;
		var (ours, theirs) = (new Workspace("test", 1, start), new Workspace("test", 1, start));
		theirs.Edit(document => document with { Routes = document.Routes!.Value.Add(((ZonesRouteDto)document.Routes.Value[0]) with { Id = "new", Layer = "a" }) });
		MoveState(ours, isEnd: false, 0.7);
		var combined = ProfileMerge.Combine(ours.Document, ProfileMerge.Compare(start, theirs.Document, ours.Document));
		var added = (ZonesRouteDto)ZoneLinks.Follow(ours.Document, combined, ours.Kinds).Routes!.Value.Single(static route => route.Id == "new");
		Assert.Equal((0.7, 1), (added.Zones[1].Min, added.Zones[1].Max));
	}

	[Fact]
	public void AnAppFromBefore_CannotReadIt()
	{
		var work = Open();
		Change(work, "low", static zone => zone with { Target = zone.Target ?? new OutputButtonTargetDto { Output = "vjoy", Button = 3 } });
		Change(work, "turned", static zone => zone with { Target = zone.Target ?? new OutputButtonTargetDto { Output = "vjoy", Button = 3 }, State = null });
		Assert.Equal(2, ProfileJson.Parse(ProfileJson.Write(work.Document)).FormatVersion);
		Change(work, "high", static zone => zone with { State = null });
		Assert.Equal(1, ProfileJson.Parse(ProfileJson.Write(work.Document)).FormatVersion);
	}
}
