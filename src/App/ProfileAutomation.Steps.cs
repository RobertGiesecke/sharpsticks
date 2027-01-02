namespace SharpSticks.App;

// What a step of a profile does to the profiles themselves.
internal sealed partial class ProfileAutomation
{
	/// <summary>
	/// A step wants its profile to end. It counts like the same by hand: the profile stays stopped although its program runs, and the one that
	/// it starts runs until somebody stops it.
	/// </summary>
	/// <param name="profileId">The one with the step.</param>
	/// <param name="other">The one to run in its place. Null: none.</param>
	public Task EndByStepAsync(string profileId, string? other)
	{
		// Late: the user has picked another one in the meantime.
		if (!StringComparer.OrdinalIgnoreCase.Equals(runs.Running?.Id, profileId))
		{
			return Task.CompletedTask;
		}

		if (other is null)
		{
			return StopByHandAsync(profileId);
		}

		if (read().Any(entry => StringComparer.OrdinalIgnoreCase.Equals(entry.Id, other)))
		{
			return RunByHandAsync(other);
		}

		Say?.Invoke($"“{runs.Running?.Name}” wants to start a profile that isn’t on this PC any more. It goes on.");
		return Task.CompletedTask;
	}
}
