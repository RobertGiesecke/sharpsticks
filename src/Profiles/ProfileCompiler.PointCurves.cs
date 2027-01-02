namespace SharpSticks.Profiles;

// Curves through points, see PointCurveDto.
public static partial class ProfileCompiler
{
	private sealed partial class Compiler
	{
		/// <param name="tuneId">Its name for live tuning, see <see cref="CurveTunes"/>. Null: its points stay as they are.</param>
		//TODO: also for a graph, where IsLenient says that points in the wrong order must not throw. CurveTunes.With only knows numbers, not points.
		private IAxisModifier ToPointCurve(PointCurveDto curve, string? tuneId) => throw NotBuiltYet.Of("A curve with points");
	}
}
