namespace SharpSticks.ProfileEditor;

/// <summary>What the graph of a smoothing tries it on. <see cref="Last"/> is what really came in.</summary>
public enum SmoothingSignal
{
	Last,
	Jump,
	Spikes,
	Jitter,
}

/// <summary>Made-up inputs over three seconds, from 0 to 1. Always the same ones, so that two settings can be compared.</summary>
public static class SmoothingSignals
{
	public const double StepMs = 4.0;
	public const int LengthMs = 3000;
	public const int Count = (int)(LengthMs / StepMs) + 1;

	/// <summary>How many there are, each one wider than the one before.</summary>
	public const int Spikes = 5;

	private const double SpikeEvery = LengthMs / (double)Spikes;

	public static int SpikeMs(int spike) => 12 * (spike + 1);
	public static double SpikeStart(int spike) => SpikeEvery * (spike + 0.5);

	/// <summary>In the order of the page, with what each one is.</summary>
	public static readonly (SmoothingSignal Signal, string Name, string Tip)[] All =
	[
		(SmoothingSignal.Last, "Last 3 s", "What really came in during the last 3 seconds. It stays still while you change something here."),
		(SmoothingSignal.Jump, "Jump", "A sudden change, up and down."),
		(SmoothingSignal.Spikes, "Spikes", "Spikes of 12, 24, 36, 48 and 60 ms."),
		(SmoothingSignal.Jitter, "Jitter", "A trembling stick that is moved once."),
	];

	public static void Fill(SmoothingSignal signal, Span<double> values)
	{
		var seed = 5L;
		var tremble = 0.0;
		for (var index = 0; index < values.Length; index++)
		{
			var ms = index * StepMs;
			if (signal == SmoothingSignal.Jitter && index % 2 == 0)
			{
				seed = seed * 16807 % int.MaxValue;
				tremble = (seed / (double)int.MaxValue - 0.5) * 0.08;
			}

			values[index] = At(signal, ms, tremble);
		}
	}

	private static double At(SmoothingSignal signal, double ms, double tremble) => signal switch
	{
		SmoothingSignal.Jump => ms is >= 500.0 and < 1900.0 ? 0.9 : 0.1,
		SmoothingSignal.Spikes => (int)(ms / SpikeEvery) is var spike && ms - SpikeStart(spike) is >= 0.0 and var since && since < SpikeMs(spike) ? 0.9 : 0.3,
		SmoothingSignal.Jitter => tremble + (ms < 1000.0 ? 0.3 : ms < 1250.0 ? 0.3 + (ms - 1000.0) / 250.0 * 0.5 : 0.8),
		_ => double.NaN,
	};
}
