using System.Text.Json;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>A profile that follows a device library in the page: the devices in effect are in its document. All devices are made up.</summary>
public sealed class SharedDevicesTests
{
	private const string Name = "desk.devices.json";

	private readonly SharedDevices _Shared = new();

	private static string File(int revision, string stick = "Desk stick", string pedals = "Desk pedals") =>
		$$"""
		{ "name": "{{Name}}", "revision": {{revision}}, "usedBy": [ { "profile": "one", "name": "One" }, { "profile": "two", "name": "Two" } ],
		  "document": { "formatVersion": 1, "fileKind": "devices", "devices": { "stick": { "name": "{{stick}}" }, "pedals": { "name": "{{pedals}}" } } } }
		""";

	private const string Profile =
		$$"""
		{ "formatVersion": 1, "id": "one", "name": "One", "deviceFile": "{{Name}}",
		  "outputs": { "vjoy": { "deviceId": 1, "buttonCount": 8 } }, "layers": [ { "id": "main" } ],
		  "routes": [ { "kind": "button", "id": "fire", "layer": "main", "source": { "kind": "button", "device": "stick", "button": 1 },
		    "target": { "kind": "outputButton", "output": "vjoy", "button": 1 } } ] }
		""";

	private SharedDeviceFile Take(string json) => _Shared.Take(JsonElement.Parse(json));

	private Workspace Open()
	{
		Take(File(1));
		var work = new Workspace("one", 1, _Shared.Whole(ProfileJson.Parse(Profile)));
		_Shared.Note(work);
		return work;
	}

	private static void Follow(Workspace work, LibraryNews news) => work.FollowLibrary(news.Library, news.Stored, keepsApplied: false);

	private static void Rename(Workspace work, string device, string name) => work.Edit(document => DevicesEdits.RenameInput(document, device, name));

	[Fact]
	public void TheDocumentHasTheFilesDevices_AndIsSentWithoutThem()
	{
		var work = Open();
		Assert.Equal("Desk stick", work.Document.Devices!["stick"].Name);
		Assert.Equal(0, work.Errors);

		// With an entry for each of them, so that what another profile adds to the library later is not in this one.
		Assert.Equal(ProfileJson.Write(ProfileJson.Parse(Profile.Replace("\"outputs\"", "\"devices\": { \"pedals\": {}, \"stick\": {} }, \"outputs\"", StringComparison.Ordinal))), SharedDevices.Text(work.Document));
	}

	[Fact]
	public void AMissingFile_IsAProblem_AndNothingIsWritten()
	{
		var work = new Workspace("one", 1, _Shared.Whole(ProfileJson.Parse(Profile)));
		_Shared.Note(work);
		Assert.Null(work.Document.Devices);
		Assert.Contains(work.Problems, static problem => problem.Path == "deviceFile");
		Assert.Null(_Shared.ToSave(work));
	}

	[Fact]
	public void AnEditOfADevice_IsForTheFile()
	{
		var work = Open();
		Assert.Null(_Shared.ToSave(work));

		Rename(work, "stick", "Mine");

		var (file, document) = _Shared.ToSave(work)!.Value;
		Assert.Equal((Name, 1, "Mine"), (file.Name, file.Revision, document.Devices!["stick"].Name));
		Assert.Null(_Shared.Newer(work));

		// Written: nothing is left, and undo is an edit again.
		_Shared.Saved(Name, 2, document);
		_Shared.Note(work);
		Assert.Null(_Shared.ToSave(work));
		work.Undo();
		Assert.Equal("Desk stick", _Shared.ToSave(work)!.Value.Document.Devices!["stick"].Name);
	}

	[Fact]
	public void AChangeBySomebodyElse_IsTakenOver()
	{
		var work = Open();
		Take(File(2, stick: "Theirs"));

		var news = _Shared.Newer(work)!;
		Assert.Equal(("Theirs", false), (news.Library["stick"].Name, news.IsMerged));

		Follow(work, news);
		Assert.Equal(("Theirs", 0, false), (work.Document.Devices!["stick"].Name, work.Pending, work.CanUndo));
		Assert.Null(_Shared.Newer(work));
		Assert.Null(_Shared.ToSave(work));
	}

	[Fact]
	public void EditsHere_StayOnTopOfTheirs()
	{
		var work = Open();
		Rename(work, "pedals", "My pedals");
		Take(File(2, stick: "Theirs"));

		// Taken over first. Written as it is, the app would refuse it, because it is based on the older file.
		var news = _Shared.Newer(work)!;
		Assert.Equal(("Theirs", "My pedals", true), (news.Library["stick"].Name, news.Library["pedals"].Name, news.IsMerged));

		Follow(work, news);
		var (file, document) = _Shared.ToSave(work)!.Value;
		Assert.Equal((2, "My pedals", "Theirs"), (file.Revision, document.Devices!["pedals"].Name, document.Devices["stick"].Name));
	}

	[Fact]
	public void TheSameValueChangedByBoth_StaysAsItIsHere()
	{
		var work = Open();
		Rename(work, "stick", "Mine");
		Take(File(2, stick: "Theirs"));
		Assert.Null(_Shared.Newer(work));
		Assert.Equal("Mine", _Shared.ToSave(work)!.Value.Document.Devices!["stick"].Name);
	}

	[Fact]
	public void TheSameContentAgain_KeepsTheDocument()
	{
		var work = Open();
		var before = _Shared.Find(Name)!.Devices;
		Take(File(2));
		Assert.Same(before, _Shared.Find(Name)!.Devices);
		Assert.Null(_Shared.Newer(work));
	}

	[Fact]
	public void AnEditBeforeAnybodyNoted_IsStillAnEdit()
	{
		Take(File(1));
		var work = new Workspace("one", 1, _Shared.Whole(ProfileJson.Parse(Profile)));
		Rename(work, "stick", "Mine");
		Assert.Null(_Shared.Newer(work));
		Assert.Equal("Mine", _Shared.ToSave(work)!.Value.Document.Devices!["stick"].Name);
	}

	[Fact]
	public void AVersionsLostDevices_AreThoseTheFileLacksNow()
	{
		Take(File(1));
		var version = _Shared.Whole(ProfileJson.Parse(Profile));
		_Shared.NoteUsed(version, ImmutableSortedDictionary<string, DeviceDto>.Empty.Add("stick", new() { Name = "Desk stick" }).Add("throttle", new() { Name = "Old throttle" }));
		Assert.Equal(["throttle"], _Shared.Lost(version).Keys);
		Assert.Empty(_Shared.Lost(_Shared.Whole(ProfileJson.Parse(Profile))));
	}

	[Fact]
	public void Load_ForgetsFilesThatAreGone()
	{
		Take(File(1));
		_Shared.Load(JsonElement.Parse("""{ "files": [] }"""));
		Assert.Empty(_Shared.Files);
	}

	[Fact]
	public void AFileThatCantBeReadAnymore_TakesItsDevicesAway_AndBringsThemBack()
	{
		var work = Open();
		Take($$"""{ "name": "{{Name}}", "revision": 2, "usedBy": [], "message": "Broken." }""");

		Assert.True(_Shared.IsLost(work));
		Assert.Null(_Shared.Newer(work));
		work.FollowLibrary(null, null, keepsApplied: false);
		Assert.Null(work.Document.Devices);
		Assert.False(_Shared.IsLost(work));
		Assert.Contains(work.Problems, static problem => problem.Path == "deviceFile");
		Assert.Null(_Shared.ToSave(work));

		// Also when it comes back as it was.
		Take(File(3));
		var news = _Shared.Newer(work)!;
		Assert.Equal(("Desk stick", false), (news.Library["stick"].Name, news.IsMerged));
	}

	[Fact]
	public void AFileThatCantBeReadAnymore_LeavesWhatWasChangedHere()
	{
		var work = Open();
		Rename(work, "stick", "Mine");
		Take($$"""{ "name": "{{Name}}", "revision": 2, "usedBy": [], "message": "Broken." }""");
		Assert.False(_Shared.IsLost(work));
		Assert.Null(_Shared.ToSave(work));

		// Once it can be read again, the change is still there and goes on top.
		Take(File(3, pedals: "Theirs"));
		var news = _Shared.Newer(work)!;
		Assert.Equal(("Mine", "Theirs", true), (news.Library["stick"].Name, news.Library["pedals"].Name, news.IsMerged));
	}

	// ---- What only the profile has ----

	/// <summary>The stick has a name and a button of its own in this profile, and the pedals are only there.</summary>
	private const string Own = """{ "pedals": { "from": "profile", "name": "Old pedals" }, "stick": { "name": "Mine", "buttons": { "1": { "name": "Fire" } } } }""";

	private Workspace OpenWithOwn()
	{
		Take(File(1));
		var work = new Workspace("one", 1, _Shared.Whole(ProfileJson.Parse(Profile.Replace("\"outputs\"", $"\"devices\": {Own}, \"outputs\"", StringComparison.Ordinal))));
		_Shared.Note(work);
		return work;
	}

	/// <summary>What the profile stores as its devices.</summary>
	private static ImmutableSortedDictionary<string, DeviceDto> Entries(Workspace work) => ProfileJson.Parse(SharedDevices.Text(work.Document)).Devices!;

	/// <summary>The library that has to be written.</summary>
	private ImmutableSortedDictionary<string, DeviceDto> ToSave(Workspace work) => _Shared.ToSave(work)!.Value.Document.Devices!;

	[Fact]
	public void WhatIsOnlyInTheProfile_WinsInThePage_AndIsWhatIsStored()
	{
		var work = OpenWithOwn();
		Assert.Equal(("Mine", "Old pedals", 0), (work.Document.Devices!["stick"].Name, work.Document.Devices["pedals"].Name, work.Errors));
		Assert.Equal(("Mine", DeviceOrigin.Profile), (Entries(work)["stick"].Name, Entries(work)["pedals"].From));

		// Somebody else changes the library. It is taken over, and doesn't show where the profile has its own.
		Take(File(2, stick: "Theirs"));
		Follow(work, _Shared.Newer(work)!);
		Assert.Equal("Mine", work.Document.Devices["stick"].Name);
		Assert.Null(_Shared.ToSave(work));
	}

	[Fact]
	public void AChange_GoesWhereTheUserWantsIt()
	{
		var shared = new SharedDevices { GoesToLibrary = false };
		SharedDevices.Use(shared);
		var work = OpenWithOwn();

		work.Edit(document => DevicesEdits.SetNeutral(document, "stick", Axis.Z, new() { Kind = NeutralKind.Min }));
		Assert.Null(_Shared.ToSave(work));
		Assert.Equal(NeutralKind.Min, Entries(work)["stick"].Axes!["z"].Neutral!.Kind);

		// In the library it ends the difference, and the others stay.
		shared.GoesToLibrary = true;
		Rename(work, "stick", "For all");
		Assert.Equal("For all", ToSave(work)["stick"].Name);
		Assert.Null(Entries(work)["stick"].Name);
		Assert.Equal("Fire", Entries(work)["stick"].Buttons!["1"].Name);

		// The pedals are only in this profile, so the choice isn't about them.
		Rename(work, "pedals", "Pedals here");
		Assert.Equal(("Pedals here", "Desk pedals"), (Entries(work)["pedals"].Name, ToSave(work)["pedals"].Name));
	}

	[Fact]
	public void Undo_BringsBackTheProfileAndTheLibrary()
	{
		var work = OpenWithOwn();
		var before = SharedDevices.Text(work.Document);
		Rename(work, "stick", "For all");
		Assert.Equal("For all", ToSave(work)["stick"].Name);

		work.Undo();
		Assert.Equal((before, 0), (SharedDevices.Text(work.Document), work.Pending));
		Assert.Null(_Shared.ToSave(work));

		work.Redo();
		Assert.Equal("For all", ToSave(work)["stick"].Name);
	}

	[Fact]
	public void Undo_LeavesWhatOthersDidToTheLibrary()
	{
		var work = Open();
		Rename(work, "stick", "Mine");
		Rename(work, "pedals", "My pedals");
		_Shared.Saved(Name, 2, _Shared.ToSave(work)!.Value.Document);
		_Shared.Note(work);

		// Somebody has another idea for the stick.
		Take(File(3, stick: "Theirs", pedals: "My pedals"));
		Follow(work, _Shared.Newer(work)!);

		work.Undo();
		Assert.Equal(("Theirs", "Desk pedals", null), (work.Document.Devices!["stick"].Name, work.Document.Devices["pedals"].Name, work.Notice));
		work.Undo();
		Assert.Equal(("Theirs", "Desk pedals"), (work.Document.Devices!["stick"].Name, work.Document.Devices["pedals"].Name));
		Assert.Contains("“Theirs” was changed in the device library since", work.Notice!.Text, StringComparison.Ordinal);
		Assert.Equal(("Theirs", "Desk pedals"), (ToSave(work)["stick"].Name, ToSave(work)["pedals"].Name));
	}

	[Fact]
	public void AnOlderState_FollowsTheLibraryAsItIsNow()
	{
		var work = Open();
		var version = work.Document;
		Rename(work, "stick", "New name");

		work.Edit(_ => version with { Name = "Older" });

		Assert.Equal(("Older", "New name"), (work.Document.Name, work.Document.Devices!["stick"].Name));
		Assert.Equal("New name", ToSave(work)["stick"].Name);
	}

	[Fact]
	public void TheLibraryIsGoneAndBack_AndNothingOfTheProfileIsLost()
	{
		var work = OpenWithOwn();
		var before = SharedDevices.Text(work.Document);
		Take($$"""{ "name": "{{Name}}", "revision": 2, "usedBy": [], "message": "Broken." }""");
		work.FollowLibrary(null, null, keepsApplied: false);
		Assert.Equal(before, SharedDevices.Text(work.Document));
		work.Edit(document => document with { Name = "Other" });

		Take(File(3));
		Follow(work, _Shared.Newer(work)!);
		Assert.Equal(("Mine", "Other"), (work.Document.Devices!["stick"].Name, work.Document.Name));
		Assert.Equal(["pedals", "stick"], Entries(work).Keys);
	}

	[Fact]
	public void ANewDevice_DoesntBecomeOneOfTheLibraryThatIsntInTheProfile()
	{
		var work = Open();
		work.Edit(document => DevicesEdits.RemoveInput(document, "pedals"));
		Assert.Equal(["stick"], Entries(work).Keys);
		Assert.Null(_Shared.ToSave(work));
		Assert.Equal("pedals2", DevicesEdits.NewInputId(work.Document, "Pedals"));
	}

	[Fact]
	public void TheLastDevice_StaysRemoved()
	{
		var work = Open();
		work.Edit(document => DevicesEdits.RemoveInput(DevicesEdits.RemoveInput(document, "pedals"), "stick"));
		Assert.Empty(_Shared.Whole(ProfileJson.Parse(SharedDevices.Text(work.Document))).Devices!);
	}

	// ---- The order of the device tabs ----

	private static ProfileDocument WithDevices(params (string Alias, string Name)[] devices) =>
		ProfileJson.Parse(Profile) with { DeviceFile = null, Devices = devices.ToImmutableSortedDictionary(static device => device.Alias, static device => new DeviceDto { Name = device.Name }) };

	private static string[] Order(ProfileDocument document) => [..DevicesEdits.InOrder(document.Devices).Select(static device => device.Key)];

	[Fact]
	public void Devices_AreByNameAndNotById_UntilTheUserOrdersThem()
	{
		var document = WithDevices(("a", "Throttle"), ("b", "pedals"), ("stick", "Stick"));
		Assert.Equal(["b", "stick", "a"], Order(document));
	}

	[Fact]
	public void MovingADevice_GivesAllOfThemAPlace_AndNewOnesGoToTheEnd()
	{
		var document = WithDevices(("a", "Throttle"), ("b", "Pedals"), ("stick", "Stick"));

		var moved = DevicesEdits.MoveInput(document, "a", "b");
		Assert.Equal(["a", "b", "stick"], Order(moved));
		Assert.Equal(1.0, moved.Devices!["a"].Ui!["order"]!.GetValue<double>());
		Assert.Contains("\"order\": 1,", ProfileJson.Write(moved).Replace("\r", string.Empty).Replace("\n", ",") + ",");

		// It is part of the profile's text and comes back from it.
		Assert.Equal(["a", "b", "stick"], Order(ProfileJson.Parse(ProfileJson.Write(moved))));

		var more = moved with { Devices = moved.Devices.Add("box", new() { Name = "A box" }) };
		Assert.Equal(["a", "b", "stick", "box"], Order(more));
		Assert.Equal(["b", "stick", "box", "a"], Order(DevicesEdits.MoveInput(more, "a", null)));
	}

	[Fact]
	public void MovingADeviceToWhereItIs_ChangesNothing()
	{
		var document = WithDevices(("a", "Throttle"), ("b", "Pedals"));
		Assert.Same(document, DevicesEdits.MoveInput(document, "b", "a"));
		Assert.Same(document, DevicesEdits.MoveInput(document, "a", null));
		Assert.Same(document, DevicesEdits.MoveInput(document, "none", null));
	}

	[Fact]
	public void TheOrder_KeepsWhatElseTheDeviceHasForThePage()
	{
		var document = WithDevices(("a", "Throttle"), ("b", "Pedals"));
		document = document with { Devices = document.Devices!.SetItem("a", document.Devices["a"] with { Ui = new() { ["picture"] = "throttle.png" } }) };
		var moved = DevicesEdits.MoveInput(document, "a", "b");
		Assert.Equal("throttle.png", moved.Devices!["a"].Ui!["picture"]!.GetValue<string>());
		Assert.Null(document.Devices["a"].Ui!["order"]);
	}
}
