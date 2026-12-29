using System.Collections.Immutable;
using System.Text.Json;
using SharpSticks.Profiles;

namespace SharpSticks.App;

/// <summary>
/// The app's end of the stream to a program with the user's code. The process starts with the first
/// question, and ends when nobody has asked for a while and <see cref="IsNeeded"/> says no.
/// </summary>
/// <param name="start">Starts the program for questions.</param>
internal sealed class HostProxy(Func<IRunnerProcess> start) : IDisposable
{
	/// <summary>One process. Everything in it is guarded by the gate, except for writing to it.</summary>
	private sealed class Session(IRunnerProcess process)
	{
		public IRunnerProcess Process => process;
		public Dictionary<long, TaskCompletionSource<HostMessage>> Waiting { get; } = [];

		/// <summary>What was opened in it. Nothing else can be asked about.</summary>
		public HashSet<long> Instances { get; } = [];
		public SemaphoreSlim Writing { get; } = new(1, 1);
		public required Task<string> Errors { get; init; }

		/// <summary>When it last did something that was asked for.</summary>
		public long Progress;

		/// <summary>Why it is over.</summary>
		public ProfileProblem? End { get; set; }
	}

	private readonly Lock _Gate = new();
	private Session? _Session;
	private ITimer? _Idle;
	private long _LastId;

	/// <summary>Why the last program ended.</summary>
	private ProfileProblem? _LastEnd;
	private bool _IsOver;

	/// <summary>Code that takes longer for one question hangs.</summary>
	public TimeSpan AnswerTimeout { get; init; } = TimeSpan.FromSeconds(10);

	/// <summary>Tells how long a question takes, and when nobody has asked for a while.</summary>
	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(2);

	/// <summary>Something lives in the program that must not be lost.</summary>
	public Func<bool> IsNeeded { get; init; } = static () => false;

	/// <summary>The program tells something by itself. Raised on the thread that reads, before any later answer.</summary>
	public Action<HostMessage>? Told { get; init; }

	/// <summary>The program crashed or hung and is gone, with all that was in it. Raised on any thread.</summary>
	public Action<ProfileProblem>? Crashed { get; init; }

	/// <param name="request">The question. It gets its id here.</param>
	/// <param name="cancellation">Gives up waiting. The program stops working on it where it can.</param>
	/// <returns>The answer, which can also be <see cref="HostMessage.Problems"/>.</returns>
	/// <exception cref="ProfileException">
	/// The code hangs or throws, or the program crashed or can't be started. For something that was open in a program that has
	/// ended, it says why that one ended.
	/// </exception>
	public async Task<HostMessage> AskAsync(HostRequest request, CancellationToken cancellation)
	{
		cancellation.ThrowIfCancellationRequested();
		var id = Interlocked.Increment(ref _LastId);
		var answer = new TaskCompletionSource<HostMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
		var session = Begin(id, request, answer);
		try
		{
			Write(session, request with { Id = id });
			var reply = await WaitAsync(session, id, answer.Task, cancellation).ConfigureAwait(false);
			return reply.Failure is { } failure
				? throw new ProfileException(Problem(request.Instance == 0 ? "custom.crashed" : ModifierFailure.ThrownCode, $"Your own code failed: {failure.Message}"))
				: reply;
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
			Write(session, new() { Type = HostRequest.Cancel, Target = id });
			throw;
		}
		finally
		{
			lock (_Gate)
			{
				session.Waiting.Remove(id);
				RestartIdle();
			}
		}
	}

	/// <summary>Starts the process if there is none.</summary>
	private Session Begin(long id, HostRequest request, TaskCompletionSource<HostMessage> answer)
	{
		lock (_Gate)
		{
			if (_IsOver)
			{
				throw new ProfileException(Replaced);
			}

			// A new program would only say that it isn't open, which reads like a mistake in the user's code.
			var isOpening = request.Type == HostRequest.Open;
			if (request.Instance != 0 && !isOpening && _Session?.Instances.Contains(request.Instance) != true)
			{
				throw new ProfileException(_LastEnd ?? Replaced);
			}

			if (_Session is not { } session)
			{
				IRunnerProcess process;
				try
				{
					process = start();
				}
				catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
				{
					throw new ProfileException(Problem("custom.crashed", $"The program with your own code doesn’t start: {exception.Message}"));
				}

				_Session = session = new(process) { Errors = LastErrorAsync(process.Errors), Progress = Clock.GetTimestamp() };
				_ = Task.Run(() => ReadAsync(session));
			}

			if (isOpening)
			{
				session.Instances.Add(request.Instance);
			}

			session.Waiting.Add(id, answer);
			_Idle?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
			return session;
		}
	}

	private async Task<HostMessage> WaitAsync(Session session, long id, Task<HostMessage> answer, CancellationToken cancellation)
	{
		var since = Clock.GetTimestamp();
		while (true)
		{
			// The program does one thing after the other, so time spent on others' questions doesn't count.
			var left = AnswerTimeout - Clock.GetElapsedTime(Math.Max(since, Volatile.Read(ref session.Progress)));
			if (left <= TimeSpan.Zero)
			{
				// The answer may have come just now. Then nothing hangs, and what was opened must stay.
				End(session, Problem("custom.timeout", $"Your own code didn’t answer within {AnswerTimeout.TotalSeconds:0} seconds."), isCrash: true, onlyIfWaiting: id);
				return await answer.ConfigureAwait(false);
			}

			try
			{
				return await answer.WaitAsync(left, Clock, cancellation).ConfigureAwait(false);
			}
			catch (TimeoutException)
			{
				// Looks again how long it really was.
			}
		}
	}

	// Not awaited: a program that hangs doesn't read either, and then only the timeout helps.
	private static void Write(Session session, HostRequest request) => _ = Task.Run(async () =>
	{
		await session.Writing.WaitAsync().ConfigureAwait(false);
		try
		{
			await session.Process.Input.WriteLineAsync(JsonSerializer.Serialize(request, HostWireContext.Default.HostRequest)).ConfigureAwait(false);
			await session.Process.Input.FlushAsync(CancellationToken.None).ConfigureAwait(false);
		}
		catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
		{
			// It has ended. Whoever reads from it finds out too.
		}
		finally
		{
			session.Writing.Release();
		}
	});

	/// <summary>The only one that reads from the process.</summary>
	private async Task ReadAsync(Session session)
	{
		try
		{
			while (await session.Process.Output.ReadLineAsync().ConfigureAwait(false) is { } line)
			{
				if (Read(line) is not { } message)
				{
					// Native code can write there without asking anybody.
					Told?.Invoke(new() { Event = HostMessage.Log, Text = line });
					continue;
				}

				// Lines for the log are no progress: a loop can write them forever.
				if (message.Id is not null || message.Event == HostMessage.Ready)
				{
					Volatile.Write(ref session.Progress, Clock.GetTimestamp());
				}

				if (message.Id is { } id)
				{
					TaskCompletionSource<HostMessage>? answer;
					lock (_Gate)
					{
						session.Waiting.Remove(id, out answer);
					}

					answer?.TrySetResult(message);
				}
				else
				{
					Told?.Invoke(message);
				}
			}
		}
		catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
		{
			// It was ended.
		}

		if (session.End is null)
		{
			var text = await Task.WhenAny(session.Errors, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false) == session.Errors
				? await session.Errors.ConfigureAwait(false)
				: string.Empty;
			End(session, Problem("custom.crashed", $"The program with your own code ended unexpectedly. {text}".Trim()), isCrash: true);
		}
	}

	private static HostMessage? Read(string line)
	{
		try
		{
			return JsonSerializer.Deserialize(line, HostWireContext.Default.HostMessage);
		}
		catch (JsonException)
		{
			return null;
		}
	}

	// Read all the time: a full pipe would stop the program.
	private static async Task<string> LastErrorAsync(TextReader errors)
	{
		var last = string.Empty;
		try
		{
			while (await errors.ReadLineAsync().ConfigureAwait(false) is { } line)
			{
				// The message of a crash is in the first line of it, and its stack below.
				if (line.StartsWith("Unhandled exception", StringComparison.OrdinalIgnoreCase) || last.Length == 0)
				{
					last = line;
				}
			}
		}
		catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
		{
			// It was ended while it wrote.
		}

		return last;
	}

	// Under the gate.
	private void RestartIdle()
	{
		if (_IsOver || _Session is not { Waiting.Count: 0 })
		{
			return;
		}

		_Idle ??= Clock.CreateTimer(_ => EndIfIdle(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
		_Idle.Change(IdleTimeout, Timeout.InfiniteTimeSpan);
	}

	private void EndIfIdle()
	{
		// Asked outside of the gate, because whoever answers has a gate too.
		var isNeeded = IsNeeded();
		Session session;
		lock (_Gate)
		{
			if (_Session is not { Waiting.Count: 0 } idle)
			{
				return;
			}

			if (isNeeded)
			{
				RestartIdle();
				return;
			}

			session = idle;
		}

		End(session, Replaced, isCrash: false, onlyIfIdle: true);
	}

	private void End(Session session, ProfileProblem reason, bool isCrash, bool onlyIfIdle = false, long? onlyIfWaiting = null)
	{
		TaskCompletionSource<HostMessage>[] waiting;
		lock (_Gate)
		{
			// Somebody may have asked since the caller looked.
			if (session.End is not null || onlyIfIdle && session.Waiting.Count > 0 || onlyIfWaiting is { } id && !session.Waiting.ContainsKey(id))
			{
				return;
			}

			session.End = _LastEnd = reason;
			waiting = [..session.Waiting.Values];
			session.Waiting.Clear();
			if (_Session == session)
			{
				_Session = null;
			}
		}

		try
		{
			session.Process.Kill();
		}
		catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
		{
			// It has ended already.
		}

		session.Process.Dispose();
		if (isCrash)
		{
			// First, so that those who wait see what became of the rest.
			Crashed?.Invoke(reason);
		}

		foreach (var answer in waiting)
		{
			answer.TrySetException(new ProfileException(reason));
		}
	}

	/// <summary>Takes no more questions, and ends the program once those that were asked are answered.</summary>
	public async Task RetireAsync()
	{
		Task[] waiting;
		lock (_Gate)
		{
			_IsOver = true;
			waiting = _Session is null ? [] : [.._Session.Waiting.Values.Select(static answer => answer.Task)];
		}

		// Whether they fail is the business of those who asked. Each has its own timeout.
		await Task.WhenAll(waiting).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
		Dispose();
	}

	/// <summary>Whoever still waits for an answer gets an exception.</summary>
	public void Dispose()
	{
		Session? session;
		lock (_Gate)
		{
			_IsOver = true;
			_Idle?.Dispose();
			session = _Session;
		}

		if (session is not null)
		{
			End(session, Replaced, isCrash: false);
		}
	}

	private static ProfileProblem Replaced { get; } = Problem("custom.crashed", "The program with your own code was replaced. Try again.");

	private static ProfileProblem Problem(string code, string message) =>
		new() { Severity = ProblemSeverity.Error, Code = code, Path = string.Empty, Message = message };
}
