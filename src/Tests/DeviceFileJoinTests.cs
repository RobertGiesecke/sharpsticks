using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>A profile with its own devices starts to use a shared device file. All devices here are made up.</summary>
public sealed class DeviceFileJoinTests
{
	private const string StickProduct = "0000aaaa-0000-0000-0000-504944564944";
	private const string PedalProduct = "0000bbbb-0000-0000-0000-504944564944";

	private static string Device(string name, string product, string? instance = null, string system = "windows", string more = "") =>
		$$"""
		{ "name": "{{name}}", "identities": { "{{system}}": { "productName": "{{name}} hardware", "productGuid": "{{product}}"{{(instance is null ? "" : $", \"instanceGuid\": \"{instance}\"")}} } }{{more}} }
		""";

	private static string Instance(int number) => $"{number:x8}-1111-2222-3333-444455556666";

	private static ImmutableSortedDictionary<string, DeviceDto> Devices(string inside) =>
		ProfileJson.ParseDevices($$"""{ "formatVersion": 1, "fileKind": "devices", "devices": { {{inside}} } }""").Devices!;

	private static ProfileDocument Profile(string devices, string routes = "") => ProfileJson.Parse(
		$$"""
		{ "formatVersion": 1, "id": "p", "devices": { {{devices}} },
		  "outputs": { "vjoy": { "deviceId": 1, "buttonCount": 8, "axes": ["x"] } },
		  "layers": [ { "id": "main" } ], "routes": [ {{routes}} ] }
		""");

	private static string Route(string id, string device, int button = 1) =>
		$$"""
		{ "kind": "button", "id": "{{id}}", "layer": "main", "source": { "kind": "button", "device": "{{device}}", "button": {{button}} },
		  "target": { "kind": "outputButton", "output": "vjoy", "button": {{button}} } }
		""";

	[Fact]
	public void SameProductAndInstance_IsCertain_WhateverTheIds()
	{
		var profile = Devices($"\"left\": {Device("Left", StickProduct, Instance(1))}");
		var file = Devices($"\"stickA\": {Device("A", StickProduct, Instance(1))}, \"stickB\": {Device("B", StickProduct, Instance(2))}");
		var pair = Assert.Single(DeviceFileJoin.Pair(profile, file));
		Assert.Equal(("left", "stickA", DevicePairKind.Certain), (pair.Alias, pair.FileAlias, pair.Kind));
		Assert.Equal(["stickA", "stickB"], pair.Candidates);
	}

	[Fact]
	public void OnlyTheProduct_HasToBeConfirmed()
	{
		var profile = Devices($"\"left\": {Device("Left", StickProduct, Instance(1))}");
		var file = Devices($"\"stick\": {Device("A", StickProduct, Instance(9))}");
		var pair = Assert.Single(DeviceFileJoin.Pair(profile, file));
		Assert.Equal(("stick", DevicePairKind.ToConfirm), (pair.FileAlias, pair.Kind));
	}

	[Fact]
	public void TheSameIdWithOtherHardware_IsNoPair()
	{
		var profile = Devices($"\"stick\": {Device("Pedals", PedalProduct, Instance(1))}");
		var file = Devices($"\"stick\": {Device("A", StickProduct, Instance(1))}");
		var pair = Assert.Single(DeviceFileJoin.Pair(profile, file));
		Assert.Equal((null, DevicePairKind.Added), (pair.FileAlias, pair.Kind));
	}

	[Fact]
	public void TwoOfAProduct_AreProposedInOrder_AndNeverTwice()
	{
		var profile = Devices($"\"a\": {Device("A", StickProduct)}, \"b\": {Device("B", StickProduct)}, \"c\": {Device("C", StickProduct)}");
		var file = Devices($"\"one\": {Device("1", StickProduct)}, \"two\": {Device("2", StickProduct)}");
		var pairs = DeviceFileJoin.Pair(profile, file);
		Assert.Equal(["one", "two", null], pairs.Select(static pair => pair.FileAlias));
		Assert.All(pairs, static pair => Assert.Equal(DevicePairKind.ToConfirm, pair.Kind));
	}

	[Fact]
	public void ACertainPair_IsNotTakenByAGuess()
	{
		var profile = Devices($"\"a\": {Device("A", StickProduct, Instance(5))}, \"b\": {Device("B", StickProduct, Instance(2))}");
		var file = Devices($"\"one\": {Device("1", StickProduct, Instance(2))}");
		var pairs = DeviceFileJoin.Pair(profile, file);
		Assert.Equal([null, "one"], pairs.Select(static pair => pair.FileAlias));
		Assert.Equal([DevicePairKind.ToConfirm, DevicePairKind.Certain], pairs.Select(static pair => pair.Kind));
	}

	[Fact]
	public void AnotherSystem_FitsByProductOnly()
	{
		var profile = Devices($"\"a\": {Device("A", StickProduct, Instance(1))}");
		var file = Devices($"\"one\": {Device("1", StickProduct, Instance(1), system: "linux")}");
		Assert.Equal(DevicePairKind.ToConfirm, Assert.Single(DeviceFileJoin.Pair(profile, file)).Kind);
	}

	[Fact]
	public void Choose_FreesTheDeviceForTheOther()
	{
		var profile = Devices($"\"a\": {Device("A", StickProduct)}, \"b\": {Device("B", StickProduct)}");
		var file = Devices($"\"one\": {Device("1", StickProduct)}");
		var pairs = DeviceFileJoin.Choose(DeviceFileJoin.Pair(profile, file), "b", "one");
		Assert.Equal([null, "one"], pairs.Select(static pair => pair.FileAlias));
	}

	[Fact]
	public void Differences_ListWhereAnAxisRestsElsewhere()
	{
		var profile = Devices($"\"a\": {Device("A", StickProduct, Instance(1), more: """, "axes": { "slider1": { "neutral": { "kind": "min" } }, "x": { "neutral": { "kind": "center" } }, "z": { "name": "Twist" } }""")}");
		var file = Devices($"\"one\": {Device("1", StickProduct, Instance(1), more: """, "axes": { "Slider1": { "neutral": { "kind": "max" } }, "y": { "neutral": { "kind": "value", "value": 0.5 } } }""")}");
		var differences = DeviceFileJoin.Differences(profile, file, DeviceFileJoin.Pair(profile, file));
		Assert.Equal([Axis.Y, Axis.Slider1], differences.Select(static difference => difference.Axis));
		Assert.Equal((null, NeutralKind.Value), (differences[0].InProfile, differences[0].InFile!.Kind));
		Assert.Equal((NeutralKind.Min, NeutralKind.Max), (differences[1].InProfile!.Kind, differences[1].InFile!.Kind));
	}

	[Fact]
	public void Join_TakesTheFilesIds_AndTheFileWins()
	{
		var profile = Profile(
			$"\"left\": {Device("My left", StickProduct, Instance(1), more: """, "axes": { "x": { "name": "Roll", "neutral": { "kind": "min" } }, "y": { "name": "Pitch" } }, "buttons": { "1": { "name": "Trigger" } }, "ui": { "order": 2, "zones": [1] }""")}",
			Route("fire", "left"));
		var file = Devices($"\"stickA\": {Device("Shared left", StickProduct, Instance(1), more: """, "axes": { "X": { "neutral": { "kind": "max" } } }, "ui": { "order": 0 }""")}");
		var joined = DeviceFileJoin.Join(profile, "my.devices.json", file, DeviceFileJoin.Pair(profile.Devices, file));

		Assert.Null(joined.Profile.Devices);
		Assert.Equal("my.devices.json", joined.Profile.DeviceFile);
		Assert.Equal("stickA", ((DeviceButtonSourceDto)((ButtonRouteDto)joined.Profile.Routes!.Value[0]).Source).Device);
		Assert.Equal("stickA", joined.Renamed["left"]);

		var device = Assert.Single(joined.Devices).Value;
		Assert.Equal("Shared left", device.Name);
		var x = Assert.Single(device.Axes!, static axis => axis.Key == "X").Value;
		Assert.Equal((NeutralKind.Max, "Roll"), (x.Neutral!.Kind, x.Name));
		Assert.Equal("Pitch", device.Axes!["y"].Name);
		Assert.Equal("Trigger", device.Buttons!["1"].Name);
		Assert.Equal("""{"order":0,"zones":[1]}""", device.Ui!.ToJsonString());

		// The result can be loaded with the file.
		var loaded = LoadedProfile.FromDocument(joined.Profile, _ => new() { FormatVersion = 1, FileKind = "devices", Devices = joined.Devices });
		Assert.DoesNotContain(ProfileValidator.Validate(loaded), static problem => problem.Severity == ProblemSeverity.Error);
	}

	[Fact]
	public void Join_AddsWhatTheFileLacks_UnderAFreeId()
	{
		var profile = Profile(
			$"\"stick\": {Device("Pedals", PedalProduct, Instance(1))}, \"other\": {Device("Left", StickProduct, Instance(2))}",
			$"{Route("brake", "stick")}, {Route("fire", "other", 2)}");
		var file = Devices($"\"stick\": {Device("Shared stick", StickProduct, Instance(2))}");
		var joined = DeviceFileJoin.Join(profile, "f.json", file, DeviceFileJoin.Pair(profile.Devices, file));

		Assert.Equal(["stick", "stick2"], joined.Devices.Keys);
		Assert.Equal("Pedals", joined.Devices["stick2"].Name);
		var sources = joined.Profile.Routes!.Value.Select(static route => ((DeviceButtonSourceDto)((ButtonRouteDto)route).Source).Device);
		Assert.Equal(["stick2", "stick"], sources);
	}

	[Fact]
	public void Join_WithANewFile_AddsEverything_AndChangesNoId()
	{
		var profile = Profile($"\"left\": {Device("Left", StickProduct, Instance(1))}", Route("fire", "left"));
		var joined = DeviceFileJoin.Join(profile, "new.devices.json", null, DeviceFileJoin.Pair(profile.Devices, null));
		Assert.Empty(joined.Renamed);
		Assert.Equal(ProfileJson.Write(new DeviceFileDocument { FormatVersion = 1, FileKind = "devices", Devices = profile.Devices }),
			ProfileJson.Write(new DeviceFileDocument { FormatVersion = 1, FileKind = "devices", Devices = joined.Devices }));
	}

	[Fact]
	public void Rewrite_SwapsTwoIds_AndLeavesOutputsAlone()
	{
		var profile = Profile(
			$"\"a\": {Device("A", StickProduct)}, \"vjoy\": {Device("B", PedalProduct)}",
			$"{Route("one", "a")}, {Route("two", "vjoy", 2)}");
		var changed = DeviceFileJoin.Rewrite(profile, new Dictionary<string, string> { ["a"] = "vjoy", ["vjoy"] = "a" });
		var routes = changed.Routes!.Value.Cast<ButtonRouteDto>().ToList();
		Assert.Equal(["vjoy", "a"], routes.Select(static route => ((DeviceButtonSourceDto)route.Source).Device));
		Assert.All(routes, static route => Assert.Equal("vjoy", ((OutputButtonTargetDto)route.Target).Output));
	}

	[Fact]
	public void Uses_CountsTheSourcesThatNameTheDevice()
	{
		var profile = Profile($"\"a\": {Device("A", StickProduct)}, \"b\": {Device("B", PedalProduct)}", $"{Route("one", "a")}, {Route("two", "a", 2)}");
		Assert.Equal(2, DeviceFileJoin.Uses(profile, "A"));
		Assert.Equal(0, DeviceFileJoin.Uses(profile, "b"));
	}

	[Fact]
	public void Leave_CopiesTheDevicesBack()
	{
		var file = Devices($"\"stick\": {Device("Shared", StickProduct)}");
		var profile = Profile(string.Empty, Route("fire", "stick")) with { Devices = null, DeviceFile = "f.json" };
		var left = DeviceFileJoin.Leave(profile, file);
		Assert.Null(left.DeviceFile);
		Assert.Same(file, left.Devices);
	}

	// ---- Settings of custom types ----

	private static readonly CustomKinds _Kinds = CustomKinds.FromSchemas(
	[
		new()
		{
			Type = "test.rumble", Category = CustomCategories.Modifier,
			Properties = [new() { Name = "on", Value = CustomValueKinds.InputDevice }, new() { Name = "label", Value = CustomValueKinds.Text }],
		},
	]);

	private static string Custom(string type) =>
		$$"""{ "kind": "axis", "id": "custom", "layer": "main", "source": { "kind": "axis", "device": "a", "axis": "x" }, "target": { "output": "vjoy", "axis": "x" }, "modifier": { "kind": "custom", "type": "{{type}}", "values": { "on": "b", "label": "b" } } }""";

	private static string? Value(ProfileDocument profile, string name) =>
		JsonNode.Parse(ProfileJson.Write(profile))!["routes"]![0]!["modifier"]!["values"]![name]!.GetValue<string>();

	[Fact]
	public void Uses_CountsADeviceThatASettingOfACustomTypeNames()
	{
		var profile = Profile($"\"a\": {Device("A", StickProduct)}, \"b\": {Device("B", PedalProduct)}", Custom("test.rumble"));

		// Only the setting that is a device, and not a text that happens to be the same.
		Assert.Equal(1, DeviceFileJoin.Uses(profile, "b", _Kinds));
		Assert.Equal(1, DeviceFileJoin.Uses(profile, "b", _Kinds, guesses: true));
		Assert.Equal(0, DeviceFileJoin.Uses(profile, "b"));
	}

	[Fact]
	public void Uses_OfATypeThatNobodyKnows_CountsEveryTextWhenAsked()
	{
		var profile = Profile($"\"a\": {Device("A", StickProduct)}, \"b\": {Device("B", PedalProduct)}", Custom("test.unknown"));
		Assert.Equal(2, DeviceFileJoin.Uses(profile, "b", _Kinds, guesses: true));
		Assert.Equal(2, DeviceFileJoin.Uses(profile, "b", guesses: true));
		Assert.Equal(0, DeviceFileJoin.Uses(profile, "b", _Kinds));
	}

	[Fact]
	public void Rewrite_ChangesTheDeviceInASettingOfACustomType_AndNoOtherText()
	{
		var profile = Profile($"\"a\": {Device("A", StickProduct)}, \"b\": {Device("B", PedalProduct)}", Custom("test.rumble"));
		var changed = DeviceFileJoin.Rewrite(profile, new Dictionary<string, string> { ["b"] = "pedals" }, _Kinds);
		Assert.Equal(("pedals", "b"), (Value(changed, "on"), Value(changed, "label")));

		// A type that isn't known stays as it is.
		var unknown = Profile($"\"a\": {Device("A", StickProduct)}, \"b\": {Device("B", PedalProduct)}", Custom("test.unknown"));
		Assert.Equal("b", Value(DeviceFileJoin.Rewrite(unknown, new Dictionary<string, string> { ["b"] = "pedals" }, _Kinds), "on"));
	}
}
