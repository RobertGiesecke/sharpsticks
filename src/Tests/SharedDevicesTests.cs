using System.Text.Json;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>A profile with a shared device file in the page: the file's devices are in its document. All devices are made up.</summary>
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

	private static void Rename(Workspace work, string device, string name) => work.Edit(document => DevicesEdits.RenameInput(document, device, name));

	[Fact]
	public void TheDocumentHasTheFilesDevices_AndIsSentWithoutThem()
	{
		var work = Open();
		Assert.Equal("Desk stick", work.Document.Devices!["stick"].Name);
		Assert.Equal(0, work.Errors);
		Assert.Equal(ProfileJson.Write(ProfileJson.Parse(Profile)), SharedDevices.Text(work.Document));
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
		Assert.Null(_Shared.Newer(work, out _));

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

		var devices = _Shared.Newer(work, out var isMerged)!;

		Assert.Equal(("Theirs", false), (devices["stick"].Name, isMerged));
		work.Adopt(work.Document with { Devices = devices });
		Assert.Null(_Shared.Newer(work, out _));
		Assert.Null(_Shared.ToSave(work));
	}

	[Fact]
	public void EditsHere_StayOnTopOfTheirs()
	{
		var work = Open();
		Rename(work, "pedals", "My pedals");
		Take(File(2, stick: "Theirs"));

		// Taken over first. Written as it is, the app would refuse it, because it is based on the older file.
		var devices = _Shared.Newer(work, out var isMerged)!;
		Assert.Equal(("Theirs", "My pedals", true), (devices["stick"].Name, devices["pedals"].Name, isMerged));

		work.Adopt(work.Document with { Devices = devices });
		var (file, document) = _Shared.ToSave(work)!.Value;
		Assert.Equal((2, "My pedals", "Theirs"), (file.Revision, document.Devices!["pedals"].Name, document.Devices["stick"].Name));
	}

	[Fact]
	public void TheSameValueChangedByBoth_StaysAsItIsHere()
	{
		var work = Open();
		Rename(work, "stick", "Mine");
		Take(File(2, stick: "Theirs"));
		Assert.Null(_Shared.Newer(work, out _));
		Assert.Equal("Mine", _Shared.ToSave(work)!.Value.Document.Devices!["stick"].Name);
	}

	[Fact]
	public void TheSameContentAgain_KeepsTheDocument()
	{
		var work = Open();
		var before = _Shared.Find(Name)!.Devices;
		Take(File(2));
		Assert.Same(before, _Shared.Find(Name)!.Devices);
		Assert.Null(_Shared.Newer(work, out _));
	}

	[Fact]
	public void AnEditBeforeAnybodyNoted_IsStillAnEdit()
	{
		Take(File(1));
		var work = new Workspace("one", 1, _Shared.Whole(ProfileJson.Parse(Profile)));
		Rename(work, "stick", "Mine");
		Assert.Null(_Shared.Newer(work, out _));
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
		Assert.Null(_Shared.Newer(work, out _));
		work.Adopt(work.Document with { Devices = null });
		Assert.False(_Shared.IsLost(work));
		Assert.Contains(work.Problems, static problem => problem.Path == "deviceFile");
		Assert.Null(_Shared.ToSave(work));

		// Also when it comes back as it was.
		Take(File(3));
		Assert.Equal("Desk stick", _Shared.Newer(work, out var isMerged)!["stick"].Name);
		Assert.False(isMerged);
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
		var devices = _Shared.Newer(work, out var isMerged)!;
		Assert.Equal(("Mine", "Theirs", true), (devices["stick"].Name, devices["pedals"].Name, isMerged));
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
