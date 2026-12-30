using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using SharpSticks.Tests.EditorPages;

namespace SharpSticks.Tests;

/// <summary>What the page says of the devices of two versions, when one has them itself and the other takes them from a library.</summary>
public sealed class ChangedDevicesTests
{
	private const string Desk = "My devices.devices.json";

	private static readonly ImmutableSortedDictionary<string, DeviceDto> _Library = LibraryPages.Library;

	/// <summary>All devices are in the profile.</summary>
	private static ProfileDocument Alone(ImmutableSortedDictionary<string, DeviceDto>? devices = null) => EditorProfiles.Change("Flight") with { Devices = devices ?? _Library };

	private static ProfileDocument Following(string own = """{ "left": {}, "right": {}, "pedals": {} }""", ImmutableSortedDictionary<string, DeviceDto>? library = null, string file = Desk) =>
		FollowedDevices.Of(LibraryPages.Following(own) with { DeviceFile = file }, library ?? _Library);

	private static string[] Lines(ProfileDocument before, ProfileDocument after) =>
	[
		..VersionChanges.Compare(new("flight", 1, after), before, after).SelectMany(static item => item.Settings.IsEmpty
			? [$"{item.Kind}, {item.Name}: {item.Change}"]
			: item.Settings.Select(setting => $"{item.Kind}, {item.Name}, {setting.Name}: {(setting.Before is null ? null : $"{setting.Before} → ")}{setting.After}")),
	];

	[Fact]
	public void DevicesThatMoveToALibrary_HaveOnlyTheLineThatSaysSo()
	{
		Assert.Equal(["Devices, Left stick, Settings: only in this profile → from the library", "Devices, Pedals, Settings: only in this profile → from the library",
			"Devices, Right stick, Settings: only in this profile → from the library"], Lines(Alone(), Following()));
		Assert.Equal(["Devices, Left stick, Settings: from the library → only in this profile", "Devices, Pedals, Settings: from the library → only in this profile",
			"Devices, Right stick, Settings: from the library → only in this profile"], Lines(Following(), Alone()));
	}

	[Fact]
	public void OnlyWhatDiffersInEffect_ComesBelowIt()
	{
		var left = _Library["left"];
		string[] names = ["China", "Valley", "Castle", "Pinky", "Wheel", "Paddle", "Dial"];
		var library = _Library.SetItem("left", left with
		{
			Name = "Desk stick",
			Axes = left.Axes!.SetItem("slider1", new() { Name = "Brake lever", Neutral = new() { Kind = NeutralKind.Min } }),
			Identities = left.Identities!.SetItem("windows", left.Identities!["windows"] with { LastSeen = DateTimeOffset.UnixEpoch }),
			Groups = names.Select(static (name, number) => (Id: $"g{number}", Group: new DeviceGroupDto { Kind = DeviceGroupKind.Hat, Name = name })).ToImmutableSortedDictionary(static group => group.Id, static group => group.Group),
		});

		var lines = Lines(Alone(), Following(library: library)).Where(static line => line.StartsWith("Devices, Desk stick, ", StringComparison.Ordinal)).Select(static line => line["Devices, Desk stick, ".Length..]).ToArray();

		Assert.Equal(["Settings: only in this profile → from the library", "Name: Left stick → Desk stick", "Slider 1, rests at: not set → Low end", "Grouped inputs: China, Valley and 5 more added"], lines);
		Assert.Contains("Devices, Left stick, Grouped inputs: China, Valley and 5 more removed", Lines(Following(library: library), Alone()));
	}

	[Fact]
	public void WithTheSameLibrary_OnlyAnotherSourceIsComparedInEffect()
	{
		// The library's own change is none of the profile, and the profile's own names are as before.
		Assert.Empty(Lines(Following(), Following(library: _Library.SetItem("left", _Library["left"] with { Name = "Another" }))));
		Assert.Equal(["Devices, Mine, Name: not named → Mine"], Lines(Following(), Following("""{ "left": {}, "right": { "name": "Mine" }, "pedals": {} }""")));

		var own = $$"""{ "left": {}, "right": {}, "pedals": {{DeviceThings.Write(_Library["pedals"] with { From = DeviceOrigin.Profile })}} }""";
		Assert.Equal(["Devices, Pedals, Settings: from the library → only in this profile"], Lines(Following(), Following(own)));
	}

	[Fact]
	public void DevicesThatStayInTheProfile_AreNoChange_WhenItGetsALibrary()
	{
		var own = _Library.ToImmutableSortedDictionary(static device => device.Key, static device => device.Value with { From = DeviceOrigin.Profile });
		var after = FollowedDevices.Of(EditorProfiles.Change("Flight") with { DeviceFile = Desk, Devices = own }, _Library);

		Assert.Empty(Lines(Alone(), after));
		Assert.Null(VersionText.About(Alone(), after));
	}

	[Fact]
	public void AnotherLibrary_IsNamedWithoutTheEndingOfItsFile() =>
		Assert.Equal(["Other, Device library, : library → My devices"], Lines(Following(file: DeviceLibrary.FileName), Following()));

	[Fact]
	public void TheNameOfAVersion_CountsTheDevicesWithALine()
	{
		Assert.Equal("3 devices", VersionText.About(Alone(), Following()));
		// The app compares what is stored, without the library.
		Assert.Equal("3 devices", VersionText.About(ProfileJson.Parse(ProfileJson.Write(Alone())), ProfileJson.Parse(ProfileJson.Write(Following()))));
	}

	[Fact]
	public void TakeBack_GivesTheDeviceItsOwnSettings_AsInThatVersion()
	{
		var then = Alone(_Library.SetItem("left", _Library["left"] with { Name = "Old stick" }));
		var now = Following();
		var item = VersionChanges.Compare(new("flight", 1, now), then, now).Single(static item => item.Key.Id == "left");

		var result = ProfileDiff.Apply(now, VersionChanges.TakeBack(now, then, item));

		Assert.Equal(("Old stick", DeviceOrigin.Profile), (result.Devices!["left"].Name, FollowedDevices.Stored(result).Devices!["left"].From));
		Assert.Equal(_Library["left"].Buttons!.Count, result.Devices!["left"].Buttons!.Count);
		Assert.Equal(["pedals", "right"], VersionChanges.Compare(new("flight", 1, result), then, result).Select(static item => item.Key.Id));
	}

	[Fact]
	public void TakeBack_LetsADeviceFollowAgain_OnlyWhereItsLibraryIs()
	{
		var mine = _Library["pedals"] with { Name = "Mine" };
		var now = Following($$"""{ "left": {}, "right": {}, "pedals": {{DeviceThings.Write(mine with { From = DeviceOrigin.Profile })}} }""");
		var item = Assert.Single(VersionChanges.Compare(new("flight", 1, now), Following(), now));
		var result = ProfileDiff.Apply(now, VersionChanges.TakeBack(now, Following(), item));
		Assert.Empty(Lines(Following(), result));
		Assert.Equal("Pedals", result.Devices!["pedals"].Name);

		// Without a library here, it gets the settings that it had, and has nothing to take back after that.
		var alone = Alone(_Library.SetItem("pedals", mine));
		var back = ProfileDiff.Apply(alone, [ShownChanges.Restore(alone, Following(), "pedals")!]);
		Assert.Equal((null, "Pedals"), (back.DeviceFile, back.Devices!["pedals"].Name));
		Assert.Null(ShownChanges.Restore(back, Following(), "pedals"));
	}

	[Fact]
	public void AnIgnoredDevice_StaysOne()
	{
		var before = FollowedDevices.Of(Alone(_Library.SetItem("pedals", _Library["pedals"] with { Ignored = true })), null);
		Assert.DoesNotContain(Lines(before, Following("""{ "left": {}, "right": {}, "pedals": { "ignored": true } }""")), static line => line.Contains("Pedals", StringComparison.Ordinal));
		Assert.Contains("Devices, Pedals, Ignored: yes → no", Lines(before, Following()));
	}
}
