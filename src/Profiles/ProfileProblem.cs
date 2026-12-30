namespace SharpSticks.Profiles;

public enum ProblemSeverity
{
	/// <summary>The profile runs, but something may not work as expected.</summary>
	Warning,

	/// <summary>The profile can't run.</summary>
	Error,
}

public sealed record ProfileProblem
{
	public required ProblemSeverity Severity { get; init; }

	/// <summary>Stable name of the rule, such as <c>curve.unknown</c>.</summary>
	public required string Code { get; init; }

	/// <summary>Where in the file, such as <c>routes[3].target</c>.</summary>
	public required string Path { get; init; }

	public required string Message { get; init; }

	/// <summary>
	/// The route, layer, layer control, curve, device or output that <see cref="Path"/> lies in, so
	/// that an editor can go there without reading the path. Empty for the profile itself.
	/// </summary>
	public ImmutableArray<string> Ids { get; init; } = [];

	public override string ToString() => Path.Length == 0 ? Message : $"{Path}: {Message}";
}

/// <summary>A profile that can't be read or can't run.</summary>
public class ProfileException(params ImmutableArray<ProfileProblem> problems)
	: Exception(string.Join(Environment.NewLine, problems))
{
	public ImmutableArray<ProfileProblem> Problems { get; } = problems;

	/// <summary>
	/// What is wrong, for a sentence that already says what it is about. <see cref="Exception.Message"/> has the places in
	/// the file too, as the list of problems does.
	/// </summary>
	public string Reason => string.Join(Environment.NewLine, Problems.Select(static problem => problem.Message).Distinct());
}
