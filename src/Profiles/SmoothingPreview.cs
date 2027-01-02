namespace SharpSticks.Profiles;

/// <summary>What a smoothing makes of values over time, for a graph. It runs the filter of the library.</summary>
public static class SmoothingPreview
{
	/// <summary>A day. A number that somebody is still typing can be anything.</summary>
	private const double MostMs = 86_400_000.0;

	/// <param name="smoothing">The settings. Numbers outside of their limits are moved to the nearest that is allowed.</param>
	/// <param name="values">What comes in, from 0 at one end of the axis to 1 at the other. NaN at the beginning: nothing yet.</param>
	/// <param name="stepMs">From one value to the next.</param>
	/// <param name="results">What goes out, one for each value.</param>
	public static void Run(SmoothingDto smoothing, ReadOnlySpan<double> values, double stepMs, Span<double> results)
	{
		var filter = Filter(smoothing);
		for (var index = 0; index < values.Length; index++)
		{
			results[index] = double.IsNaN(values[index]) ? double.NaN : filter.Step(values[index], stepMs / 1000.0);
		}
	}

	/// <summary>After how many milliseconds a jump from one end to the other has done 90 % of its way.</summary>
	/// <param name="smoothing">The settings.</param>
	/// <param name="mostMs">It isn't looked for any longer than this.</param>
	/// <param name="isDown">From the upper end to the lower one. Otherwise up.</param>
	/// <returns>Null if it takes longer.</returns>
	public static int? JumpMs(SmoothingDto smoothing, int mostMs, bool isDown = false)
	{
		var filter = Filter(smoothing);
		filter.Start(isDown ? 1.0 : 0.0);
		for (var ms = 0; ms <= mostMs; ms++)
		{
			var now = filter.Step(isDown ? 0.0 : 1.0, ms == 0 ? 0.0 : 0.001);
			if (isDown ? now <= 0.1 : now >= 0.9)
			{
				return ms;
			}
		}

		return null;
	}

	private static SmoothingFilter Filter(SmoothingDto smoothing) => new((smoothing with
	{
		IgnoreSpikesMs = Limited(smoothing.IgnoreSpikesMs, Smoothing.LongestSpike.TotalMilliseconds),
		OverMs = Limited(smoothing.OverMs, MostMs),
		FollowFastMoves = Limited(smoothing.FollowFastMoves, 1.0),
		FallingMs = Limited(smoothing.FallingMs, MostMs),
		FullTravelMs = Limited(smoothing.FullTravelMs, MostMs),
	}).ToSmoothing(null), travel: 1.0);

	private static double? Limited(double? value, double most) => value is { } number ? Math.Clamp(number, 0.0, most) : null;
}
