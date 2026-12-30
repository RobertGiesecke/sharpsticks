using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// A modifier that is kept running in the library's simulator while somebody moves its input and its levers, so that it
/// holds what it holds in a running profile, such as a stateful blend the value from the moment its lever moved.
/// <see cref="StageMath"/> is for one that holds nothing.
/// </summary>
public sealed class ModifierSimulation
{
	// Long enough for a smoothed lever to arrive.
	private static readonly TimeSpan Settle = TimeSpan.FromSeconds(60);
	private static readonly TimeSpan SettlingFor = TimeSpan.FromMilliseconds(500);

	// Far less than what the page shows of a value.
	private const double Visible = 0.0001;

	private readonly RouteSimulation _Route;
	private readonly AxisSimulator _Simulator;
	private readonly TimeProvider _Clock;
	private double _Input;
	private long? _SteppedAt;
	private long _ChangedAt;

	private ModifierSimulation(RouteSimulation route, AxisSimulator simulator, TimeProvider clock) => (_Route, _Simulator, _Clock) = (route, simulator, clock);

	/// <summary>Null if there is a part inside that the page can't run, such as a custom modifier.</summary>
	public static ModifierSimulation? For(ProfileDocument document, ModifierDto modifier, CustomKinds? kinds, TimeProvider clock) =>
		RouteSimulation.WithStandIns(document, modifier, kinds) is { } route && route.Open() is var simulator && !simulator.SetAxis(SimulatedUnknown.Instance, 0.0)
			? new(route, simulator, clock)
			: null;

	/// <summary>What comes out now, not limited to -1 and 1.</summary>
	public double Output { get; private set; }

	/// <summary>It still changed a moment ago, or was moved, and goes on by itself: it has to be shown again soon, after a <see cref="Tick"/>.</summary>
	public bool IsSettling => _SteppedAt is not null && _Simulator.IsContinuous && _Clock.GetElapsedTime(_ChangedAt) < SettlingFor;

	/// <summary>Moves everything to another place, after the time that has passed where it was.</summary>
	/// <param name="input">What goes into the modifier.</param>
	/// <param name="inputs">The controls that it reads.</param>
	/// <returns>What comes out, as <see cref="Output"/>.</returns>
	public double Move(double input, StageInputs inputs)
	{
		// It would hold that for good.
		if (double.IsNaN(input))
		{
			return double.NaN;
		}

		if (_SteppedAt is not null)
		{
			Tick();
		}

		_Route.Move(_Simulator, inputs.Raw);
		inputs.Hold(_Simulator);
		if (_SteppedAt is null)
		{
			// Begins as a profile that has run with the levers there for long: nothing is held.
			_Simulator.Step(0.0, Settle);
			_SteppedAt = _Clock.GetTimestamp();
		}

		_Input = input;
		_Simulator.Step(input, TimeSpan.Zero);
		Output = _Simulator.Stages(input).Modified;
		_ChangedAt = _SteppedAt.Value;
		return Output;
	}

	/// <summary>Lets time pass where everything is.</summary>
	public void Tick()
	{
		if (_SteppedAt is not { } before)
		{
			return;
		}

		var now = _Clock.GetTimestamp();
		var elapsed = _Clock.GetElapsedTime(before, now);
		_Simulator.Step(_Input, elapsed < Settle ? elapsed : Settle);
		_SteppedAt = now;
		var output = _Simulator.Stages(_Input).Modified;
		if (Math.Abs(output - Output) > Visible)
		{
			_ChangedAt = now;
			Output = output;
		}
	}
}