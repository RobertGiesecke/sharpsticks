namespace SharpSticks.Profiles;

// Curves through points, see PointCurveDto.
public static partial class ProfileScript
{
	private sealed partial class Writer
	{
		private static string Points(PointCurveDto curve) => Create("PointsCurve",
			Setting("Points", List(curve.Points.OrEmpty().Select(static point => $"new({ScriptNames.Number(point.In)}, {ScriptNames.Number(point.Out)})"))),
			Setting("Rounded", curve.Rounded),
			Setting("SameOnBothSides", curve.SameOnBothSides));
	}
}
