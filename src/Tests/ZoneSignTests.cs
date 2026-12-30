using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>The symbols of the parts in the zones of a picture: at least eight pixels high, or none. A dot can be smaller.</summary>
public sealed class ZoneSignTests
{
	[Theory]
	[InlineData(11.4, 0)]
	[InlineData(11.6, 11.2)]
	[InlineData(12, 11.2)]
	[InlineData(13, 12.6)]
	[InlineData(40, 14)]
	public void One_FillsItsZone_UpToAMargin(double side, double box) => Assert.Equal(box, ZoneSign.BoxIn(side, 1), 3);

	[Theory]
	[InlineData(7.4, 0)]
	[InlineData(7.6, 3)]
	[InlineData(10.9, 4)]
	[InlineData(12, 4.16)]
	[InlineData(40, 5.2)]
	public void ADot_IsThreePixelsWide_InAZoneOfEight(double side, double dot) => Assert.Equal(dot, ZoneSign.BoxIn(side, 1, isDot: true) * 5.2 / 14.0, 3);

	[Theory]
	[InlineData(23.9, 0)]
	[InlineData(24, 11.2)]
	[InlineData(60, 14)]
	public void ThreeInARow_NeedThreeTimesTheRoom(double side, double box) => Assert.Equal(box, ZoneSign.BoxIn(side, 3), 3);

	[Theory]
	[InlineData(DeviceGroupKind.Hat, 9, 3)]
	[InlineData(DeviceGroupKind.Stages, 2, 3)]
	[InlineData(DeviceGroupKind.Stages, 4, 4)]
	[InlineData(DeviceGroupKind.Thumbstick, 4, 3)]
	public void AHatHasThreeAcross_AndStagesAreAllInARow(DeviceGroupKind kind, int parts, int across) => Assert.Equal(across, ZoneSign.Across(kind, parts));
}
