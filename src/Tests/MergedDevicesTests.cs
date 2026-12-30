using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>Taking over devices from another branch, when one of the two has them itself and the other takes them from a library.</summary>
public sealed class MergedDevicesTests
{
	private const string Desk = "My devices.devices.json";
	private const string All = """{ "left": {}, "right": {}, "pedals": {} }""";

	private static readonly ImmutableSortedDictionary<string, DeviceDto> _Library = LibraryPages.Library;

	/// <summary>The library knows the left stick by another name, and has more for it.</summary>
	private static readonly ImmutableSortedDictionary<string, DeviceDto> _Better = _Library.SetItem("left", _Library["left"] with
	{
		Name = "Desk stick",
		Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("china", new() { Kind = DeviceGroupKind.Hat, Name = "China" }),
	});

	/// <summary>The app of this test has these device files, and the first is the library of the PC.</summary>
	private static void Have(params (string Name, ImmutableSortedDictionary<string, DeviceDto>? Devices)[] files)
	{
		var texts = files.Select(static file => file.Devices is null
			? $$"""{ "name": "{{file.Name}}", "revision": 1, "usedBy": [], "message": "Line 3 is wrong." }"""
			: $$"""{ "name": "{{file.Name}}", "revision": 1, "usedBy": [], "document": {{Text(file.Devices)}} }""");
		var devices = new SharedDevices();
		using var reply = JsonDocument.Parse($$"""{ "library": "{{files[0].Name}}", "files": [ {{string.Join(", ", texts)}} ] }""");
		devices.Load(reply.RootElement);
		SharedDevices.Use(devices);

		static string Text(ImmutableSortedDictionary<string, DeviceDto> devices) =>
			ProfileJson.Write(new DeviceFileDocument { FormatVersion = ProfileDocument.CurrentFormatVersion, FileKind = DeviceFileDocument.DevicesFileKind, Devices = devices });
	}

	private static ProfileDocument Alone(ImmutableSortedDictionary<string, DeviceDto>? devices = null) => EditorProfiles.Change("Flight") with { Devices = devices ?? _Library };

	private static ProfileDocument Following(string own = All, string file = Desk) => SharedDevices.Current.Whole(LibraryPages.Following(own) with { DeviceFile = file });

	private static string Own(string alias, string? name = null) => DeviceThings.Write(_Library[alias] with { From = DeviceOrigin.Profile, Name = name ?? _Library[alias].Name });

	private static ImmutableArray<MergeItem> Items(ProfileDocument ours, BranchState other) => BranchMerge.Compare(new("flight", 1, ours), other);

	private static string[] Lines(ProfileDocument ours, BranchState other) =>
	[
		..Items(ours, other).SelectMany(static item => item.Item.Settings.IsEmpty
			? [$"{item.Item.Name}: {item.Item.Change}"]
			: item.Item.Settings.Select(setting => $"{item.Item.Name}, {setting.Name}: {(setting.Before is null ? null : $"{setting.Before} → ")}{(setting.Here is null ? null : $"here {setting.Here} → ")}{setting.After}")),
	];

	/// <summary>What the profile is after taking something over, as the page does it.</summary>
	private static ProfileDocument Take(ProfileDocument ours, ImmutableArray<ProfileChange> changes)
	{
		var work = new Workspace("flight", 1, ours);
		work.Edit(document => ProfileDiff.Apply(document, changes));
		return work.Document;
	}

	private static ProfileDocument TakeAll(ProfileDocument ours, BranchState other)
	{
		var result = Take(ours, BranchMerge.TakeAll(ours, other, Items(ours, other)));
		Assert.True(BranchMerge.IsDone(result, other));
		Assert.Empty(Items(result, other));
		return result;
	}

	private static void AssertSameDevices(ProfileDocument expected, ProfileDocument actual)
	{
		Assert.Equal(expected.Devices!.Keys, actual.Devices!.Keys);
		Assert.All(expected.Devices!, device => Assert.Equal(DeviceThings.Write(device.Value with { From = null }), DeviceThings.Write(actual.Devices![device.Key] with { From = null })));
	}

	private static ImmutableSortedDictionary<string, DeviceDto> Stored(ProfileDocument document) => FollowedDevices.Stored(document).Devices!;

	private static bool HasDeviceErrors(ProfileDocument document) => new Workspace("flight", 1, document).Problems.Any(static problem => problem.Code.StartsWith("device.", StringComparison.Ordinal) && problem.Severity == ProblemSeverity.Error);

	[Fact]
	public void ABranchThatFollowsTheLibrary_BringsItAlong()
	{
		Have((Desk, _Better));
		var (ours, other) = (Alone(), new BranchState(Alone(), Following(), 1));

		Assert.Equal(["Desk stick, Settings: only in this profile → from the library", "Desk stick, Name: Left stick → Desk stick", "Desk stick, Grouped inputs: China added",
			"Pedals, Settings: only in this profile → from the library", "Right stick, Settings: only in this profile → from the library"], Lines(ours, other));

		var result = TakeAll(ours, other);

		Assert.Equal(Desk, result.DeviceFile);
		AssertSameDevices(other.Theirs, result);
		// Without copies of what the library has.
		Assert.All(Stored(result), static device => Assert.Equal(new(), device.Value));
		Assert.False(HasDeviceErrors(result));
	}

	[Fact]
	public void ABranchWithItsOwnDevices_BringsThoseToOneThatFollows()
	{
		Have((Desk, _Better));
		var (ours, other) = (Following(), new BranchState(Following(), Alone(), 1));

		Assert.Contains("Left stick, Settings: from the library → only in this profile", Lines(ours, other));
		Assert.Contains("Left stick, Name: Desk stick → Left stick", Lines(ours, other));

		var result = TakeAll(ours, other);

		Assert.Equal(Desk, result.DeviceFile);
		AssertSameDevices(other.Theirs, result);
		Assert.All(Stored(result), static device => Assert.Equal(DeviceOrigin.Profile, device.Value.From));
	}

	[Fact]
	public void OneDevice_LeavesTheOthersAsTheyAre()
	{
		Have((Desk, _Better));
		var (ours, other) = (Alone(), new BranchState(Alone(), Following(), 1));

		var result = Take(ours, BranchMerge.Take(ours, other, Items(ours, other).Single(static item => item.Item.Key.Id == "left")));

		Assert.Equal((Desk, "Desk stick", null), (result.DeviceFile, result.Devices!["left"].Name, Stored(result)["left"].From));
		Assert.Equal((DeviceOrigin.Profile, DeviceOrigin.Profile), (Stored(result)["right"].From, Stored(result)["pedals"].From));
		Assert.Equal(["Pedals", "Right stick"], Items(result, other).Select(static item => item.Item.Name));
		// Those that stay are no difference to what was here before.
		Assert.Equal(["left"], VersionChanges.Keys(ours, result).Select(static key => key.Id));
	}

	[Fact]
	public void ItsOwnDevice_StaysOne_WhenAnotherBringsTheLibrary()
	{
		Have((Desk, _Better));
		var theirs = Following($$"""{ "left": {}, "right": {{Own("right", "Mine")}}, "pedals": {} }""");
		var result = TakeAll(Alone(), new(Alone(), theirs, 1));

		Assert.Equal(("Mine", DeviceOrigin.Profile), (result.Devices!["right"].Name, Stored(result)["right"].From));
		AssertSameDevices(theirs, result);
	}

	[Fact]
	public void WithTheSameLibrary_ADeviceFollowsAfterwards_WithoutCopies()
	{
		Have((Desk, _Better));
		var ours = Following($$"""{ "left": {{Own("left")}}, "right": {}, "pedals": {} }""");
		var result = TakeAll(ours, new(ours, Following(), 1));

		Assert.Equal(new(), Stored(result)["left"]);
		Assert.Equal("Desk stick", result.Devices!["left"].Name);
	}

	[Fact]
	public void ADeviceThatWasChangedHereToo_IsToDecide()
	{
		Have((Desk, _Better));
		var ours = Alone(_Library.SetItem("left", _Library["left"] with { Name = "Mine" }));
		var other = new BranchState(Alone(), Following(), 1);

		Assert.Equal(["left"], Items(ours, other).Where(static item => item.IsConflict).Select(static item => item.Item.Key.Id));
		Assert.Contains("Desk stick, Name: Left stick → here Mine → Desk stick", Lines(ours, other));

		var result = Take(ours, BranchMerge.TakeAll(ours, other, Items(ours, other)));
		Assert.Equal(("Mine", DeviceOrigin.Profile), (result.Devices!["left"].Name, Stored(result)["left"].From));
		Assert.Null(Stored(result)["pedals"].From);
	}

	[Fact]
	public void WhatBothHaveDone_IsNotOffered()
	{
		Have((Desk, _Better));
		Assert.Empty(Items(Following(), new(Alone(), Following(), 1)));
		// A library that nothing follows is no difference.
		var kept = Following($$"""{ "left": {{Own("left")}}, "right": {{Own("right")}}, "pedals": {{Own("pedals")}} }""");
		Assert.True(BranchMerge.IsDone(Alone(), new(Alone(), kept, 1)));
		// Nor is what only this branch has done.
		Assert.True(BranchMerge.IsDone(Following(), new(Alone(), Alone(), 1)));
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void ARoute_WorksWithTheDevicesThatAreHere(bool isFollowing)
	{
		Have((Desk, _Better));
		var (start, theirs) = isFollowing ? (Following(), Alone()) : (Alone(), Following());
		var route = ProfileJson.Parse($$"""{ "formatVersion": 1, "id": "r", "routes": [ {{EditorProfiles.AxisRoute("extra", "left", "x", "x")}} ] }""").Routes!.Value.Single();
		var other = new BranchState(start, theirs with { Routes = theirs.Routes!.Value.Add(route) }, 1);

		var result = Take(start, BranchMerge.Take(start, other, Items(start, other).Single(static item => item.Item.Key.Id == "extra")));

		Assert.Contains(result.Routes!.Value, static added => added.Id == "extra");
		Assert.Equal(start.DeviceFile, result.DeviceFile);
		Assert.DoesNotContain(VersionChanges.Keys(start, result), static key => key.Part == "devices");
		Assert.False(HasDeviceErrors(result));
	}

	[Fact]
	public void ARoute_BringsADeviceThatIsNotHere_WithTheLibrary()
	{
		Have((Desk, _Better));
		var start = Alone(_Library.Remove("pedals")) with { Routes = [] };
		var route = ProfileJson.Parse($$"""{ "formatVersion": 1, "id": "r", "routes": [ {{EditorProfiles.AxisRoute("extra", "pedals", "x", "x")}} ] }""").Routes!.Value;
		var other = new BranchState(start, Following() with { Routes = route }, 1);

		var result = Take(start, BranchMerge.Take(start, other, Items(start, other).Single(static item => item.Item.Key.Id == "extra")));

		Assert.Equal((Desk, null), (result.DeviceFile, Stored(result)["pedals"].From));
		Assert.Equal((DeviceOrigin.Profile, "Left stick"), (Stored(result)["left"].From, result.Devices!["left"].Name));
		Assert.False(HasDeviceErrors(result));
	}

	[Fact]
	public void AFileThatIsGone_NeverGetsItsNameIntoAProfile()
	{
		Have((DeviceLibrary.FileName, _Better));
		var other = new BranchState(Alone(), Following(file: "Gone.devices.json"), 1);

		var result = TakeAll(Alone(), other);

		Assert.Equal(DeviceLibrary.FileName, result.DeviceFile);
		Assert.Equal("Desk stick", result.Devices!["left"].Name);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void WithoutAnyLibrary_OnlyTheRestIsTakenOver(bool isDamaged)
	{
		Have(isDamaged ? [(Desk, null)] : [("Other.devices.json", null)]);
		var route = ProfileJson.Parse($$"""{ "formatVersion": 1, "id": "r", "routes": [ {{EditorProfiles.AxisRoute("extra", "left", "x", "x")}} ] }""").Routes!.Value;
		var other = new BranchState(Alone(), Following() with { Routes = route }, 1);
		var items = Items(Alone(), other);
		// The route is called as the devices here say it.
		Assert.StartsWith("Left stick", items.Single(static item => item.Item.Key.Id == "extra").Item.Name, StringComparison.Ordinal);

		Assert.Equal(["left", "pedals", "right"], items.Where(static item => item.Item.Key.Part == "devices").Select(static item => item.Item.Key.Id));
		Assert.All(items, static item => Assert.Equal(item.Item.Key.Part != "devices", item.CanTake));

		var result = Take(Alone(), BranchMerge.TakeAll(Alone(), other, items));
		Assert.Null(result.DeviceFile);
		Assert.Equal("extra", Assert.Single(result.Routes!.Value).Id);
		AssertSameDevices(Alone(), result);
	}

	[Fact]
	public void ARoute_WhoseDeviceNobodyKnows_ComesWithAProblem()
	{
		Have((Desk, null));
		var start = Alone(_Library.Remove("pedals")) with { Routes = EditorProfiles.Flight.Routes!.Value.RemoveAll(static route => route.Id == "seesaw") };
		var route = ProfileJson.Parse($$"""{ "formatVersion": 1, "id": "r", "routes": [ {{EditorProfiles.AxisRoute("extra", "pedals", "z", "slider1")}} ] }""").Routes!.Value.Single();
		var other = new BranchState(start, Following() with { Routes = start.Routes!.Value.Add(route) }, 1);
		Assert.False(Items(start, other).Single(static item => item.Item.Key == ("devices", "pedals")).CanTake);
		var work = new Workspace("flight", 1, start);
		Assert.DoesNotContain(work.Problems, static problem => problem.Severity == ProblemSeverity.Error);

		var changes = BranchMerge.Take(start, other, Items(start, other).Single(static item => item.Item.Key.Id == "extra"));
		work.Edit(document => ProfileDiff.Apply(document, changes));

		var problem = Assert.Single(work.Problems, static problem => problem.Severity == ProblemSeverity.Error);
		Assert.Equal(("device.unknown", "There is no device 'pedals'."), (problem.Code, problem.Message));
		Assert.StartsWith($"routes[{start.Routes!.Value.Length}]", problem.Path, StringComparison.Ordinal);
		// The route is as it was there, and everything else as it was here.
		Assert.Equal(["extra"], VersionChanges.Keys(start, work.Document).Select(static key => key.Id));
		Assert.Equal(ProfileDiff.Value(other.Theirs, ["routes", "extra"]), ProfileDiff.Value(work.Document, ["routes", "extra"]));
		Assert.Null(work.Document.DeviceFile);
		AssertSameDevices(start, work.Document);
		// Its device is still offered as what can't be taken over, so the branch isn't done.
		Assert.False(Items(work.Document, other).Single(static item => item.Item.Key.Id == "pedals").CanTake);
		Assert.False(BranchMerge.IsDone(work.Document, other));
	}

	[Fact]
	public void AnotherLibrary_IsALineOfItsOwn()
	{
		Have((Desk, _Better), (DeviceLibrary.FileName, _Library));
		var (ours, theirs) = (Following(file: DeviceLibrary.FileName), Following("""{ "left": {}, "right": { "name": "Mine" }, "pedals": {} }"""));

		// Of the two libraries, only what the other branch has itself is its own change.
		Assert.Equal(["Mine, Name: not named → Mine", "Device library, : library → My devices"], Lines(ours, new(ours, theirs, 1)));
		var result = TakeAll(ours, new(ours, theirs, 1));
		Assert.Equal(Desk, result.DeviceFile);
		AssertSameDevices(theirs, result);
	}
}
