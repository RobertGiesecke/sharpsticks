using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What is wrong with a connection that the profile uses.</summary>
internal static class ConnectionProblems
{
	/// <summary>The connection that lacks a value.</summary>
	/// <param name="problem">Its message names the type first, see the validator.</param>
	public static CustomSchema? TypeOf(Workspace work, ProfileProblem problem) => work.Kinds.Select(static kind => kind.Schema)
		.FirstOrDefault(schema => schema.Category == CustomCategories.Connection && problem.Message.StartsWith($"'{schema.Type}'", StringComparison.Ordinal));
}
