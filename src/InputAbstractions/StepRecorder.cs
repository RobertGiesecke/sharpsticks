namespace SharpSticks.InputAbstractions;

/// <summary>What one of several modifiers that apply one after the other did in a frame.</summary>
/// <param name="Input">What it got: what the one before it gave.</param>
/// <param name="Output">What it gave.</param>
/// <param name="Blend">The share of the precision curve in it, or the center of a trim. Null if it is neither.</param>
public readonly record struct StepSample(double Input, double Output, double? Blend);

/// <summary>A modifier that is several ones after the other, or has such in it as what works its value out.</summary>
internal interface ISteppedRuntimeModifier
{
	/// <summary>Made when it is asked for, so nobody has one who isn't watched. Null if there is only one step or none.</summary>
	StepRecorder? Steps { get; }
}

/// <summary>
/// Keeps what each step gives, while somebody watches that. The steps are those that run, so without lists inside of the
/// list. Working the values out once more would see steps that have already moved on.
/// </summary>
internal sealed class StepRecorder(IRuntimeAxisModifier[] steps)
{
	private readonly double[] _Outputs = new double[steps.Length];
	private double _Input;

	/// <summary>Only the frame loop sets it, around a step of a route that is watched.</summary>
	public bool IsOn { get; set; }

	public int Count => steps.Length;

	public double Apply(double input, InputFrame frame, ApplyMode applyMode)
	{
		_Input = input;
		var value = input;
		for (var index = 0; index < steps.Length; index++)
		{
			_Outputs[index] = value = steps[index].Apply(value, frame, applyMode);
		}

		return value;
	}

	/// <summary>What the frame did that was recorded last.</summary>
	public void CopyTo(Span<StepSample> samples)
	{
		for (var index = 0; index < steps.Length; index++)
		{
			samples[index] = new(index == 0 ? _Input : _Outputs[index - 1], _Outputs[index], ModifierReport.Of(steps[index]));
		}
	}
}