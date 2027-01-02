namespace SharpSticks.Profiles;

// Curves through points, see PointCurveDto.
public static partial class ProfileExporter
{
	private sealed partial class Exporter
	{
		//TODO: the library's curve through points.
		/// <returns>Null for everything else.</returns>
		private ModifierDto? ToPoints(IAxisModifier modifier) => null;
	}
}
