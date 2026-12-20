using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using SharpSticks.Benchmarks;

// Frame-cost harness for Runtime.ProcessFrame.
//
//   run      [--scenario <name>]... [--samples N] [--sample-ms N] [--warmup-ms N] [--core N] [--label text] [--out file.json]
//   merge    <out.json> <run1.json> <run2.json>...
//   compare  <baseline.json> <candidate.json>
//
// Each scenario is warmed up (lets the JIT tier up; harmless under AOT), then measured in
// N samples of a calibrated frame count. Reported per frame: median / min / mean / stddev
// nanoseconds and allocated bytes. A JIT process can settle on different optimized code each
// time it starts, so a comparison should merge several processes per mode; the per-process
// medians are kept so compare can report how far they spread.

return args switch
{
	["compare", var baseline, var candidate] => Compare(baseline, candidate),
	["merge", var output, .. var inputs] when inputs.Length > 0 => Merge(output, inputs),
	["run", .. var rest] => Run(rest),
	[] => Run([]),
	_ => Usage(),
};

static int Usage()
{
	Console.Error.WriteLine("usage: Benchmarks run [--scenario name]... [--samples N] [--sample-ms N] [--warmup-ms N] [--core N] [--label text] [--out file.json]");
	Console.Error.WriteLine("       Benchmarks merge <out.json> <run1.json> <run2.json>...");
	Console.Error.WriteLine("       Benchmarks compare <baseline.json> <candidate.json>");
	Console.Error.WriteLine($"scenarios: {string.Join(", ", Scenario.Names)}");
	return 2;
}

static int Run(string[] args)
{
	var scenarios = new List<string>();
	var samples = 21;
	var sampleMs = 100;
	var warmupMs = 2000;
	string? label = null;
	string? outPath = null;
	int? core = null;
	for (var i = 0; i < args.Length; i++)
	{
		switch (args[i])
		{
			case "--scenario": scenarios.Add(args[++i]); break;
			case "--samples": samples = int.Parse(args[++i]); break;
			case "--sample-ms": sampleMs = int.Parse(args[++i]); break;
			case "--warmup-ms": warmupMs = int.Parse(args[++i]); break;
			case "--label": label = args[++i]; break;
			case "--out": outPath = args[++i]; break;
			case "--core": core = int.Parse(args[++i]); break;
			default: return Usage();
		}
	}

	if (scenarios.Count == 0) scenarios.AddRange(Scenario.Names);

	using var process = Process.GetCurrentProcess();
	try { process.PriorityClass = ProcessPriorityClass.High; } catch { /* best effort */ }
	Thread.CurrentThread.Priority = ThreadPriority.Highest;
	if (core is { } logicalProcessor)
	{
		// Pin only the measuring thread (one core, one cache, no migrations). Pinning the whole
		// process would starve the JIT's background tier-up thread and leave the code at tier 0.
		if (!OperatingSystem.IsWindows())
			throw new PlatformNotSupportedException("--core is implemented for Windows only");
		if (NativeMethods.SetThreadAffinityMask(NativeMethods.GetCurrentThread(), (nint)(1L << logicalProcessor)) == 0)
			throw new InvalidOperationException($"SetThreadAffinityMask failed for core {logicalProcessor}");
	}

	// PublishAot=true also disables dynamic code in plain builds, so ask the JIT directly:
	// NativeAOT compiles nothing at run time.
	var mode = System.Runtime.JitInfo.GetCompiledMethodCount() > 0 ? "jit" : "aot";
	var report = new BenchmarkReport
	{
		Label = label ?? mode,
		Mode = mode,
		Framework = RuntimeInformation.FrameworkDescription,
		Os = RuntimeInformation.OSDescription,
		Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
		ProcessorCount = Environment.ProcessorCount,
		TimestampUtc = DateTime.UtcNow,
		Results = [],
	};

	Console.WriteLine($"{report.Label} [{mode}] {report.Framework} {report.Architecture}{(core is { } c ? $" core {c}" : "")}");
	Console.WriteLine($"{"scenario",-16} {"median ns",10} {"min ns",10} {"mean ns",10} {"stddev",8} {"B/frame",8}  frames/sample");
	foreach (var name in scenarios)
	{
		var result = Measure(name, samples, sampleMs, warmupMs);
		report.Results.Add(result);
		Console.WriteLine(
			$"{result.Scenario,-16} {result.MedianNs,10:F1} {result.MinNs,10:F1} {result.MeanNs,10:F1} {result.StdDevNs,8:F1} {result.AllocatedBytesPerFrame,8:F2}  {result.FramesPerSample}");
	}

	if (outPath is not null)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
		File.WriteAllText(outPath, JsonSerializer.Serialize(report, BenchmarkJsonContext.Default.BenchmarkReport));
		Console.WriteLine($"wrote {outPath}");
	}

	return 0;
}

static ScenarioResult Measure(string name, int samples, int sampleMs, int warmupMs)
{
	using var scenario = Scenario.Create(name);

	// Warm-up: long enough for tiered JIT (incl. dynamic PGO) to settle on the final code.
	var warmupEnd = Stopwatch.GetTimestamp() + warmupMs * Stopwatch.Frequency / 1000;
	var warmupFrames = 0L;
	while (Stopwatch.GetTimestamp() < warmupEnd)
	{
		scenario.Step();
		warmupFrames++;
	}

	// Calibrate frames per sample from a short timed run.
	var calibrationFrames = Math.Max(1000, warmupFrames / Math.Max(1, warmupMs / 10));
	var start = Stopwatch.GetTimestamp();
	for (var i = 0; i < calibrationFrames; i++) scenario.Step();
	var elapsedNs = (Stopwatch.GetTimestamp() - start) * 1e9 / Stopwatch.Frequency;
	var framesPerSample = Math.Max(1000, (long)(sampleMs * 1e6 / (elapsedNs / calibrationFrames)));

	var nsPerFrame = new double[samples];
	long allocated = 0;
	GC.Collect();
	GC.WaitForPendingFinalizers();
	GC.Collect();
	for (var sample = 0; sample < samples; sample++)
	{
		var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
		var sampleStart = Stopwatch.GetTimestamp();
		for (var frame = 0; frame < framesPerSample; frame++) scenario.Step();
		var sampleTicks = Stopwatch.GetTimestamp() - sampleStart;
		allocated += GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
		nsPerFrame[sample] = sampleTicks * 1e9 / Stopwatch.Frequency / framesPerSample;
	}

	GC.KeepAlive(scenario.Checksum());
	return Summarize(
		name,
		scenario.Description,
		framesPerSample,
		(double)allocated / (samples * framesPerSample),
		nsPerFrame,
		runMedianNs: null);
}

static ScenarioResult Summarize(
	string scenario,
	string description,
	long framesPerSample,
	double allocatedBytesPerFrame,
	double[] nsPerFrame,
	double[]? runMedianNs)
{
	var sorted = nsPerFrame.Order().ToArray();
	var median = sorted[sorted.Length / 2];
	var mean = sorted.Average();
	var variance = sorted.Sum(value => (value - mean) * (value - mean)) / Math.Max(1, sorted.Length - 1);
	return new()
	{
		Scenario = scenario,
		Description = description,
		Samples = sorted.Length,
		FramesPerSample = framesPerSample,
		MedianNs = median,
		MinNs = sorted[0],
		MaxNs = sorted[^1],
		MeanNs = mean,
		StdDevNs = Math.Sqrt(variance),
		AllocatedBytesPerFrame = allocatedBytesPerFrame,
		NsPerFrameSamples = sorted,
		RunMedianNs = runMedianNs ?? [median],
	};
}

static int Merge(string outputPath, string[] inputPaths)
{
	var reports = inputPaths
		.Select(path => JsonSerializer.Deserialize(File.ReadAllText(path), BenchmarkJsonContext.Default.BenchmarkReport)!)
		.ToArray();
	var first = reports[0];
	if (reports.Any(report => report.Mode != first.Mode))
		throw new InvalidOperationException("merge: inputs mix jit and aot results");

	var merged = new BenchmarkReport
	{
		Label = first.Label,
		Mode = first.Mode,
		Framework = first.Framework,
		Os = first.Os,
		Architecture = first.Architecture,
		ProcessorCount = first.ProcessorCount,
		TimestampUtc = first.TimestampUtc,
		Results = [],
	};
	foreach (var result in first.Results)
	{
		var runs = reports
			.Select(report => report.Results.Single(r => r.Scenario == result.Scenario))
			.ToArray();
		merged.Results.Add(Summarize(
			result.Scenario,
			result.Description,
			result.FramesPerSample,
			runs.Average(run => run.AllocatedBytesPerFrame),
			runs.SelectMany(run => run.NsPerFrameSamples).ToArray(),
			runs.SelectMany(run => run.RunMedianNs).ToArray()));
	}

	File.WriteAllText(outputPath, JsonSerializer.Serialize(merged, BenchmarkJsonContext.Default.BenchmarkReport));
	Console.WriteLine($"{merged.Label} [{merged.Mode}] merged {reports.Length} runs -> {outputPath}");
	Console.WriteLine($"{"scenario",-16} {"median ns",10} {"min ns",10} {"run medians (ns)"}");
	foreach (var result in merged.Results)
	{
		Console.WriteLine(
			$"{result.Scenario,-16} {result.MedianNs,10:F1} {result.MinNs,10:F1} {string.Join(" ", result.RunMedianNs.Select(m => m.ToString("F0")))}");
	}

	return 0;
}

static int Compare(string baselinePath, string candidatePath)
{
	var baseline = JsonSerializer.Deserialize(File.ReadAllText(baselinePath), BenchmarkJsonContext.Default.BenchmarkReport)!;
	var candidate = JsonSerializer.Deserialize(File.ReadAllText(candidatePath), BenchmarkJsonContext.Default.BenchmarkReport)!;
	Console.WriteLine($"baseline  {baseline.Label} [{baseline.Mode}] {baseline.TimestampUtc:u}");
	Console.WriteLine($"candidate {candidate.Label} [{candidate.Mode}] {candidate.TimestampUtc:u}");
	Console.WriteLine($"{"scenario",-16} {"base med",10} {"cand med",10} {"delta",8} {"base min",10} {"cand min",10} {"delta",8}  {"noise",7} runs");
	foreach (var b in baseline.Results)
	{
		var c = candidate.Results.FirstOrDefault(r => r.Scenario == b.Scenario);
		if (c is null) continue;
		var medianDelta = (c.MedianNs / b.MedianNs - 1) * 100;
		var minDelta = (c.MinNs / b.MinNs - 1) * 100;
		// Noise band: how far the per-process medians spread (half the range, relative to the
		// median), the larger of the two sides. A delta inside it is not a measured difference.
		var noise = Math.Max(Spread(b), Spread(c)) * 100;
		Console.WriteLine(
			$"{b.Scenario,-16} {b.MedianNs,10:F1} {c.MedianNs,10:F1} {medianDelta,7:+0.0;-0.0}% {b.MinNs,10:F1} {c.MinNs,10:F1} {minDelta,7:+0.0;-0.0}%  +-{noise,4:F1}% {b.RunMedianNs.Length}/{c.RunMedianNs.Length}");
	}

	return 0;

	static double Spread(ScenarioResult result) =>
		result.RunMedianNs.Length < 2
			? result.StdDevNs / result.MeanNs
			: (result.RunMedianNs.Max() - result.RunMedianNs.Min()) / 2 / result.MedianNs;
}

internal sealed class BenchmarkReport
{
	public required string Label { get; init; }
	public required string Mode { get; init; }
	public required string Framework { get; init; }
	public required string Os { get; init; }
	public required string Architecture { get; init; }
	public required int ProcessorCount { get; init; }
	public required DateTime TimestampUtc { get; init; }
	public required List<ScenarioResult> Results { get; init; }
}

internal sealed class ScenarioResult
{
	public required string Scenario { get; init; }
	public required string Description { get; init; }
	public required int Samples { get; init; }
	public required long FramesPerSample { get; init; }
	public required double MedianNs { get; init; }
	public required double MinNs { get; init; }
	public required double MaxNs { get; init; }
	public required double MeanNs { get; init; }
	public required double StdDevNs { get; init; }
	public required double AllocatedBytesPerFrame { get; init; }
	public required double[] NsPerFrameSamples { get; init; }
	public required double[] RunMedianNs { get; init; }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(BenchmarkReport))]
internal sealed partial class BenchmarkJsonContext : JsonSerializerContext;

internal static class NativeMethods
{
	[DllImport("kernel32")]
	public static extern nint GetCurrentThread();

	[DllImport("kernel32")]
	public static extern nint SetThreadAffinityMask(nint thread, nint affinityMask);
}
