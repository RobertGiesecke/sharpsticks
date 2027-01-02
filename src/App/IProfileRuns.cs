using SharpSticks.InputSynthesis;

namespace SharpSticks.App;

/// <summary>
/// What <see cref="ProfileAutomation"/> needs of whoever runs the profiles: one at a time, while others are paused and keep
/// their processes. Tests and the simulated run have one without processes.
/// </summary>
internal interface IProfileRuns
{
	/// <summary>The profile that runs, is paused, or is about to start.</summary>
	ProfileEntry? Running { get; }

	/// <summary>The profiles that are paused for another one, the one that ran last first. <see cref="Running"/> isn't one of them, also if it is paused.</summary>
	ImmutableArray<ProfileEntry> Paused { get; }

	/// <summary>How the running profile was told to run last.</summary>
	RunSteering Steering { get; }

	/// <summary>The button of its own that pauses the running profile is on, whatever <see cref="Steering"/> says.</summary>
	bool IsPausedByButton => false;

	/// <summary><see cref="Running"/> has changed. Raised on any thread.</summary>
	event Action? Changed;

	/// <summary>A profile didn't start or ended by itself. Raised on any thread.</summary>
	event Action<ProfileEntry, string>? Failed;

	/// <summary>A new state of a profile can't run. If the profile runs or is paused, it goes on as it was. Raised on any thread.</summary>
	event Action<ProfileEntry, string>? ApplyFailed
	{
		add { }
		remove { }
	}

	/// <summary>A paused profile has lost its state: a text for the user. Raised on any thread.</summary>
	event Action<ProfileEntry, string>? StateLost;

	/// <summary>
	/// Whether the profile can start or go on at once. If not, its program is being built, and <see cref="Changed"/> or
	/// <see cref="Failed"/> says when that is over.
	/// </summary>
	bool IsReady(ProfileEntry entry) => true;

	/// <summary>False for a paused profile that needs another process to go on, and for one that has never run.</summary>
	bool HasProcess(ProfileEntry entry) => true;

	/// <summary>What there is to say about a paused profile. Nothing for any other one.</summary>
	PausedDetails DetailsOf(ProfileEntry entry) => default;

	/// <summary>
	/// The names of the output devices that another program has, for a sentence, if the profile couldn't run because of that when it was
	/// asked to last.
	/// </summary>
	string? TakenOutputsOf(ProfileEntry entry) => null;

	/// <summary>The parts of what <see cref="Failed"/> said of the profile last, if it has any.</summary>
	RunObstacle? ObstacleOf(ProfileEntry entry) => null;

	/// <summary>Stops the running profile and lets another one start, or go on if it is paused.</summary>
	/// <returns>See <see cref="PauseAndSwitchToAsync"/>.</returns>
	Task<string?> SwitchToAsync(ProfileEntry entry, RunSteering steering);

	/// <summary>Pauses the running profile and lets another one start, or go on if it is paused.</summary>
	/// <returns>Why the profile can't run, although nothing is wrong with it. A paused one stays paused, and this can be tried again.</returns>
	Task<string?> PauseAndSwitchToAsync(ProfileEntry entry, RunSteering steering);

	/// <summary>Stops the running profile. The paused ones stay.</summary>
	Task StopAsync();

	/// <summary>Stops one profile, running or paused.</summary>
	Task StopAsync(ProfileEntry entry);

	/// <summary>Pauses the running profile or lets it go on, and holds its keys back or not.</summary>
	void Steer(RunSteering steering);
}

/// <param name="LentTo">The id of the profile that has some of its output devices.</param>
/// <param name="LentOutputs">Their names, for a sentence.</param>
/// <param name="StartsOver">Its process had to be ended before it said where it was.</param>
/// <param name="Mode">The id of the mode it goes on in, if that is known.</param>
internal readonly record struct PausedDetails(string? LentTo, string? LentOutputs, bool StartsOver, string? Mode);
