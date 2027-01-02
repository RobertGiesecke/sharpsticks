using System.Collections.Immutable;
using SharpSticks.InputSynthesis;
using SharpSticks.LinuxNative;
// Also a global using of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

// Processes that don't end as they should. One that was killed may leave a button down on an output device, and one that hangs in a
// driver stays, whatever is done to it.
internal sealed partial class ProfileSupervisor
{
	/// <summary>
	/// Releases the buttons of output devices that nobody has, in a process of its own, and says how that went. It takes no longer than a
	/// few seconds and never throws. Null where a device is gone with the process that had it.
	/// </summary>
	internal Func<ImmutableHashSet<uint>, Task<ButtonsReleased>>? ReleaseButtons { get; init; }

	/// <summary>
	/// Lets go of the outputs of extensions that a profile may have left on, with the program that it ran in. It takes no longer than a
	/// few seconds and never throws. Null: nobody does.
	/// </summary>
	internal Func<HostProgram, ImmutableArray<ProfileDocument>, Task>? ReleaseExtensions { get; init; }

	/// <summary>Those that are at it right now. No profile starts before that: it would be let go of what it has just pressed.</summary>
	private ImmutableArray<Task> _ReleasingExtensions = [];

	/// <summary>If that has failed, it is tried once more after this time. Then only when something else happens.</summary>
	internal TimeSpan ReleaseAgainAfter { get; init; } = TimeSpan.FromSeconds(3);

	internal TimeProvider Clock { get; init; } = TimeProvider.System;

	/// <summary>Processes that were to be killed and are still there. Under the lock for the paused ones, like the three below.</summary>
	private ImmutableArray<RunningProfile> _Stuck = [];

	/// <summary>
	/// The output devices on which a button may be down that nobody presses. One stays here until its buttons were released, or until a
	/// profile runs that has it: that one has written all of it.
	/// </summary>
	private ImmutableHashSet<uint> _Left = [];

	/// <summary>The output devices whose buttons are being released right now.</summary>
	private ImmutableArray<(ImmutableHashSet<uint> Ids, Task Done)> _Cleaning = [];

	private bool _WillReleaseAgain;

	private ImmutableArray<RunningProfile> Stuck
	{
		get
		{
			lock (_KeptGate)
			{
				return _Stuck;
			}
		}
	}

	/// <summary>Ends a process, and waits for that only as long as it makes sense.</summary>
	/// <returns>False if it can't be ended.</returns>
	private async Task<bool> EndAsync(RunningProfile process, TimeSpan patience)
	{
		if (await process.EndAsync(patience, KillTimeout).ConfigureAwait(false))
		{
			return true;
		}

		GiveUp(process);
		return false;
	}

	/// <summary>
	/// The process stays, and nothing waits for it from now on. If the system took the order to end it, none of its code runs anymore: it
	/// presses nothing, and only the driver knows whether its output devices are free. If the system refused, everything that it has
	/// counts as taken until it is gone: its output devices, and the keyboard if it may hold a key.
	/// </summary>
	private void GiveUp(RunningProfile process)
	{
		if (HasGone(process))
		{
			return;
		}

		if (!process.StopRequested)
		{
			// Nobody hears of its end, or much later. While it still counts as the one that runs, as in WatchAsync.
			process.StopRequested = true;
			if (process.TellsFailure())
			{
				Fail(process.Entry, process.FailureText ?? "The profile ended unexpectedly.");
			}
		}

		lock (_KeptGate)
		{
			if (process.IsGone)
			{
				return;
			}

			_Stuck = _Stuck.Add(process);
			_Kept = _Kept.RemoveAll(kept => kept.Process == process);
		}

		Interlocked.CompareExchange(ref _Current, null, process);
		process.GiveUp();
		if (process.MayPress && synthesizer is not null)
		{
			process.Inputs.Release(synthesizer);
		}

		Changed?.Invoke();
		if (WhyStuck(process) is { } text)
		{
			StateLost?.Invoke(process.Entry, text);
			Reported?.Invoke(process.Document.Id, RunnerMessage.StuckEvent(text));
		}
	}

	/// <returns>Null if nobody notices anything of it.</returns>
	private static string? WhyStuck(RunningProfile process)
	{
		var outputs = process.Held.IsEmpty ? null : OutputNames(process.Document, process.Held);
		var start = $"“{process.Entry.Name}” hangs and can’t be ended.";
		if (process.WasKilled)
		{
			return outputs is null ? null : $"{start} {outputs} may stay in use until the PC is restarted.";
		}

		var use = outputs is null ? null : $"use {outputs}";
		var keys = process.MayPress ? "press keys" : null;
		return use is null && keys is null ? null
			: $"{start} Until it is gone, no other profile can {(use is not null && keys is not null ? $"{use} or {keys}" : use ?? keys)}. {OnlyWayOut}";
	}

	private const string StillHas = " can’t be ended and still has ";
	private const string StillPresses = " can’t be ended and may still press keys.";

	private const string OnlyWayOut = "Restarting the PC ends it.";

	/// <summary>For an editor: the parts of the reason in place of the whole text.</summary>
	internal static ProfileRunStatus InParts(ProfileRunStatus blocked, RunObstacle obstacle)
	{
		// A program with the user's own code knows neither this one nor its editor.
		var known = obstacle is { NeedsSetup: true, Command: null } ? UinputAccess.Explain(UinputAccess.NoPermission, Environment.ProcessPath) : obstacle;
		return blocked with { Reason = Typeset(known.Sentence), Explanation = known.Explanation is { } text ? Typeset(text) : null, Command = known.Command, NeedsSetup = known.NeedsSetup };

		// The page has the apostrophes of print, and a terminal may not.
		static string Typeset(string text) => text.Replace('\'', '’');
	}

	/// <summary>
	/// For the header of an editor, if the reason is one that <see cref="WhoBlocks"/> gives: without a full stop, with a shorter one,
	/// and with what helps. The notice says that too, but an editor that is opened later doesn't show it.
	/// </summary>
	internal static ProfileRunStatus ForHeader(ProfileRunStatus blocked) =>
		blocked.Reason is not { } reason ? blocked

		: reason.Contains(StillHas, StringComparison.Ordinal)
			? blocked with { Reason = reason.TrimEnd('.'), ShortReason = reason.Replace(StillHas, " still has ", StringComparison.Ordinal).TrimEnd('.'), WayOut = OnlyWayOut }
		: reason.EndsWith(StillPresses, StringComparison.Ordinal)
			? blocked with { Reason = reason.TrimEnd('.'), ShortReason = reason.Replace(StillPresses, " may still press keys", StringComparison.Ordinal), WayOut = OnlyWayOut }
		: blocked;

	/// <summary>Whether a process that can't be ended has something that a profile needs.</summary>
	/// <param name="document">The profile.</param>
	/// <param name="inputs">What it presses.</param>
	/// <param name="tried">The output devices that the driver was just asked for in vain, see <see cref="TryToReleaseAsync"/>.</param>
	/// <returns>What the user is told, or the output devices that the driver has to be asked for first. Neither if nothing is in the way.</returns>
	private Switched? WhoBlocks(ProfileDocument document, PressableInputs inputs, ImmutableHashSet<uint> tried)
	{
		var needed = OutputIds(document);
		ImmutableHashSet<uint> toTry = [];
		foreach (var process in Stuck)
		{
			// Without a way to ask the driver, the profile finds out itself.
			if (process.Held.Intersect(needed) is { IsEmpty: false } held && !(process.WasKilled && ReleaseButtons is null))
			{
				if (!process.WasKilled || held.IsSubsetOf(tried))
				{
					return new($"“{process.Entry.Name}”{StillHas}{OutputNames(process.Document, held)}.");
				}

				toTry = toTry.Union(held);
			}

			if (process is { MayPress: true, WasKilled: false } && !inputs.IsEmpty)
			{
				return new($"“{process.Entry.Name}”{StillPresses}");
			}
		}

		return toTry.IsEmpty ? null : new() { ToTry = toTry };
	}

	/// <summary>
	/// Asks the driver for output devices of a process that was killed and is still there. That can hang like the process does, so it
	/// happens in one that is only for that, and never under the gate.
	/// </summary>
	private async Task TryToReleaseAsync(ImmutableHashSet<uint> ids)
	{
		await CleaningOf(ids).ConfigureAwait(false);
		Task trying;
		lock (_KeptGate)
		{
			// Somebody else may have asked for them just now.
			ids = ids.Intersect(_Stuck.Where(static process => process.WasKilled).SelectMany(static process => process.Held));
			trying = ids.IsEmpty ? Task.CompletedTask : Clean(ids, triesAgain: false);
		}

		await trying.ConfigureAwait(false);
	}

	/// <summary>Tells the user that a profile has lost something: in the tray or the terminal, and in every editor.</summary>
	private void Tell(ProfileEntry entry, string text)
	{
		StateLost?.Invoke(entry, text);
		if (entry.Id is { } id)
		{
			Reported?.Invoke(id, RunnerMessage.EndedEvent(text));
		}
	}

	/// <summary>
	/// The end of everything that happens under the gate. The buttons that a killed profile may have left down are released now, on the
	/// output devices that none of our processes has. Nobody waits for that here.
	/// </summary>
	/// <param name="triesAgain">Whether it is tried once more a little later, if it fails.</param>
	private void LeaveGate(bool triesAgain = true)
	{
		lock (_KeptGate)
		{
			IEnumerable<RunningProfile?> all = [_Current, .._Kept.Select(static kept => kept.Process), .._Stuck];
			var ids = _Left.Except(all.OfType<RunningProfile>().Where(static process => !process.IsGone).SelectMany(static process => process.Held))
				.Except(_Cleaning.Where(static cleaning => !cleaning.Done.IsCompleted).SelectMany(static cleaning => cleaning.Ids));
			if (!ids.IsEmpty && ReleaseButtons is not null)
			{
				_ = Clean(ids, triesAgain);
			}
		}

		_Gate.Release();
	}

	/// <summary>Under the lock for the paused ones.</summary>
	private Task Clean(ImmutableHashSet<uint> ids, bool triesAgain)
	{
		var done = CleanAsync(ids, triesAgain);
		_Cleaning = _Cleaning.RemoveAll(static cleaning => cleaning.Done.IsCompleted).Add((ids, done));
		_ = CleanAgainAsync(done);
		return done;
	}

	/// <returns>Whether it is to be tried once more.</returns>
	private async Task<bool> CleanAsync(ImmutableHashSet<uint> ids, bool triesAgain)
	{
		var (released, taken) = await Task.Run(() => ReleaseButtons!(ids)).ConfigureAwait(false);
		lock (_KeptGate)
		{
			foreach (var process in _Stuck)
			{
				// The driver has taken them away from it.
				process.HasLost(released);
			}

			// What another program has is its own business. One of ours that can't be ended may still give it up.
			_Left = _Left.Except(released).Except(taken.Except(_Stuck.SelectMany(static process => process.Held)));
			if (!triesAgain || _WillReleaseAgain || _HasEnded || ids.Except(released).Except(taken).IsEmpty)
			{
				return false;
			}

			return _WillReleaseAgain = true;
		}
	}

	/// <param name="cleaning">The try before. As long as that isn't over, nobody else tries the same output devices.</param>
	private async Task CleanAgainAsync(Task<bool> cleaning)
	{
		if (!await cleaning.ConfigureAwait(false))
		{
			return;
		}

		await Task.Delay(ReleaseAgainAfter, Clock).ConfigureAwait(false);
		await _Gate.WaitAsync().ConfigureAwait(false);
		lock (_KeptGate)
		{
			_WillReleaseAgain = false;
		}

		if (_HasEnded)
		{
			_Gate.Release();
			return;
		}

		LeaveGate(triesAgain: false);
	}

	/// <summary>A process has these output devices and has written everything on them.</summary>
	private void HasWritten(ImmutableHashSet<uint> ids)
	{
		lock (_KeptGate)
		{
			_Left = _Left.Except(ids);
		}
	}

	/// <summary>Completes when nobody releases buttons on any of these output devices anymore, nor outputs of extensions.</summary>
	/// <param name="ids">Null: on any at all.</param>
	private Task CleaningOf(ImmutableHashSet<uint>? ids)
	{
		lock (_KeptGate)
		{
			return Task.WhenAll([.._Cleaning.Where(cleaning => ids is null || cleaning.Ids.Overlaps(ids)).Select(static cleaning => cleaning.Done), .._ReleasingExtensions]);
		}
	}
}

/// <summary>What came of <see cref="ProfileSupervisor.ReleaseButtons"/>. On a device that is in neither of them it has failed.</summary>
/// <param name="Released">No button is down anymore.</param>
/// <param name="Taken">Somebody has them, so nothing was touched. Or there is no such device.</param>
internal sealed record ButtonsReleased(ImmutableHashSet<uint> Released, ImmutableHashSet<uint> Taken);
