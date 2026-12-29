namespace SharpSticks.InputAbstractions;

/// <summary>
/// Where an output axis stays while the profile is paused. Without one, it goes to what its route gives for a
/// neutral input, which lets a throttle drop if the game reads joysticks in the background.
/// </summary>
public readonly record struct PausedAxisOutput
{
	public required OutputAxisBinding Output { get; init; }

	/// <summary><see cref="BlockedAxisOutput.Keep"/> leaves it where it is.</summary>
	public required BlockedAxisOutput Position { get; init; }
}
