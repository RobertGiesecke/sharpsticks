using SharpSticks.ProfileEditor;

namespace SharpSticks.Tests;

/// <summary>The square that resizes a zone of a picture is never in the way of another zone.</summary>
public sealed class ZoneGripTests
{
	private static readonly LabelRect _Middle = new(100, 100, 10, 10);

	private static LabelRect At(int x, int y, double gap = 1.0) => new(100 + x * (10 + gap), 100 + y * (10 + gap), 10, 10);

	[Fact]
	public void Alone_ItIsAtTheCorner() => Assert.Equal(new LabelRect(110, 110, 9, 9), ZoneGrip.Place(_Middle, []));

	[Fact]
	public void InACross_ItIsBetweenTheArms()
	{
		LabelRect[] cross = [At(0, -1), At(1, 0), At(0, 1), At(-1, 0)];

		Assert.Equal(new LabelRect(110, 110, 9, 9), ZoneGrip.Place(_Middle, cross));
	}

	/// <summary>Drawn by hand, the arms are a little larger than the middle and stand a little further out.</summary>
	[Fact]
	public void BesideLargerZones_ItMovesAwayFromTheCorner()
	{
		LabelRect[] cross = [new(112, 98, 12, 14), new(98, 112, 14, 12)];

		var grip = ZoneGrip.Place(_Middle, cross);

		Assert.Equal(new LabelRect(112, 112, 9, 9), grip);
		Assert.DoesNotContain(cross, zone => zone.Overlaps(grip));
	}

	[Theory]
	[InlineData(10, 5)]
	[InlineData(6, 4)]
	[InlineData(40, 9)]
	public void WithZonesAllAround_ItIsInTheZoneItself(double size, double side)
	{
		var zone = new LabelRect(100, 100, size, size);

		Assert.Equal(new LabelRect(100 + size - side, 100 + size - side, side, side), ZoneGrip.Place(zone, [new(100 + size, 100 + size, 30, 30)]));
	}
}
