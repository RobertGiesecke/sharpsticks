using System.Text.RegularExpressions;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// A problem's message for the page. The validator also writes for the command line and names parts
/// by their id. The page shows the user's names instead, as everywhere else.
/// </summary>
public static partial class ProblemText
{
	[GeneratedRegex("'([^']+)'")]
	private static partial Regex Quoted();

	public static string Message(Workspace work, ProfileProblem problem)
	{
		if (!problem.Message.Contains('\''))
		{
			return problem.Message;
		}

		var document = work.Document;
		RouteText? text = null;
		return Quoted().Replace(problem.Message, match =>
		{
			var id = match.Groups[1].Value;
			if ((document.Routes ?? []).FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is { } route)
			{
				return $"“{PlaceText.Route(text ??= new(document), route)}”";
			}

			if (ModeTree.Find(work.Layers, id) is { } mode)
			{
				return $"“{ModeTree.Name(mode)}”";
			}

			if (document.Curves?.GetValueOrDefault(id) is { Name: { Length: > 0 } curve })
			{
				return $"“{curve}”";
			}

			if (document.Devices?.GetValueOrDefault(id) is { Name: { Length: > 0 } device })
			{
				return $"“{device}”";
			}

			return document.Outputs?.GetValueOrDefault(id) is { Name: { Length: > 0 } output } ? $"“{output}”" : match.Value;
		});
	}
}
