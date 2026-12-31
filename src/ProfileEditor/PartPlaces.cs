using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// Where the parts of a control are in a zone for all of it: their symbols, and the zones that "One zone each" makes of
/// a stick. Places go from -1 to 1 in both directions.
/// </summary>
public static class PartPlaces
{
	/// <summary>How far a place at 1 is from the middle, in shares of the zone.</summary>
	public const double Reach = 0.32;

	/// <summary>A corner of a round zone is nearer to its middle.</summary>
	private const double RoundCorner = 0.8;

	/// <summary>The places that a part of a stick can have, the best one first.</summary>
	public static ImmutableArray<(double X, double Y)> OfStick(string part, bool isRound)
	{
		var corner = isRound ? RoundCorner : 1.0;
		return part switch
		{
			"x" => [(0.0, 1.0), (0.0, -1.0)],
			"y" => [(-1.0, 0.0), (1.0, 0.0)],
			"twist" => [(corner, -corner), (-corner, -corner), (corner, corner), (-corner, corner)],
			_ => [(0.0, 0.0)],
		};
	}

	/// <summary>Where the symbols of the parts are, in the order of the parts. Only a stick has more than one place for each.</summary>
	/// <param name="width">The width of a symbol, in shares of the picture.</param>
	/// <param name="height">Its height, in shares of the picture.</param>
	/// <param name="above">The zones that can lie on this one.</param>
	/// <returns>Null for a symbol that has no place left.</returns>
	public static ImmutableArray<(double X, double Y)?> OfSigns(PictureZone whole, DeviceGroupKind kind, ImmutableArray<GroupPart> parts, double width, double height, IReadOnlyCollection<PictureZone> above)
	{
		var usual = LinkedZones.Signs(kind, parts, whole.IsSecondPressLeft);
		return
		[
			..parts.Select((part, index) => ZoneCover.FirstFree(kind == DeviceGroupKind.Thumbstick ? OfStick(part.Key, whole.Shape == PictureZoneShape.Ellipse) : [usual[index]],
				place => At(whole, place, width, height), above, height / width)),
		];
	}

	/// <summary>Something that is as high as wide at a place of a zone, also of a tilted one. A rectangle.</summary>
	public static PictureZone At(PictureZone whole, (double X, double Y) place, double width, double height) => ZoneTilts.OnSurface(new()
	{
		Id = string.Empty, Width = width, Height = height,
		X = whole.X + whole.Width * (0.5 + place.X * Reach) - width / 2.0, Y = whole.Y + whole.Height * (0.5 + place.Y * Reach) - height / 2.0,
	}, whole.Tilt, ZoneTilts.MiddleOf(whole), height / width);
}
