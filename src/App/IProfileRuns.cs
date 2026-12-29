namespace SharpSticks.App;

/// <summary>
/// What <see cref="ProfileAutomation"/> needs of whoever runs the profiles: one at a time, which can be paused without
/// losing its process. Tests and the simulated run have one without processes.
/// </summary>
internal interface IProfileRuns
{
	/// <summary>The profile that runs, is paused, or is about to start.</summary>
	ProfileEntry? Running { get; }

	/// <summary>How the running profile was told to run last.</summary>
	RunSteering Steering { get; }

	/// <summary><see cref="Running"/> has changed. Raised on any thread.</summary>
	event Action? Changed;

	/// <summary>A profile didn't start or ended by itself. Raised on any thread.</summary>
	event Action<ProfileEntry, string>? Failed;

	/// <summary>Stops the running profile and starts another one.</summary>
	Task SwitchToAsync(ProfileEntry entry, RunSteering steering);

	Task StopAsync();

	/// <summary>Pauses the running profile or lets it go on, and holds its keys back or not.</summary>
	void Steer(RunSteering steering);
}
