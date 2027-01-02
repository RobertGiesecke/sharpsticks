namespace SharpSticks.Profiles;

// Curves through points, see PointCurveDto.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		/// <returns>Null for everything else.</returns>
		private static ModifierDto? ToPoints(IAxisModifier modifier) => modifier is PointsCurve curve ? PointCurveDto.Of(curve) : null;
	}
}
