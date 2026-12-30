using System.Collections.Immutable;
using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;

namespace SharpSticks.Tests;

/// <summary>Zones that lie on each other in the shapes they are drawn in, and where the parts of a stick go then.</summary>
public sealed class ZoneCoverTests
{
	private static PictureZone Square(double x, double y, double width, double height) => new() { Id = "square", X = x, Y = y, Width = width, Height = height };
	private static PictureZone Round(double x, double y, double width, double height) => Square(x, y, width, height) with { Shape = PictureZoneShape.Ellipse };

	private static bool Overlap(PictureZone one, PictureZone other)
	{
		var overlap = ZoneCover.Overlap(one, other);
		Assert.Equal(overlap, ZoneCover.Overlap(other, one));
		return overlap;
	}

	[Fact]
	public void TheCornerOfARoundZone_IsNotPartOfIt()
	{
		var corner = Square(0.0, 0.0, 0.05, 0.05);
		Assert.True(Overlap(Square(0.0, 0.0, 0.4, 0.4), corner));
		Assert.False(Overlap(Round(0.0, 0.0, 0.4, 0.4), corner));
		Assert.True(Overlap(Round(0.0, 0.0, 0.4, 0.4), Square(0.0, 0.0, 0.07, 0.07)));

		// One inside of the other, and one that only touches.
		Assert.True(Overlap(Round(0.0, 0.0, 0.4, 0.4), Round(0.19, 0.19, 0.02, 0.02)));
		Assert.False(Overlap(Square(0.0, 0.0, 0.2, 0.2), Square(0.2, 0.0, 0.2, 0.2)));
		Assert.False(Overlap(Round(0.0, 0.0, 0.2, 0.2), Round(0.15, 0.15, 0.2, 0.2)));
		Assert.True(Overlap(Round(0.0, 0.0, 0.2, 0.2), Round(0.13, 0.13, 0.2, 0.2)));
	}

	/// <summary>Against points all over them.</summary>
	[Fact]
	public void AnyTwoZones_OverlapWhereTheyShareAPoint()
	{
		var random = new Random(3);
		var overlaps = 0;
		for (var round = 0; round < 300; round++)
		{
			PictureZone Any() => Square(random.NextDouble() * 0.6, random.NextDouble() * 0.6, 0.05 + random.NextDouble() * 0.35, 0.05 + random.NextDouble() * 0.35)
				with { Shape = random.Next(2) == 0 ? PictureZoneShape.Ellipse : PictureZoneShape.Rectangle };
			var (one, other) = (Any(), Any());
			var overlap = Overlap(one, other);
			overlaps += overlap ? 1 : 0;

			// The points can miss what they share, so that is only asked of slightly larger ones.
			Assert.True(overlap || !Share(one, other), $"{one} {other}");
			Assert.True(!overlap || Share(Larger(one), Larger(other)), $"{one} {other}");
		}

		Assert.InRange(overlaps, 50, 250);

		static PictureZone Larger(PictureZone zone) => zone with { X = zone.X - 0.02, Y = zone.Y - 0.02, Width = zone.Width + 0.04, Height = zone.Height + 0.04 };

		static bool Share(PictureZone one, PictureZone other)
		{
			for (var x = -0.02; x < 1.02; x += 0.01)
			{
				for (var y = -0.02; y < 1.02; y += 0.01)
				{
					if (Has(one, x, y) && Has(other, x, y))
					{
						return true;
					}
				}
			}

			return false;
		}

		static bool Has(PictureZone zone, double x, double y)
		{
			var (alongX, alongY) = ((x - zone.X) / zone.Width * 2.0 - 1.0, (y - zone.Y) / zone.Height * 2.0 - 1.0);
			return zone.Shape == PictureZoneShape.Ellipse ? alongX * alongX + alongY * alongY < 1.0 : Math.Max(Math.Abs(alongX), Math.Abs(alongY)) < 1.0;
		}
	}

	private static readonly PictureZone Stick = Square(0.2, 0.2, 0.5, 0.5);
	private static readonly ImmutableArray<GroupPart> Parts = GroupParts.Of(DeviceGroupKind.Thumbstick);

	private static string Signs(PictureZone whole, params PictureZone[] above) =>
		string.Join(' ', PartPlaces.OfSigns(whole, DeviceGroupKind.Thumbstick, Parts, 0.04, 0.04, above).Select(static sign => sign is var (x, y) ? FormattableString.Invariant($"{x},{y}") : "none"));

	/// <summary>Covers the symbol at a place, and nothing else.</summary>
	private static PictureZone On(double x, double y, PictureZone? whole = null) => PartPlaces.At(whole ?? Stick, (x, y), 0.06, 0.06);

	[Fact]
	public void ASymbolThatIsCovered_LooksForAnotherPlace()
	{
		Assert.Equal("0,1 -1,0 1,-1 0,0", Signs(Stick));
		Assert.Equal("0,-1 -1,0 1,-1 0,0", Signs(Stick, On(0, 1)));
		Assert.Equal("0,1 1,0 1,-1 0,0", Signs(Stick, On(-1, 0)));
		Assert.Equal("0,1 -1,0 -1,-1 0,0", Signs(Stick, On(1, -1)));
		Assert.Equal("0,1 -1,0 1,1 0,0", Signs(Stick, On(1, -1), On(-1, -1)));
		Assert.Equal("0,1 -1,0 -1,1 0,0", Signs(Stick, On(1, -1), On(-1, -1), On(1, 1)));

		// None is left.
		Assert.Equal("0,1 -1,0 1,-1 none", Signs(Stick, On(0, 0)));
		Assert.Equal("none none none none", Signs(Stick, Square(0.1, 0.1, 0.7, 0.7)));
	}

	[Fact]
	public void InARoundZone_TheCornersAreNearer()
	{
		var round = Stick with { Shape = PictureZoneShape.Ellipse };
		Assert.Equal("0,1 -1,0 0.8,-0.8 0,0", Signs(round));
		Assert.Equal("0,1 -1,0 -0.8,-0.8 0,0", Signs(round, On(0.8, -0.8)));

		// The symbol is in the corner of the square around a round zone, but not on that zone itself.
		var beside = Square(0.59, 0.19, 0.2, 0.2);
		Assert.Equal("0,1 -1,0 -0.8,-0.8 0,0", Signs(round, beside with { Y = 0.14 }));
		Assert.Equal("0,1 -1,0 0.8,-0.8 0,0", Signs(round, beside with { Y = 0.14, Shape = PictureZoneShape.Ellipse }));
	}

	[Fact]
	public void OtherControls_HaveOnePlaceForEachSymbol()
	{
		ImmutableArray<GroupPart> stages = [GroupParts.Stage(1), GroupParts.Stage(2)];
		Assert.Equal([(-1.0, 0.0), (1.0, 0.0)], PartPlaces.OfSigns(Stick, DeviceGroupKind.Stages, stages, 0.04, 0.04, []));
		Assert.Equal([null, (1.0, 0.0)], PartPlaces.OfSigns(Stick, DeviceGroupKind.Stages, stages, 0.04, 0.04, [On(-1, 0)]));
	}
}
