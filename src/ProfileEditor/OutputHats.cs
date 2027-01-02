using System.Collections.Immutable;
using SharpSticks.InputAbstractions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What a virtual stick of this PC lacks, and where to add it. Only vJoy can lack something: on Linux, a virtual stick gets what the profile needs.</summary>
public static class OutputHats
{
	/// <summary>How to give a vJoy device enough hats. Null if it has them, or if nobody knows. The running profile says the same when it starts.</summary>
	/// <param name="slot">The device as this PC has it. Null if nobody knows.</param>
	/// <param name="wanted">How many are needed.</param>
	public static string? HowToAdd(OutputSlot? slot, int wanted) => HowToAdd(slot, [], 0, wanted);

	/// <summary>The same for everything that a profile can use of it.</summary>
	/// <param name="axes">The axes that are needed.</param>
	/// <param name="buttons">How many buttons are needed.</param>
	/// <param name="hats">How many hats are needed.</param>
	public static string? HowToAdd(OutputSlot? slot, IEnumerable<Axis> axes, int buttons, int hats)
	{
		if (slot is null)
		{
			return null;
		}

		var steps = new List<string>();
		if (slot.Axes is { } has && axes.Except(has).Order().Select(RouteText.AxisName).ToList() is { Count: > 0 } missing)
		{
			steps.Add($"tick {string.Join(", ", missing)}");
		}

		if (buttons > slot.ButtonCount)
		{
			steps.Add($"set “Number of Buttons” to {buttons} or more");
		}

		var lacksHats = hats > slot.HatCount;
		if (lacksHats)
		{
			steps.Add($"set “POV Hat Switch” to “Continuous” and “POVs” to {hats} or more");
		}

		return steps.Count == 0 ? null
			: $"{(lacksHats && slot is { HatCount: 0, FourWayHatCount: > 0 } ? "Its hats only have four directions, and a profile needs all eight. " : null)}Start “Configure vJoy”, choose device {slot.DeviceId}, {string.Join(", ", steps)}, and click “Apply”.";
	}

	/// <summary>The highest hat among these outputs. 0 for none.</summary>
	public static int Highest(IEnumerable<ControlLine> lines) => lines.Select(static line => line.Control).OfType<OutputHatTargetDto>().Select(static hat => hat.Hat).DefaultIfEmpty().Max();
}
