using System.Collections.Immutable;
using SharpSticks.Profiles;
using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests;

/// <summary>The lines of "Which device is …?" while devices are plugged in and pulled out.</summary>
public sealed class DevicesChoicesTests
{
	private static readonly DevicesChoice Left = new("hw/left", "Left", "assigned now"), Right = new("hw/right", "Right", "is Right stick, the two swap"), Pedals = new("hw/pedals", "Pedals", "not in this profile");

	private static ImmutableArray<DevicesChoice> Follow(ImmutableArray<DevicesChoice> shown, params ImmutableArray<DevicesChoice> now) => DevicesChoices.Follow(shown, now, "unplugged");

	[Fact]
	public void ADevicePluggedIn_StandsAtTheEnd_WhereverTheAppHasIt() =>
		Assert.Equal([Left, Right, Pedals], Follow([Left, Right], Pedals, Left, Right));

	[Fact]
	public void ADevicePulledOut_KeepsItsPlaceAndSaysSo() =>
		Assert.Equal([Left with { Note = "unplugged", IsGone = true }, Right], Follow([Left, Right], Right));

	[Fact]
	public void ADeviceThatIsBack_CanBeChosenAgain_InItsPlace() =>
		Assert.Equal([Left, Right], Follow(Follow([Left, Right], Right), Right, Left));

	[Fact]
	public void WhatALineSays_IsAsItIsNow()
	{
		var free = Right with { Note = "not in this profile" };
		Assert.Equal([Left, free], Follow([Left, Right], Left, free));
	}

	[Fact]
	public void TheKeyOfADevice_StaysWhenItsNumberChanges()
	{
		var device = new ConnectedDevice { ProductName = "Stick", InstanceGuid = Guid.Parse("11111111-e31a-11f0-8003-444553540000"), Number = 3 };

		Assert.Equal(DevicesChoices.HardwareKey(device), DevicesChoices.HardwareKey(device with { Number = 0 }));
		Assert.NotEqual(DevicesChoices.HardwareKey(device), DevicesChoices.HardwareKey(device with { InstanceGuid = Guid.Empty }));
	}

	[Fact]
	public void WithoutAnInstanceId_TheNumberTellsDevicesApart()
	{
		var device = new ConnectedDevice { ProductName = "Stick", Number = 3 };

		Assert.NotEqual(DevicesChoices.HardwareKey(device), DevicesChoices.HardwareKey(device with { Number = 4 }));
	}
}
