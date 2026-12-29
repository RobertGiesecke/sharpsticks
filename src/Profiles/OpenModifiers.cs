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

	/// <inheritdoc cref="SimulatedPart.Step(SimulatedInputs, double)"/>
	Task<SimulatedStep> StepAsync(SimulatedInputs inputs, double elapsedMs, CancellationToken cancellation);

	/// <summary>Only for a modifier. <inheritdoc cref="SimulatedModifier.Sweep"/></summary>
	Task<ImmutableArray<double>> SweepAsync(double from, double to, int points, CancellationToken cancellation);

	/// <inheritdoc cref="SimulatedPart.Set"/>
	Task<SimulatedState> SetAsync(LoadedProfile prepared, CancellationToken cancellation);

	void Close();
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

	public Task<SimulatedStep> StepAsync(SimulatedInputs inputs, double elapsedMs, CancellationToken cancellation) =>
		Do(() => _Part.Step(inputs, elapsedMs));

	public Task<ImmutableArray<double>> SweepAsync(double from, double to, int points, CancellationToken cancellation) =>
		Do(() => ((SimulatedModifier)_Part).Sweep(from, to, points, cancellation));

	public Task<SimulatedState> SetAsync(LoadedProfile prepared, CancellationToken cancellation) => Do(() => _Part.Set(prepared));

	public void Close()
	{
		lock (_Gate)
		{
			_Part.Dispose();
		}
	}

	private Task<T> Do<T>(Func<T> work)
	{
		try
		{
			lock (_Gate)
			{
				return Task.FromResult(work());
			}
		}
		catch (Exception exception)
		{
			return Task.FromException<T>(exception);
		}
	}
}
