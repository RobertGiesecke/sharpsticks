namespace SharpSticks.ProfileEditor;

/// <summary>
/// A route that the live mode replaces or blocks. It sends nothing then, but its input still moves, so the
/// page works out what the route would make of that position.
/// </summary>
/// <param name="stages">The stages of the route for a position of its input, -1 to 1.</param>
public sealed class LiveIdle(Func<double, AxisStages> stages)
{
	// Several parts ask for the same values with each message.
	private (double Raw, AxisStages Stages)? _Last;

	public AxisStages Stages(double raw)
	{
		if (_Last is { } last && last.Raw == raw)
		{
			return last.Stages;
		}

		var found = stages(raw);
		_Last = (raw, found);
		return found;
	}

	/// <summary>The stages for a sample of a route that is off. Null for any other sample.</summary>
	public static AxisStages? Of(LiveIdle? idle, LiveSample? sample) => idle is not null && sample is { IsIdle: true, Raw: { } raw } ? idle.Stages(raw) : null;
}