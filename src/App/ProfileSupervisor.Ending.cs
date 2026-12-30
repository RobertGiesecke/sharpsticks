using System.Collections.Immutable;
// Also a global using of the app, but the test project compiles this file too.
using SharpSticks.Profiles;

namespace SharpSticks.App;

// Processes that don't end as they should. One that was killed may leave a button down on an output device, and one that hangs in a
// driver stays, whatever is done to it.
internal sealed partial class ProfileSupervisor
{
	/// <summary>
	/// Releases the buttons of output devices that nobody has, in a process of its own. It takes no longer than a few seconds and never
	/// fails. Null where a device is gone with the process that had it.
	/// </summary>
	internal Func<ImmutableHashSet<uint>, Task>? ReleaseButtons { get; init; }

	/// <summary>Processes that were killed and are still there. Under the lock for the paused ones, like the two below.</summary>
	private ImmutableArray<RunningProfile> _Stuck = [];

	/// <summary>The output devices of processes that ended without releasing their buttons.</summary>
	private ImmutableHashSet<uint> _Left = [];

	/// <summary>The output devices whose buttons are being released right now.</summary>
	private ImmutableArray<(ImmutableHashSet<uint> Ids, Task Done)> _Cleaning = [];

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
	/// The process stays. Nothing waits for it from now on, but what it has counts as taken until it is gone: its output devices,
	/// and the keyboard if it may hold a key.
	/// </summary>
	private void GiveUp(RunningProfile process)
	{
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
		if (!process.StopRequested)
		{
			// Nobody hears of its end, or much later.
			process.StopRequested = true;
			Failed?.Invoke(process.Entry, process.FailureText ?? "The profile ended unexpectedly.");
		}

		if (process.MayPress || !process.Held.IsEmpty)
		{
			Tell(process.Entry, WhyStuck(process));
		}
	}

	private static string WhyStuck(RunningProfile process)
	{
		var outputs = process.Held.IsEmpty ? null : $"use {OutputNames(process.Document, process.Held)}";
		var keys = process.MayPress ? "press keys" : null;
		return $"“{process.Entry.Name}” can’t be ended. Until it is gone, no other profile can {(outputs is not null && keys is not null ? $"{outputs} or {keys}" : outputs ?? keys)}.";
	}

	/// <summary>Whether a process that can't be ended has something that a profile needs.</summary>
	/// <returns>What the user is told, or null.</returns>
	private string? WhoBlocks(ProfileDocument document, PressableInputs inputs)
	{
		var needed = OutputIds(document);
		foreach (var process in Stuck)
		{
			if (process.Held.Intersect(needed) is { IsEmpty: false } held)
			{
				return $"“{process.Entry.Name}” can’t be ended and still has {OutputNames(process.Document, held)}.";
			}

			if (process.MayPress && !inputs.IsEmpty)
			{
				return $"“{process.Entry.Name}” can’t be ended and may still press keys.";
			}
		}

		return null;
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
	/// The end of everything that happens under the gate. Whoever has taken an output device by now has written all of it. On the others
	/// the buttons of a killed profile are released, once. Nobody waits for that here.
	/// </summary>
	private void LeaveGate()
	{
		lock (_KeptGate)
		{
			_Cleaning = _Cleaning.RemoveAll(static cleaning => cleaning.Done.IsCompleted);
			IEnumerable<RunningProfile?> all = [_Current, .._Kept.Select(static kept => kept.Process), .._Stuck];
			var ids = _Left.Except(all.OfType<RunningProfile>().Where(static process => !process.IsGone).SelectMany(static process => process.Held));
			_Left = [];
			if (!ids.IsEmpty && ReleaseButtons is { } release)
			{
				_Cleaning = _Cleaning.Add((ids, Task.Run(() => release(ids))));
			}
		}

		_Gate.Release();
	}

	/// <summary>Completes when nobody releases buttons on any of these output devices anymore.</summary>
	/// <param name="ids">Null: on any at all.</param>
	private Task CleaningOf(ImmutableHashSet<uint>? ids)
	{
		lock (_KeptGate)
		{
			return Task.WhenAll(_Cleaning.Where(cleaning => ids is null || cleaning.Ids.Overlaps(ids)).Select(static cleaning => cleaning.Done));
		}
	}
}
