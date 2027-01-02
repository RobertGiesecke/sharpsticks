using System.Collections.Immutable;
using System.Text;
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
	/// <summary>Something that waits for an answer.</summary>
	/// <param name="Since">When it was asked.</param>
	/// <param name="Answer">Gets the answer. Null for a step or a sweep that was passed on.</param>
	/// <param name="Asker">Gets it in the other case.</param>
	/// <param name="Header">The numbers that the asker knows.</param>
	private readonly record struct Question(long Since, TaskCompletionSource<HostMessage>? Answer, IPartAsker? Asker = null, PartHeader Header = default)
	{
		public void Refuse(ProfileException reason)
		{
			Answer?.TrySetException(reason);
			Asker?.Refused(Header.Question, reason);
		}
	}

	/// <summary>One process. Everything in it is guarded by the gate, except for writing to it.</summary>
	private sealed class Session(IRunnerProcess process)
	{
		public IRunnerProcess Process => process;
		public FrameSender Questions { get; } = new(process.Questions, "Questions to custom code");
		public Dictionary<long, Question> Waiting { get; } = [];

		/// <summary>What was opened in it. Nothing else can be asked about.</summary>
		public HashSet<long> Instances { get; } = [];
		public required Task<string> Errors { get; init; }

		/// <summary>When it last did something that was asked for.</summary>
		public long Progress;

		/// <summary>Why it is over.</summary>
		public ProfileProblem? End { get; set; }
	}

	private readonly Lock _Gate = new();
	private Session? _Session;
	private ITimer? _Idle;

	/// <summary>Looks whether an answer takes too long, as long as somebody waits.</summary>
	private ITimer? _Watch;

	private bool _IsWatching;
	private long _LastId;

	/// <summary>Why the last program ended.</summary>
	private ProfileProblem? _LastEnd;
	private bool _IsOver;

	/// <summary>Code that takes longer for one question hangs.</summary>
	public TimeSpan AnswerTimeout { get; init; } = TimeSpan.FromSeconds(10);

	/// <summary>Tells how long a question takes, and when nobody has asked for a while.</summary>
	public TimeProvider Clock { get; init; } = TimeProvider.System;

	public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(2);

	/// <summary>Whose code it is, for the messages. Begins a sentence.</summary>
	public string Whose { get; init; } = "Your own code";

	/// <inheritdoc cref="Whose"/>
	public string Program { get; init; } = "The program with your own code";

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
		var session = Begin(id, request.Instance, request.Type == HostRequest.Open, new(Clock.GetTimestamp(), answer));
		try
		{
			Send(session, request with { Id = id });
			var reply = await answer.Task.WaitAsync(cancellation).ConfigureAwait(false);
			return reply.Failure is { } failure ? throw Thrown(failure, request.Instance == 0) : reply;
		}
		catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
		{
			Send(session, new() { Type = HostRequest.Cancel, Target = id });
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

	private ProfileException Thrown(HostFailure failure, bool isAboutAll = false) =>
		new(Problem(isAboutAll ? "custom.crashed" : ModifierFailure.ThrownCode, $"{Whose} failed: {failure.Message}"));

	/// <summary>
	/// Passes a step or a sweep of something open on, with other numbers in its header and without a look at the rest. There are many
	/// of them while somebody moves a control, so none makes any garbage.
	/// </summary>
	/// <param name="instance">The number that it has in the program.</param>
	/// <param name="question">Copied during the call.</param>
	/// <param name="asker">Hears the answer, on the thread that reads.</param>
	/// <exception cref="ProfileException">It isn't in the program, as for <see cref="AskAsync"/>. The asker hears nothing then.</exception>
	public void Pass(long instance, ReadOnlySpan<byte> question, IPartAsker asker)
	{
		PartHeader.TryRead(question, out var header);
		var id = Interlocked.Increment(ref _LastId);
		Begin(id, instance, isOpening: false, new(Clock.GetTimestamp(), null, asker, header)).Questions.SendPart(question, (uint)instance, (uint)id);
	}

	private static void Send(Session session, HostRequest request) =>
		session.Questions.Send(RunnerFrameKind.Question, JsonSerializer.SerializeToUtf8Bytes(request, HostWireContext.Default.HostRequest));

	/// <summary>Starts the process if there is none.</summary>
	private Session Begin(long id, long instance, bool isOpening, Question question)
	{
		lock (_Gate)
		{
			if (_IsOver)
			{
				throw new ProfileException(Replaced);
			}

			// A new program would only say that it isn't open, which reads like a mistake in the user's code.
			if (instance != 0 && !isOpening && _Session?.Instances.Contains(instance) != true)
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
					throw new ProfileException(Problem("custom.crashed", $"{Program} doesn’t start: {exception.Message}"));
				}

				_Session = session = new(process) { Errors = LastErrorAsync(process.Errors), Progress = Clock.GetTimestamp() };
				StartReading(session);
			}

			if (isOpening)
			{
				session.Instances.Add(instance);
			}

			session.Waiting.Add(id, question);
			_Idle?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
			if (!_IsWatching)
			{
				WatchAgain(AnswerTimeout);
			}

			return session;
		}
	}

	// Under the gate.
	private void WatchAgain(TimeSpan after)
	{
		_IsWatching = true;
		_Watch ??= Clock.CreateTimer(_ => EndIfHanging(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
		_Watch.Change(after, Timeout.InfiniteTimeSpan);
	}

	private void EndIfHanging()
	{
		Session session;
		var (least, longest) = (TimeSpan.MaxValue, 0L);
		var now = Clock.GetTimestamp();
		lock (_Gate)
		{
			_IsWatching = false;
			if (_Session is not { Waiting.Count: > 0 } asked)
			{
				return;
			}

			session = asked;
			foreach (var (id, question) in session.Waiting)
			{
				// The program does one thing after the other, so time spent on others' questions doesn't count.
				var left = AnswerTimeout - Clock.GetElapsedTime(Math.Max(question.Since, Volatile.Read(ref session.Progress)), now);
				(least, longest) = left < least ? (left, id) : (least, longest);
			}

			if (least > TimeSpan.Zero)
			{
				WatchAgain(TimeSpan.FromMilliseconds(Math.Ceiling(least.TotalMilliseconds)));
				return;
			}
		}

		// The answer may come just now. Then nothing hangs, and what was opened must stay.
		End(session, Problem("custom.timeout", $"{Whose} didn’t answer within {AnswerTimeout.TotalSeconds:0} seconds."), isCrash: true, onlyIfWaiting: longest);
	}

	// By itself, because the lambda would make an object with each question.
	private void StartReading(Session session) => new Thread(() => Read(session)) { IsBackground = true, Name = "Answers of custom code" }.Start();

	/// <summary>The only one that reads from the process, on a thread of its own.</summary>
	private void Read(Session session)
	{
		// Native code can write there without asking anybody.
		var stray = new StrayText(line => Told?.Invoke(new() { Event = HostMessage.Log, Text = line }));
		try
		{
			var frames = new RunnerFrameReader(session.Process.Frames) { Skipped = stray.Add };
			while (frames.TryRead(out var kind, out var content))
			{
				stray.EndLine();
				if (kind == RunnerFrameKind.Part)
				{
					TakePart(session, content);
				}
				else
				{
					Take(session, JsonSerializer.Deserialize(content, HostWireContext.Default.HostMessage)!);
				}
			}
		}
		catch (Exception)
		{
			// It was ended, or it writes something wrong. On this thread, that would end the app.
		}

		stray.EndLine();
		if (session.End is null)
		{
			var text = session.Errors.Wait(TimeSpan.FromSeconds(1)) ? session.Errors.Result : string.Empty;
			End(session, Problem("custom.crashed", $"{Program} ended unexpectedly. {text}".Trim()), isCrash: true);
		}
	}

	private void Take(Session session, HostMessage message)
	{
		// Lines for the log are no progress: a loop can write them forever.
		if (message.Id is not null || message.Event == HostMessage.Ready)
		{
			Volatile.Write(ref session.Progress, Clock.GetTimestamp());
		}

		if (message.Id is not { } id)
		{
			Told?.Invoke(message);
			return;
		}

		// Nobody waits for one that was cancelled.
		var question = Finish(session, id);
		question.Answer?.TrySetResult(message);
		// Only a refusal comes like this for a step.
		question.Asker?.Refused(question.Header.Question, message switch
		{
			{ Failure: { } failure } => Thrown(failure),
			{ Problems: { } problems } => new ProfileException([..problems.Select(static problem => problem.ToProblem())]),
			_ => new InvalidDataException("There was no answer."),
		});
	}

	private void TakePart(Session session, ReadOnlySpan<byte> answer)
	{
		Volatile.Write(ref session.Progress, Clock.GetTimestamp());
		if (PartHeader.TryRead(answer, out var header) && Finish(session, header.Question) is { Asker: { } asker } question)
		{
			asker.Answered(answer, question.Header.Instance, question.Header.Question);
		}
	}

	private Question Finish(Session session, long id)
	{
		lock (_Gate)
		{
			session.Waiting.Remove(id, out var question);
			RestartIdle();
			return question;
		}
	}

	/// <summary>Puts lines together from what stands between the frames.</summary>
	private sealed class StrayText(Action<string> say)
	{
		private const int MaxLength = 2000;
		private readonly List<byte> _Line = [];

		public void Add(ReadOnlySpan<byte> bytes)
		{
			foreach (var letter in bytes)
			{
				if (letter == (byte)'\n')
				{
					EndLine();
				}
				else if (letter != (byte)'\r' && _Line.Count < MaxLength)
				{
					_Line.Add(letter);
				}
			}
		}

		public void EndLine()
		{
			if (_Line.Count > 0)
			{
				say(Encoding.UTF8.GetString([.._Line]));
				_Line.Clear();
			}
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
		Question[] waiting;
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

		session.Questions.Dispose();
		session.Process.Dispose();
		if (isCrash)
		{
			// First, so that those who wait see what became of the rest.
			Crashed?.Invoke(reason);
		}

		foreach (var question in waiting)
		{
			question.Refuse(new(reason));
		}
	}

	/// <summary>Takes no more questions, and ends the program once those that were asked are answered.</summary>
	public async Task RetireAsync()
	{
		Task[] waiting;
		lock (_Gate)
		{
			_IsOver = true;
			waiting = _Session is null ? [] : [.._Session.Waiting.Values.Where(static question => question.Answer is not null).Select(static question => question.Answer!.Task)];
		}

		// Whether they fail is the business of those who asked. Each has its own timeout. A step isn't waited for: what still lives
		// here was closed while it was stepped.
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
			_Watch?.Dispose();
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
