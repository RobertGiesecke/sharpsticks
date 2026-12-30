using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>How a zone of a picture says which light it is.</summary>
public sealed class PictureLightTests
{
	private static readonly PictureLight Light = new("virpil.light", "SharpSticks.Virpil", """{"light":5}""");
	private static readonly PictureZone Zone = new() { Id = "z1", X = 0.1, Y = 0.2, Width = 0.1, Height = 0.1, Button = 3, Light = Light };

	private static DeviceDto Device(params ImmutableArray<PictureZone> zones) =>
		DevicePictures.With(new() { Name = "Stick" }, [new() { Id = "p1", File = new string('a', 64) + ".webp", Width = 800, Height = 600, Zones = zones }]);

	private static ValueOutputDto Output(string json, string type = "virpil.light") => new() { Id = "a", Type = type, Package = "sharpsticks.virpil", Values = (JsonObject)JsonNode.Parse(json)! };

	[Fact]
	public void ALight_IsStoredBesideTheControl()
	{
		var device = Device(Zone, Zone with { Id = "z2", Button = null });

		Assert.Equal([Zone, Zone with { Id = "z2", Button = null }], DevicePictures.Of(device).Single().Zones);
		Assert.Equal("""{"type":"virpil.light","package":"SharpSticks.Virpil","values":{"light":5}}""", device.Ui!["pictures"]![0]!["zones"]![0]!["light"]!.ToJsonString());
	}

	[Theory]
	[InlineData("{}")]
	[InlineData("5")]
	[InlineData("""{ "type": 5, "values": {} }""")]
	public void WhatIsNoLight_IsLeftOut(string light)
	{
		var device = Device(Zone);
		device.Ui!["pictures"]![0]!["zones"]![0]!["light"] = JsonNode.Parse(light);

		Assert.Equal(Zone with { Light = null }, DevicePictures.Of(device).Single().Zones.Single());
	}

	[Fact]
	public void AnotherControl_LeavesTheLight()
	{
		var other = PictureEdits.Assigned(Zone, "stick", new DeviceButtonSourceDto { Device = "stick", Button = 7 });

		Assert.Equal((7, Light), (other.Button, other.Light));
		Assert.False((Zone with { Button = null }).IsAssigned);
	}

	[Fact]
	public void TheOutput_IsFoundByItsDeviceAndSettings()
	{
		// Without the code of the extension, as here, the settings are all that is known.
		Assert.Equal(Light with { Package = "sharpsticks.virpil" }, PictureLights.Of(Output("""{ "device": "stick", "light": 5 }"""), "stick", CustomKinds.Empty));
		Assert.Null(PictureLights.Of(Output("""{ "device": "other", "light": 5 }"""), "stick", CustomKinds.Empty));

		var document = new ProfileDocument { FormatVersion = 1, Id = "p", Name = "P", ValueOutputs = [Output("""{ "light": 4, "device": "stick" }"""), Output("""{ "light": 5, "device": "stick" }""") with { Id = "b" }] };
		Assert.Equal("b", PictureLights.Find(document, "stick", Light, CustomKinds.Empty)?.Id);
		Assert.Null(PictureLights.Find(document, "stick", Light with { Type = "other.light" }, CustomKinds.Empty));
	}

	[Fact]
	public void SplittingAZone_LeavesTheLightOnOne()
	{
		var group = new DeviceGroupDto
		{
			Kind = DeviceGroupKind.Hat, Name = "Castle",
			Parts = ImmutableSortedDictionary<string, GroupPartDto>.Empty.Add("up", new() { Button = 1 }).Add("down", new() { Button = 2 }),
		};
		var device = Device(Zone with { Button = 1 }) with { Groups = ImmutableSortedDictionary<string, DeviceGroupDto>.Empty.Add("castle", group) };
		var document = new ProfileDocument { FormatVersion = 1, Id = "p", Name = "P", Devices = ImmutableSortedDictionary<string, DeviceDto>.Empty.Add("stick", device) };

		var added = LinkedZones.Add(document, "stick", "p1", "z1", "down");
		Assert.Equal([Light, null], Lights(added));
		var joined = LinkedZones.Join(added, "stick", "p1", "z2");
		Assert.Equal([Light], Lights(joined));
		Assert.Equal([Light, null], Lights(LinkedZones.Split(joined, "stick", "p1", "z2")));

		static IEnumerable<PictureLight?> Lights(ProfileDocument document) => PictureEdits.Of(document, "stick").Single().Zones.Select(static zone => zone.Light);
	}
}
