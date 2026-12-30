using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>How large the symbol of a part is in its zone on a picture, see <see cref="PartSign"/>.</summary>
public static class ZoneSign
{
	/// <summary>In pixels. A smaller symbol would only be a speck.</summary>
	private const double Least = 8.0;

	private const double Margin = 2.0;

	/// <summary>The box of a symbol, as large as in the lists. The symbol itself is ten of these fourteen pixels high.</summary>
	private const double LargestBox = 14.0;

	private const double BoxOfSign = 1.4;

	/// <summary>The dot of a press is so much smaller than its box, see <see cref="PartSign"/>.</summary>
	private const double BoxOfDot = 14.0 / 5.2;

	private const double LeastDot = 3.0;
	private const double LargestSmallDot = 4.0;

	/// <param name="side">The shorter side of the zone, in pixels.</param>
	/// <param name="across">How many symbols are next to each other in it. A single one fills the zone up to its margin.</param>
	/// <param name="isDot">It is only a dot, which can be made out where an arrow or a number can not.</param>
	/// <returns>The side of the box to draw it in. 0 if there is no room for a symbol.</returns>
	public static double BoxIn(double side, int across, bool isDot = false)
	{
		// A zone of 11.6 pixels is one of 12.
		var room = across > 1 ? side / across : Math.Round(side) - 2.0 * Margin;
		return room >= Least ? Math.Min(LargestBox, room * BoxOfSign)
			: isDot && Math.Round(side) >= Least ? Math.Clamp(room - 1.0, LeastDot, LargestSmallDot) * BoxOfDot
			: 0.0;
	}

	/// <summary>How high a symbol is, without the box around it. 0 if there is no room for one.</summary>
	/// <inheritdoc cref="BoxIn"/>
	public static double SizeIn(double side, int across) => BoxIn(side, across) / BoxOfSign;

	/// <summary>How many symbols a zone for a whole control has next to each other: three in a cross or a stack, but all stages of a button.</summary>
	public static int Across(DeviceGroupKind kind, int parts) => kind == DeviceGroupKind.Stages ? Math.Max(3, parts) : 3;
}
