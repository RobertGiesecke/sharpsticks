namespace SharpSticks.Profiles;

// Curves through points, see PointCurveDto.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		private string Points(PointCurveDto curve) => throw NotBuilt("a curve with points");
	}
}
