namespace SharpSticks.Profiles;

/// <summary>Starts what runs beside a profile, before its devices are opened.</summary>
internal static class ProfileCompanions
{
	/// <summary>Builds a state of a profile while the companions run that it wants. If that fails, everything is as it was before.</summary>
	/// <param name="profile">The profile and its devices.</param>
	/// <param name="compiled">What it was made to.</param>
	/// <param name="deviceIds">The device id of each alias.</param>
	/// <param name="connected">Lists the connected devices. Only asked if there is a companion.</param>
	/// <param name="kept">The ones that outlive this state, or null if it has its own.</param>
	/// <param name="build">Opens the devices.</param>
	/// <exception cref="RunObstacleException">One that the profile needs can't work.</exception>
	public static T Build<T>(LoadedProfile profile, CompiledProfile compiled, IReadOnlyDictionary<string, int> deviceIds, Func<ImmutableArray<AvailableInputDevice>> connected,
		RunningCompanions? kept, Func<RunningCompanions?, T> build)
	{
		if (compiled.Companions.IsEmpty && kept is null)
		{
			return build(null);
		}

		var running = kept ?? new();
		var before = running.Now;
		try
		{
			running.Follow(compiled.Companions, Request(profile, compiled, deviceIds, compiled.Companions.IsEmpty ? [] : connected()));
			if (running.FindNeededProblem() is { } needed)
			{
				throw new RunObstacleException(Obstacle(needed.Text, needed.Name));
			}

			return build(running);
		}
		catch
		{
			if (kept is null)
			{
				running.Dispose();
			}
			else
			{
				// The state that runs goes on with what it had.
				kept.Follow(before.Wanted, before.Request);
			}

			throw;
		}
	}

	internal static RunObstacle Obstacle(string text, string name) => new() { Sentence = text, Explanation = $"This profile runs only with “{name}”. You can switch that off in the profile." };

	private static CompanionRequest Request(LoadedProfile profile, CompiledProfile compiled, IReadOnlyDictionary<string, int> deviceIds, ImmutableArray<AvailableInputDevice> connected)
	{
		var aliases = compiled.UsedDevices.ToDictionary(alias => deviceIds[alias]);
		var identities = DeviceMatching.Declare(profile.Devices, deviceIds, DeviceMatching.CurrentPlatform)
			.ToDictionary(static device => device.DeviceId, static device => device.Identity);
		return new()
		{
			ProfileName = profile.Name,
			Devices = SetupInputs.FactsOf(aliases.Keys.Order(), connected, id => identities.TryGetValue(id, out var identity) ? identity : null,
				id => profile.Devices[aliases[id]].Name is { Length: > 0 } name ? name : null),
		};
	}
}
