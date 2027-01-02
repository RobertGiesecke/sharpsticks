namespace SharpSticks.Profiles;

// Curves through points, see PointCurveDto.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		/// <param name="curve">Its points, as they are in the profile.</param>
		/// <param name="tuneId">Its name for live tuning, see <see cref="CurveTunes"/>. Null: its points stay as they are.</param>
		private PointsCurve ToPointCurve(PointCurveDto curve, string? tuneId) =>
			IsLenient ? curve.ToDrawnCurve() : curve.ToCurve() with { Id = tuneId };
	}
}
