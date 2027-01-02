namespace SharpSticks.Profiles;

//TODO: remove this when nothing calls it anymore.
/// <summary>For what the format of a profile has already, and the runtime not yet.</summary>
internal static class NotBuiltYet
{
	public const string Code = "not-built";

	/// <param name="what">How a sentence about it starts, such as "A trim".</param>
	public static ProfileException Of(string what) => new(new ProfileProblem
	{
		Severity = ProblemSeverity.Error, Code = Code, Path = string.Empty, Message = $"{what} isn't built yet.",
	});
}
