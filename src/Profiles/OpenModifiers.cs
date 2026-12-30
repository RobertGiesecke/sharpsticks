namespace SharpSticks.Profiles;

/// <summary>
/// A modifier, computed input or macro step that was made once and keeps its state until it is closed. It lives in
/// the app or in the program with the user's code. One question after the other; every method can be called on any thread.
/// </summary>
public interface IOpenModifier
{
	/// <inheritdoc cref="SimulatedPart.IsContinuous"/>
	bool IsContinuous { get; }

	/// <summary>
	/// Why it doesn't work any more. <see cref="SetAsync"/> and a reload of the code make it again. Null while it works.
	/// </summary>
	ModifierFailure? Failure { get; }

	/// <summary>Counts how often the code was reloaded under it. Its state started over each time.</summary>
	int Reloads { get; }

	/// <inheritdoc cref="SimulatedPart.Inputs"/>
	ImmutableArray<string> Inputs { get; }

	/// <summary>
	/// Passes a step or a sweep on to where it lives (<see cref="PartMessageKind"/>). Doesn't wait. The answer can come before this returns.
	/// </summary>
	/// <param name="question">Only valid during the call.</param>
	/// <param name="asker">Hears the answer, or why there is none.</param>
	void Pass(ReadOnlySpan<byte> question, IPartAsker asker);

	/// <inheritdoc cref="SimulatedPart.Set"/>
	Task<SimulatedState> SetAsync(LoadedProfile prepared, CancellationToken cancellation);

	void Close();
}

/// <summary>Whoever passes on a step or a sweep. Gets one of these for each. Called on any thread, and mustn't wait.</summary>
public interface IPartAsker
{
	/// <param name="answer">Only valid during the call. Its numbers are those of the program.</param>
	/// <param name="instance">The number that the question had, for <see cref="PartHeader.Renumber"/>.</param>
	/// <param name="question">As <paramref name="instance"/>.</param>
	void Answered(ReadOnlySpan<byte> answer, uint instance, uint question);

	void Refused(uint question, Exception reason);
}

/// <summary>For whoever steps something open in this process.</summary>
internal static class OpenModifierExtensions
{
	/// <inheritdoc cref="SimulatedPart.Step(SimulatedInputs, double)"/>
	public static Task<SimulatedStep> StepAsync(this IOpenModifier modifier, SimulatedInputs inputs, double elapsedMs, CancellationToken cancellation) =>
		AskAsync(modifier, PartMessage.Step(new(PartMessageKind.Step, default, 0, 0), inputs, elapsedMs, modifier.Inputs), PartMessage.ReadStepped, cancellation);

	/// <summary>Only for a modifier. <inheritdoc cref="SimulatedModifier.Sweep"/></summary>
	public static Task<ImmutableArray<double>> SweepAsync(this IOpenModifier modifier, double from, double to, int points, CancellationToken cancellation) =>
		AskAsync(modifier, PartMessage.Sweep(new(PartMessageKind.Sweep, default, 0, 0), from, to, points), PartMessage.ReadSwept, cancellation);

	private static Task<T> AskAsync<T>(IOpenModifier modifier, byte[] question, Read<T> read, CancellationToken cancellation)
	{
		var asker = new Asker<T>(read);
		modifier.Pass(question, asker);
		return asker.Answer.WaitAsync(cancellation);
	}

	private delegate T Read<out T>(ReadOnlySpan<byte> answer);

	private sealed class Asker<T>(Read<T> read) : IPartAsker
	{
		private readonly TaskCompletionSource<T> _Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

		public Task<T> Answer => _Answer.Task;
		public void Answered(ReadOnlySpan<byte> answer, uint instance, uint question) => _Answer.TrySetResult(read(answer));
		public void Refused(uint question, Exception reason) => _Answer.TrySetException(reason);
	}
}

/// <summary>Hears what an <see cref="IOpenModifier"/> does by itself. Called on any thread, and mustn't wait for the modifier.</summary>
public sealed record ModifierListener
{
	public static ModifierListener None { get; } = new() { Failed = static _ => { }, Wrote = static _ => { } };

	public required Action<ModifierFailure> Failed { get; init; }

	/// <summary>Its code wrote a line to the console.</summary>
	public required Action<string> Wrote { get; init; }

	/// <summary>The branch of the profile that it was opened for. A reload in another branch leaves it alone.</summary>
	public string? Branch { get; init; }
}

/// <summary>Why an open modifier stopped working.</summary>
public sealed record ModifierFailure
{
	/// <summary>Its code threw an exception. Other codes are about the whole program: <c>custom.crashed</c> and <c>custom.timeout</c>.</summary>
	public const string ThrownCode = "modifier.failed";

	public required string Code { get; init; }

	/// <summary>What has stopped, for the message.</summary>
	public SimulatedKind Kind { get; init; }

	/// <summary>The type of the exception.</summary>
	public string? Exception { get; init; }

	public required string Message { get; init; }

	/// <summary>The innermost place in the user's own code. Relative to the folder of that code, with slashes. Null if there is none.</summary>
	public string? File { get; init; }

	public int? Line { get; init; }

	public ProfileException ToException() => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error, Code = Code, Path = string.Empty,
		Message = Code == ThrownCode ? $"The {SimulatedText.Of(Kind)} was stopped by an error: {Message}" : Message,
	});
}

/// <summary>One whose code is in this program, which are the built-in ones.</summary>
internal sealed class LocalModifier(LoadedProfile prepared) : IOpenModifier
{
	private readonly Lock _Gate = new();
	private readonly SimulatedPart _Part = SimulatedPart.Open(prepared);
	private readonly PartAnswerWriter _Answers = new();

	public bool IsContinuous
	{
		get
		{
			lock (_Gate)
			{
				return _Part.IsContinuous;
			}
		}
	}

	public ModifierFailure? Failure => null;
	public int Reloads => 0;

	public ImmutableArray<string> Inputs
	{
		get
		{
			lock (_Gate)
			{
				return _Part.Inputs;
			}
		}
	}

	public void Pass(ReadOnlySpan<byte> question, IPartAsker asker)
	{
		PartHeader.TryRead(question, out var header);
		lock (_Gate)
		{
			try
			{
				_Answers.Answer(question, _Part);
			}
			catch (Exception exception)
			{
				asker.Refused(header.Question, exception);
				return;
			}

			asker.Answered(_Answers.Written, header.Instance, header.Question);
		}
	}

	public Task<SimulatedState> SetAsync(LoadedProfile prepared, CancellationToken cancellation)
	{
		try
		{
			lock (_Gate)
			{
				return Task.FromResult(_Part.Set(prepared));
			}
		}
		catch (Exception exception)
		{
			return Task.FromException<SimulatedState>(exception);
		}
	}

	public void Close()
	{
		lock (_Gate)
		{
			_Part.Dispose();
		}
	}
}
