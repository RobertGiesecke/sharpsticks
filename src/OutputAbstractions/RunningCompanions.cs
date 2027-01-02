namespace SharpSticks.OutputAbstractions;

/// <summary>A companion that is to run beside a setup.</summary>
/// <param name="Companion">The one that is started if it doesn't run yet.</param>
public sealed record WantedCompanion(IProfileCompanion Companion)
{
	/// <summary>What the setup calls it: whose problems they are.</summary>
	public required string Key { get; init; }

	/// <summary>What a person calls it, for a text about it.</summary>
	public required string Name { get; init; }

	/// <summary>Its settings. The one that runs goes on if they are the same. Null: only the very same object goes on.</summary>
	public string? State { get; init; }

	internal bool IsSame(WantedCompanion other) =>
		Key == other.Key && (State is null ? ReferenceEquals(Companion, other.Companion) : State == other.State && Companion.GetType() == other.Companion.GetType());
}

/// <summary>The part of a setup that a <see cref="PartProblem"/> of a companion is about.</summary>
/// <param name="Key">See <see cref="WantedCompanion.Key"/>.</param>
public sealed record CompanionPart(string Key);

/// <summary>
/// The companions that run beside a setup, see <see cref="IProfileCompanion"/>. Start them before the input devices are opened, and dispose
/// this after they are closed.
/// </summary>
public sealed class RunningCompanions : IDisposable
{
	/// <summary>How long a setup waits for the answers of all of them.</summary>
	public static readonly TimeSpan UsualPatience = TimeSpan.FromSeconds(10);

	private sealed class Running(WantedCompanion wanted, Task<CompanionAnswer> answer)
	{
		public WantedCompanion Wanted => wanted;
		public Task<CompanionAnswer> Answer => answer;
		public CompanionPart Part { get; } = new(wanted.Key);

		/// <summary>Made once, because it is asked for again and again.</summary>
		private string? _IsLate;

		/// <summary>Null if nothing is wrong.</summary>
		public (string Text, bool IsFault)? Problem()
		{
			if (!answer.IsCompleted)
			{
				return (_IsLate ??= $"{wanted.Name} hasn’t answered yet.", true);
			}

			var (problem, running) = (answer.Result.Problem, answer.Result.Running);
			if (!string.IsNullOrWhiteSpace(problem))
			{
				return (problem, true);
			}

			if (running is not IReportsProblem reporter)
			{
				return null;
			}

			try
			{
				return string.IsNullOrWhiteSpace(reporter.Problem) ? null : (reporter.Problem, reporter.IsFault);
			}
			// It is somebody else's code, and what is wrong with it is just what the user wants to know.
			catch (Exception exception)
			{
				return (exception.Message, true);
			}
		}
	}

	/// <summary>Guards the three below. The frame loop never takes it.</summary>
	private readonly Lock _Gate = new();

	private ImmutableArray<Running> _Running = [];
	private CompanionRequest _Request = new();
	private bool _IsOver;

	/// <summary>What was asked for last, to go back to it.</summary>
	public (ImmutableArray<WantedCompanion> Wanted, CompanionRequest Request) Now
	{
		get
		{
			lock (_Gate)
			{
				return ([.._Running.Select(static running => running.Wanted)], _Request);
			}
		}
	}

	/// <summary>
	/// Starts those that don't run yet, and ends those that aren't wanted anymore or have other settings. With other devices, all of them start
	/// anew. Waits until each of them has answered. One that hasn't by then can still come later.
	/// </summary>
	/// <param name="wanted">All that are to run from now on.</param>
	/// <param name="request">What each of them is told.</param>
	/// <param name="patience">How long it waits. Null: <see cref="UsualPatience"/>.</param>
	public void Follow(ImmutableArray<WantedCompanion> wanted, CompanionRequest request, TimeSpan? patience = null)
	{
		ImmutableArray<Running> before;
		bool isSameRequest;
		lock (_Gate)
		{
			ObjectDisposedException.ThrowIf(_IsOver, this);
			before = _Running;
			// Another name of the profile or of a device is no reason to start anew.
			isSameRequest = DeviceFactsOf.AreSame(_Request.Devices, request.Devices);
		}

		ImmutableArray<Running> kept = isSameRequest ? [..before.Where(running => wanted.Any(running.Wanted.IsSame))] : [];
		// First, because the next one may want what this one has: two that hide the same device would undo what the other one does.
		End(before.RemoveRange(kept));
		ImmutableArray<Running> now =
		[
			..wanted.Select(one => kept.FirstOrDefault(running => running.Wanted.IsSame(one)) ?? new Running(one, Task.Factory.StartNew(
				() => Start(one.Companion, request), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default))),
		];
		lock (_Gate)
		{
			(_Running, _Request) = (now, request);
		}

		Task.WaitAll([..now.Select(static running => running.Answer)], patience ?? UsualPatience);
	}

	private static CompanionAnswer Start(IProfileCompanion companion, CompanionRequest request)
	{
		try
		{
			return companion.Start(request) ?? CompanionAnswer.Ready();
		}
		// It is somebody else's code. Its message is all that the user gets to see.
		catch (Exception exception)
		{
			return CompanionAnswer.Failed(exception.Message);
		}
	}

	/// <summary>What keeps a setup from running: a companion that it needs has failed, or hasn't answered. Null if nothing does.</summary>
	public (string Name, string Text)? FindNeededProblem()
	{
		foreach (var running in Snapshot())
		{
			if (running.Wanted.Companion.IsNeeded && running.Problem() is { } problem)
			{
				return (running.Wanted.Name, problem.Text);
			}
		}

		return null;
	}

	/// <summary>Whether there is none that could say something.</summary>
	public bool IsEmpty => Snapshot().IsEmpty;

	/// <summary>Adds what they say at the moment, each with its <see cref="CompanionPart"/>. From any thread.</summary>
	public void ReadProblems(ICollection<PartProblem> problems)
	{
		foreach (var running in Snapshot())
		{
			if (running.Problem() is { } problem)
			{
				problems.Add(new(running.Part, problem.Text, problem.IsFault));
			}
		}
	}

	private ImmutableArray<Running> Snapshot()
	{
		lock (_Gate)
		{
			return _Running;
		}
	}

	/// <summary>Ends all of them, the last one first.</summary>
	public void Dispose()
	{
		ImmutableArray<Running> running;
		lock (_Gate)
		{
			(running, _Running, _IsOver) = (_Running, [], true);
		}

		End(running);
	}

	private static void End(ImmutableArray<Running> all)
	{
		for (var index = all.Length - 1; index >= 0; index--)
		{
			var running = all[index];
			if (running.Answer.IsCompleted)
			{
				End(running);
			}
			else
			{
				// Nobody waits for it, and it must not go on for a setup that has ended.
				running.Answer.ContinueWith(_ => End(running), TaskScheduler.Default);
			}
		}
	}

	private static void End(Running running)
	{
		try
		{
			running.Answer.Result.Running?.Dispose();
		}
		// The others still have to be ended.
		catch (Exception exception)
		{
			Console.Error.WriteLine($"{running.Wanted.Name} could not be ended: {exception.Message}");
		}
	}
}
