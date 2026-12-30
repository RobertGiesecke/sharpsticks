using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// A blended curve that is kept running in the library's simulator, so that the graph shows what the curve
/// is right now: a stateful blend holds an offset from the moment its lever moved, and lets go of it over
/// its way or over time. One lever from 0 to 1 stands for whatever moves the blend.
/// </summary>
public sealed class BlendSimulation
{
	// Long enough for a smoothed lever to arrive.
	private static readonly TimeSpan Settle = TimeSpan.FromSeconds(60);
	private static readonly TimeSpan Longest = TimeSpan.FromSeconds(60);
	private static readonly TimeSpan SettlingFor = TimeSpan.FromMilliseconds(500);

	// Far less than a pixel of the graph.
	private const double Visible = 0.0005;

	private readonly AxisSimulator _Simulator;
	private readonly TimeProvider _Clock;

	// The two curves mixed by a share, with nothing held and nothing between the lever and the share.
	private readonly AxisSimulator? _Mix;
	private readonly double[] _Mixed = new double[Curves.Points];
	private (double Share, double Offset, string Path)? _Through;
	private readonly double[] _Positions = new double[Curves.Points];
	private readonly double[] _Outputs = new double[Curves.Points];
	private readonly double[] _Swept = new double[Curves.Points];
	private (double Input, double Lever)? _At;
	private long _SteppedAt;
	private long? _ChangedAt;
	private string? _Path;

	private BlendSimulation(AxisSimulator simulator, AxisSimulator? mix, TimeProvider clock)
	{
		_Simulator = simulator;
		_Clock = clock;
		_Mix = mix;
		for (var index = 0; index < _Positions.Length; index++)
		{
			_Positions[index] = -1.0 + 2.0 * index / (_Positions.Length - 1);
		}
	}

	/// <summary>Null if the page can't run the blend, for example with a custom modifier inside.</summary>
	public static BlendSimulation? For(ProfileDocument document, BlendedCurveDto blend, CustomKinds? kinds, TimeProvider? clock = null)
	{
		var profile = new LoadedProfile { Document = document, Devices = document.Devices ?? System.Collections.Immutable.ImmutableSortedDictionary<string, DeviceDto>.Empty };
		var mix = blend with { Stateful = null, OffsetDecayMs = null, LeverSmoothingMs = null, FactorCurve = null, FactorLow = null, FactorHigh = null };
		return ProfileCompiler.Simulate(profile, blend, kinds, hasOneLever: true) is { } made
			? new(made.Open(), ProfileCompiler.Simulate(profile, mix, kinds, hasOneLever: true)?.Open(), clock ?? TimeProvider.System)
			: null;
	}

	/// <summary>Counts up whenever the curve looks different.</summary>
	public int Version { get; private set; }

	/// <summary>What the blend gives at the place of the last <see cref="Move"/>, not limited to -1 and 1.</summary>
	public double Output { get; private set; }

	/// <summary>The share of the precision curve as the blend applies it now.</summary>
	public double? Share => _Simulator.Blend();

	/// <summary>The curve still changed a moment ago without anything moving: it is fading and has to be drawn again soon.</summary>
	public bool IsSettling => _Simulator.IsContinuous && _ChangedAt is { } at && _Clock.GetElapsedTime(at) < SettlingFor;

	/// <summary>One frame at this place, after the time that has passed since the last one.</summary>
	/// <param name="input">What goes into the curves.</param>
	/// <param name="lever">0 at rest to 1 fully pulled.</param>
	/// <returns>What comes out, as <see cref="Output"/>.</returns>
	public double Move(double input, double lever)
	{
		_Simulator.SetAxis(SimulatedLever.Instance, lever);
		var now = _Clock.GetTimestamp();
		if (_At is null)
		{
			// Begins as a profile that has run with the lever there for long: nothing is held.
			_Simulator.Step(0.0, Settle);
			_Simulator.Step(input, TimeSpan.Zero);
		}
		else
		{
			var elapsed = _Clock.GetElapsedTime(_SteppedAt, now);
			_Simulator.Step(input, elapsed < Longest ? elapsed : Longest);
			if (_At.Value.Lever != lever)
			{
				// A smoothed lever only begins to move, so nothing may look different yet.
				_ChangedAt = now;
			}
		}

		(_At, _SteppedAt) = ((input, lever), now);
		Output = _Simulator.Stages(input).Modified;
		_Simulator.Sweep(_Positions, _Swept);
		if (_Path is null || IsOther())
		{
			_Swept.CopyTo(_Outputs.AsSpan());
			_Path = Curves.GraphPath(_Outputs);
			_ChangedAt = now;
			Version++;
		}

		return Output;
	}

	private bool IsOther()
	{
		for (var index = 0; index < _Swept.Length; index++)
		{
			if (Math.Abs(_Swept[index] - _Outputs[index]) > Visible)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>Lets time pass where it is.</summary>
	public void Tick()
	{
		if (_At is var (input, lever))
		{
			Move(input, lever);
		}
	}

	/// <summary>
	/// The curve of a blend that runs elsewhere, from what it reports: the mix at its share, moved by what it
	/// holds, which is how far its output is from the mix. So the graph shows the game's curve and not a guess.
	/// </summary>
	/// <param name="share">The share of the precision curve that applies.</param>
	/// <param name="input">What goes into the curves.</param>
	/// <param name="output">What came out.</param>
	/// <returns>Null if the page can't mix the curves.</returns>
	public string? PathThrough(double share, double input, double output)
	{
		if (_Mix is null)
		{
			return null;
		}

		// In steps that can be seen, because the whole curve is worked out for each.
		share = Math.Round(Math.Clamp(share, 0.0, 1.0), 2);
		_Mix.SetAxis(SimulatedLever.Instance, share);
		_Mix.Step(input, TimeSpan.Zero);
		var offset = Math.Round(output - _Mix.Stages(input).Modified, 3);
		if (_Through is var (lastShare, lastOffset, last) && lastShare == share && lastOffset == offset)
		{
			return last;
		}

		_Mix.Sweep(_Positions, _Mixed);
		for (var index = 0; index < _Mixed.Length; index++)
		{
			_Mixed[index] += offset;
		}

		var path = Curves.GraphPath(_Mixed);
		_Through = (share, offset, path);
		return path;
	}

	/// <summary>The curve from input -1 to 1 as it is after the last <see cref="Move"/>, for the graph.</summary>
	public string Path() => _Path ??= Curves.GraphPath(_Outputs);

}
