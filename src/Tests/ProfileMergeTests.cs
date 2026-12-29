using System.Globalization;
using System.Text.Json.Nodes;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Comparing two states of a profile, and putting the edits of two editors together.</summary>
public sealed class ProfileMergeTests
{
	private static ProfileDocument Profile(string routes, string curves = "") => ProfileJson.Parse(Json(routes, curves: curves));

	private static string Curved(string id, double exponent, string target = "x", string extra = "") => AxisRoute(id, target: target,
		extra: $$""", "modifier": { "kind": "curve", "exponent": {{exponent.ToString(CultureInfo.InvariantCulture)}} }{{extra}}""");

	private static string PathOf(ProfileChange change) => string.Join('/', change.Path);

	private static readonly ProfileDocument _Start = Profile($"{Curved("roll", 2)}, {Curved("pitch", 2, "y")}");

	[Fact]
	public void Compare_NamesTheValueAndTheIdOfItsRoute()
	{
		var change = Assert.Single(ProfileDiff.Compare(_Start, Profile($"{Curved("roll", 3)}, {Curved("pitch", 2, "y")}")));

		Assert.Equal("routes/roll/modifier/exponent", PathOf(change));
		Assert.Equal(("2", "3"), (change.Before, change.After));
	}

	[Fact]
	public void Compare_MovedRoute_IsOnlyAnotherOrder()
	{
		var change = Assert.Single(ProfileDiff.Compare(_Start, Profile($"{Curved("pitch", 2, "y")}, {Curved("roll", 2)}")));

		Assert.True(change.IsOrder);
		Assert.Equal("routes", PathOf(change));
	}

	[Fact]
	public void Compare_AnotherKindOfModifier_IsOneChange()
	{
		var before = Profile(AxisRoute(extra: """, "modifier": { "kind": "curve", "exponent": 2 }"""));
		var after = Profile(AxisRoute(extra: """, "modifier": { "kind": "ref", "curve": "c" }"""), """ "c": { "kind": "curve", "exponent": 3 } """);

		Assert.Equal(["curves/c", "routes/roll/modifier"], ProfileDiff.Compare(before, after).Select(PathOf).Order());
	}

	public static TheoryData<string, string> Changed => new()
	{
		{ $"{Curved("roll", 3)}, {Curved("pitch", 2, "y")}", "" },
		{ $"{Curved("pitch", 2, "y")}, {Curved("yaw", 1, "z")}, {Curved("roll", 2)}", "" },
		{ Curved("pitch", 4, "y"), "" },
		{ "", "" },
		{ $"{Curved("yaw", 1, "z")}, {Curved("roll", 2)}, {Curved("pitch", 2, "y")}", """ "c": { "kind": "curve", "exponent": 3 } """ },
	};

	[Theory]
	[MemberData(nameof(Changed))]
	public void Apply_AllChanges_GivesTheOtherState(string routes, string curves)
	{
		var other = Profile(routes, curves);

		Assert.Equal(ProfileJson.Write(other), ProfileJson.Write(ProfileDiff.Apply(_Start, ProfileDiff.Compare(_Start, other))));
		Assert.Equal(ProfileJson.Write(_Start), ProfileJson.Write(ProfileDiff.Apply(other, ProfileDiff.Compare(other, _Start))));
	}

	[Fact]
	public void Merge_DifferentRoutes_GoTogether()
	{
		var changes = ProfileMerge.Compare(_Start, Profile($"{Curved("roll", 3)}, {Curved("pitch", 2, "y")}"), Profile($"{Curved("roll", 2)}, {Curved("pitch", 4, "y")}"));

		Assert.False(Assert.Single(changes).IsConflict);
		var result = ProfileMerge.Combine(Profile($"{Curved("roll", 2)}, {Curved("pitch", 4, "y")}"), changes);
		Assert.Equal(ProfileJson.Write(Profile($"{Curved("roll", 3)}, {Curved("pitch", 4, "y")}")), ProfileJson.Write(result));
	}

	[Fact]
	public void Merge_DifferentSettingsOfOneRoute_GoTogether()
	{
		var changes = ProfileMerge.Compare(_Start,
			Profile($"{Curved("roll", 3)}, {Curved("pitch", 2, "y")}"),
			Profile($"{Curved("roll", 2, extra: """, "scale": 0.5""")}, {Curved("pitch", 2, "y")}"));

		Assert.DoesNotContain(changes, static change => change.IsConflict);
	}

	[Fact]
	public void Merge_SameValue_IsAConflictWithBothValues()
	{
		var change = Assert.Single(ProfileMerge.Compare(_Start,
			Profile($"{Curved("roll", 3)}, {Curved("pitch", 2, "y")}"),
			Profile($"{Curved("roll", 4)}, {Curved("pitch", 2, "y")}")));

		Assert.True(change.IsConflict);
		Assert.Equal(("3", "4"), (change.Theirs.After, Assert.Single(change.Ours).After));
	}

	[Fact]
	public void Merge_SameValueToTheSame_IsNothing()
	{
		var other = Profile($"{Curved("roll", 3)}, {Curved("pitch", 2, "y")}");

		Assert.Empty(ProfileMerge.Compare(_Start, other, other));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Merge_RemovedAndEdited_IsAConflict(bool theyRemoved)
	{
		var removed = Profile(Curved("pitch", 2, "y"));
		var edited = Profile($"{Curved("roll", 3)}, {Curved("pitch", 2, "y")}");
		var (theirs, ours) = theyRemoved ? (removed, edited) : (edited, removed);

		var change = Assert.Single(ProfileMerge.Compare(_Start, theirs, ours));

		Assert.True(change.IsConflict);
		Assert.Equal("routes/roll", PathOf(change.Theirs));
		Assert.Equal(ProfileJson.Write(theirs), ProfileJson.Write(ProfileDiff.Apply(ours, [change.Theirs])));
	}

	[Fact]
	public void Merge_BothAddedARoute_KeepsBoth()
	{
		var start = Profile(Curved("roll", 2));
		var ours = Profile($"{Curved("roll", 2)}, {Curved("pitch", 2, "y")}");

		var changes = ProfileMerge.Compare(start, Profile($"{Curved("roll", 2)}, {Curved("yaw", 2, "z")}"), ours);

		Assert.Equal(["roll", "yaw", "pitch"], ProfileMerge.Combine(ours, changes).Routes!.Value.Select(static route => route.Id));
	}

	[Fact]
	public void WithNeeded_BringsTheNewCurveOfARoute()
	{
		var theirs = Profile($$"""{{AxisRoute(extra: """, "modifier": { "kind": "ref", "curve": "c" }""")}}, {{Curved("pitch", 2, "y")}}""",
			""" "c": { "kind": "curve", "exponent": 3 }, "d": { "kind": "curve", "exponent": 4 } """);
		var changes = ProfileMerge.Compare(_Start, theirs, _Start);

		var taken = ProfileMerge.WithNeeded(changes.Single(static change => change.Theirs.Path[0] == "routes").Theirs, changes);

		Assert.Equal(["routes/roll/modifier", "curves/c"], taken.Select(PathOf));
	}

	private static BranchConflict Conflict(ProfileDocument theirs, ProfileDocument ours) =>
		new() { Shared = BranchList.MainId, Theirs = theirs, Changes = ProfileMerge.Compare(_Start, theirs, ours) };

	[Fact]
	public void Conflict_IsSettledByTakingTheirValues_AndKeepsTheOtherEdits()
	{
		var theirs = Profile($"{Curved("roll", 3)}, {Curved("pitch", 2, "y")}");
		var ours = Profile($"{Curved("roll", 4)}, {Curved("pitch", 5, "y")}");
		var conflict = Conflict(theirs, ours);

		var open = Assert.Single(conflict.Open(ours));
		var taken = ProfileDiff.Apply(ours, [open.Theirs]);

		Assert.Empty(conflict.Open(taken));
		var (result, again) = conflict.GoBack(theirs, taken);
		Assert.Null(again);
		Assert.Equal(ProfileJson.Write(Profile($"{Curved("roll", 3)}, {Curved("pitch", 5, "y")}")), ProfileJson.Write(result));
	}

	[Fact]
	public void Conflict_OtherWindowWentOn_GetsItsLaterEdits()
	{
		var ours = Profile($"{Curved("roll", 4)}, {Curved("pitch", 5, "y")}");
		var conflict = Conflict(Profile($"{Curved("roll", 3)}, {Curved("pitch", 2, "y")}"), ours);

		var (result, again) = conflict.GoBack(Profile($"{Curved("roll", 6)}, {Curved("pitch", 2, "y")}"), ours);

		Assert.Null(again);
		Assert.Equal(ProfileJson.Write(Profile($"{Curved("roll", 6)}, {Curved("pitch", 5, "y")}")), ProfileJson.Write(result));
	}

	[Fact]
	public void Conflict_OtherWindowThenChangedAnotherOfTheValues_IsANewConflict()
	{
		var ours = Profile($"{Curved("roll", 4)}, {Curved("pitch", 5, "y")}");
		var conflict = Conflict(Profile($"{Curved("roll", 3)}, {Curved("pitch", 2, "y")}"), ours);

		var (result, again) = conflict.GoBack(Profile($"{Curved("roll", 3)}, {Curved("pitch", 6, "y")}"), ours);

		Assert.Equal("routes/pitch/modifier/exponent", PathOf(Assert.Single(again!.Open(result)).Theirs));
	}

	private static ProfileDocument WithUi(ProfileDocument document, string ui) => document with { Ui = JsonNode.Parse(ui)!.AsObject() };

	[Fact]
	public void Compare_LeavesOutWhatOnlyTheEditorRemembers()
	{
		var read = WithUi(_Start, """{ "importDone": true }""");

		Assert.Empty(ProfileDiff.Compare(_Start, read));
		Assert.Empty(ProfileDiff.Compare(read, _Start));
		Assert.Null(VersionText.About(_Start, read));

		// Anything else there is a change.
		Assert.Equal("ui/zoom", PathOf(Assert.Single(ProfileDiff.Compare(_Start, WithUi(_Start, """{ "importDone": true, "zoom": 2 }""")))));
		Assert.Equal("devices/stick/ui", PathOf(Assert.Single(ProfileDiff.Compare(_Start, _Start with
		{
			Devices = _Start.Devices!.SetItem("stick", _Start.Devices["stick"] with { Ui = new() { ["order"] = 1 } }),
		}))));
	}

	[Fact]
	public void WhatTheEditorRemembers_ComesAlongToAnotherState()
	{
		var read = WithUi(_Start, """{ "importDone": true, "zoom": 2 }""");

		Assert.Equal("""{"importDone":true}""", EditorMemory.Keep(_Start, read).Ui!.ToJsonString());
		Assert.Equal("""{"zoom":1,"importDone":true}""", EditorMemory.Keep(WithUi(_Start, """{ "zoom": 1 }"""), read).Ui!.ToJsonString());
		Assert.Same(_Start, EditorMemory.Keep(_Start, _Start));
		Assert.Same(read, EditorMemory.Keep(read, _Start));
	}

	[Fact]
	public void Conflict_GoingBack_KeepsWhatTheOtherWindowRemembers()
	{
		var theirs = WithUi(Profile($"{Curved("roll", 3)}, {Curved("pitch", 2, "y")}"), """{ "importDone": true }""");
		var ours = Profile($"{Curved("roll", 4)}, {Curved("pitch", 5, "y")}");

		Assert.Equal(ProfileJson.Write(theirs with { Routes = Profile($"{Curved("roll", 3)}, {Curved("pitch", 5, "y")}").Routes }), ProfileJson.Write(Conflict(theirs, ours).GoBack(theirs, ours).Document));
	}

	private static Workspace Work(ProfileDocument document) => new("test", 1, document);

	[Fact]
	public void Adopt_IsOneUndoStepAndClearsRedo()
	{
		var work = Work(_Start);
		work.Edit(_ => Profile(Curved("roll", 4)));
		work.Undo();

		work.Adopt(Profile(Curved("roll", 3)));

		Assert.False(work.CanRedo);
		Assert.Contains("another window", work.UndoText);
		work.Undo();
		Assert.Same(_Start, work.Document);
	}

	[Fact]
	public void Adopt_WhatWasApplied_LeavesNothingToApply()
	{
		var work = Work(_Start);
		var edited = Profile(Curved("roll", 4));
		work.Edit(_ => edited);

		work.Adopt(Profile(Curved("roll", 4)), (2, Profile(Curved("roll", 4))));

		Assert.Equal((0, 2), (work.Pending, work.Revision));
		Assert.Same(edited, work.Document);
	}

	[Fact]
	public void Adopt_SelectedRouteIsGone_SelectsItsNeighbor()
	{
		var work = Work(_Start);
		work.SelectRoute("roll");

		work.Adopt(Profile(Curved("pitch", 2, "y")));

		Assert.Equal("pitch", work.RouteId);
	}

	[Fact]
	public void BranchOff_KeepsTheEdits_AndUndoAsksToGoBack()
	{
		var work = Work(_Start);
		var ours = Profile($"{Curved("roll", 4)}, {Curved("pitch", 2, "y")}");
		work.Edit(_ => ours);
		var isAsked = false;
		work.ConflictUndone += () => isAsked = true;

		work.BranchOff("b-1", _Start, Conflict(Profile($"{Curved("roll", 3)}, {Curved("pitch", 2, "y")}"), ours));

		Assert.Equal(("b-1", 1, 0), (work.Branch, work.Pending, work.Revision));
		Assert.Same(ours, work.Document);
		work.Undo();
		Assert.True(isAsked);
		Assert.Same(ours, work.Document);
	}

	[Fact]
	public void GoBackTo_LeavesNoTraceOfTheBranch()
	{
		var work = Work(_Start);
		var ours = Profile($"{Curved("roll", 4)}, {Curved("pitch", 2, "y")}");
		var theirs = Profile($"{Curved("roll", 3)}, {Curved("pitch", 2, "y")}");
		work.Edit(_ => ours);
		work.BranchOff("b-1", _Start, Conflict(theirs, ours));

		work.GoBackTo(BranchList.MainId, (3, _Start), theirs);

		Assert.Null(work.Conflict);
		Assert.Equal((BranchList.MainId, 3), (work.Branch, work.Revision));
		work.Undo();
		Assert.Same(ours, work.Document);
		work.Undo();
		Assert.Equal(0, work.Pending);
	}
}
