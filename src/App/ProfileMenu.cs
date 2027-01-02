namespace SharpSticks.App;

/// <summary>What the menus of the tray and the terminal say about the profiles, as it was when the menu was opened.</summary>
internal sealed record ProfileMenu
{
	/// <param name="Profile">The profile.</param>
	/// <param name="Text">Its name, and what it does if the mark doesn't say that already.</param>
	/// <param name="IsMarked">It runs now. At most one does.</param>
	internal readonly record struct Line(ProfileEntry Profile, string Text, bool IsMarked);

	public required ImmutableArray<Line> Lines { get; init; }

	/// <summary>
	/// The profile that "Stop" means: the one that runs. If none does, the one that tries again by itself, and then the one that ran
	/// last. Null if there is none.
	/// </summary>
	public ProfileEntry? Stops { get; init; }

	/// <summary>More than one profile runs, is paused or tries again by itself. "Stop" then says which one it means.</summary>
	public bool HasStopAll { get; init; }

	/// <param name="profiles">All of them.</param>
	/// <param name="runs">Knows which ones run or are paused.</param>
	/// <param name="automation">Knows why. Null if profiles only start by hand.</param>
	/// <param name="ran">The profile that ran until the menu took the focus, see <see cref="MenuArea"/>.</param>
	public static ProfileMenu Of(ImmutableArray<ProfileEntry> profiles, IProfileRuns runs, ProfileAutomation? automation, ProfileEntry? ran = null)
	{
		var paused = runs.Paused;
		var current = runs.Running;
		ProfileEntry? running = null;
		if (ran is not null && (IsSame(ran, current) || paused.Any(profile => IsSame(ran, profile)))
			&& StatusOf(ran, automation) is null or { State: ProfileRunState.Running } or { State: ProfileRunState.Paused, Behind: null })
		{
			// It goes on when the game is in front again. Until then another one may run, but the user has never seen that.
			running = ran;
		}
		else if (current is not null && !runs.Steering.IsPaused && StatusOf(current, automation) is null or { State: ProfileRunState.Running })
		{
			running = current;
		}

		// It may have no process, and would still start by itself.
		var tries = automation?.TriedInVain is { } last ? profiles.FirstOrDefault(profile => StringComparer.OrdinalIgnoreCase.Equals(profile.Id, last.Id)) : null;
		var hasProcess = tries is not null && (IsSame(tries, current) || paused.Any(profile => IsSame(tries, profile)));
		return new()
		{
			Lines = [..profiles.Select(profile => new Line(profile, Text(profile, profiles, automation, running, runs.IsPausedByButton && IsSame(profile, current)), IsSame(profile, running)))],
			Stops = running ?? tries ?? current ?? paused.FirstOrDefault(),
			HasStopAll = paused.Length + (current is null ? 0 : 1) + (tries is null || hasProcess ? 0 : 1) > 1,
		};
	}

	private static bool IsSame(ProfileEntry profile, ProfileEntry? other) => string.Equals(profile.Path, other?.Path, StringComparison.OrdinalIgnoreCase);
	private static ProfileRunStatus? StatusOf(ProfileEntry profile, ProfileAutomation? automation) => profile.Id is { } id ? automation?.StatusOf(id) : null;

	private static string Text(ProfileEntry profile, ImmutableArray<ProfileEntry> profiles, ProfileAutomation? automation, ProfileEntry? running, bool isPausedByButton)
	{
		if (profile.Obstacle is { } obstacle)
		{
			return $"{profile.Name} ({obstacle})";
		}

		if (IsSame(profile, running))
		{
			return isPausedByButton ? $"{profile.Name} (paused)" : profile.Name;
		}

		// The way to the menu takes the focus from its program. That it isn't in focus is not what the user wants to know then.
		var status = automation?.TriedInVain is { } last && StringComparer.OrdinalIgnoreCase.Equals(last.Id, profile.Id) ? last.Status : StatusOf(profile, automation);
		return status switch
		{
			{ State: ProfileRunState.Running } when running is not null => $"{profile.Name} (paused, “{running.Name}” runs instead)",
			{ State: ProfileRunState.Paused, Behind: { } behind } when NameOf(behind) is { } other =>
				$"{profile.Name} (paused, “{other}” {(status.IsBehindManual || !automation!.IsAutomatic ? "was started by hand" : "runs instead")})",
			{ State: ProfileRunState.Paused, Program: { } program } => $"{profile.Name} (paused, {Shown(program)} is not in focus)",
			{ State: ProfileRunState.Paused } => $"{profile.Name} (paused)",
			{ State: ProfileRunState.Waiting, Program: { } program } => $"{profile.Name} (waiting for {Shown(program)})",
			// Its program is still being built.
			{ State: ProfileRunState.Queued, Behind: null } when !automation!.Asking.Contains(profile.Id!, StringComparer.OrdinalIgnoreCase) => $"{profile.Name} (not running yet)",
			{ State: ProfileRunState.Queued } => $"{profile.Name} (not running, another profile goes first)",
			{ State: ProfileRunState.Blocked, TakenOutputs: { } outputs } => $"{profile.Name} (can’t run, another program uses {outputs})",
			{ State: ProfileRunState.Blocked, NeedsSetup: true, Reason: { } reason } => $"{profile.Name} (can’t run, {reason.TrimEnd('.')})",
			{ State: ProfileRunState.Blocked, WayOut: not null } => $"{profile.Name} (can’t run, {status.ShortReason ?? status.Reason})",
			// Any other reason is too long for a menu.
			{ State: ProfileRunState.Blocked } => $"{profile.Name} (can’t run)",
			_ => profile.Name,
		};

		static string Shown(string program) => ProgramNames.Shown(program, OperatingSystem.IsLinux());
		string? NameOf(string otherId) => profiles.FirstOrDefault(other => StringComparer.OrdinalIgnoreCase.Equals(other.Id, otherId))?.Name;
	}

	/// <summary>Stops the profile that the menu named, also if another one runs by now.</summary>
	public Task StopAsync(IProfileRuns runs, ProfileAutomation? automation) => automation?.StopByHandAsync(Stops?.Id) ?? runs.StopAsync();

	public static Task StopAllAsync(IProfileRuns runs, ProfileAutomation? automation) => automation?.StopAllByHandAsync() ?? runs.StopAsync();
}
