using System.Collections.Immutable;
using System.Text.Json.Nodes;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>What the summary of an import says about a profile that came from a script.</summary>
public static class ImportInfo
{
	/// <summary>
	/// Until the user has read it, and again as long as something has to be fixed.
	/// </summary>
	public static bool IsOpen(Workspace work) =>
		work.Document.Origin is not null && (work.Errors > 0 || work.Document.Ui?.ContainsKey(EditorSession.ImportDoneKey) != true);

	/// <summary>The user has read the summary. Stored in the profile, so it stays closed.</summary>
	public static ProfileDocument Close(ProfileDocument document)
	{
		var ui = (JsonObject?)document.Ui?.DeepClone() ?? [];
		ui[EditorSession.ImportDoneKey] = true;
		return document with { Ui = ui };
	}

	/// <summary>"4 modes, 19 routes, 5 curves. Today, 18:31"</summary>
	public static string Counts(Workspace work)
	{
		var document = work.Document;
		var counts = $"{Count(work.Layers.Length, "mode")}, {Count(document.Routes?.Length ?? 0, "route")}, {Count(document.Curves?.Count ?? 0, "curve")}.";
		return document.Origin?.ExportedAt is { } at ? $"{counts} {ProfileVersions.When(at.LocalDateTime, DateTime.Now)}" : counts;
	}

	/// <summary>Where the problem is, in the user's words, and what it is.</summary>
	public static (string Where, string Why) Describe(Workspace work, ProfileProblem problem)
	{
		// The validator's text: 'Name' could not be exported from the script. Replace or delete it.
		var why = problem.Code == "unsupported" && problem.Message.LastIndexOf('\'') is > 1 and var end
			? $"{problem.Message[1..end]} was not imported"
			: problem.Message;
		return (Where(work, problem), why);
	}

	private static string Where(Workspace work, ProfileProblem problem)
	{
		var document = work.Document;
		var id = problem.Ids.IsDefaultOrEmpty ? null : problem.Ids[0];
		if (id is not null)
		{
			if (problem.Path.StartsWith("routes", StringComparison.Ordinal)
			    && document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is { } route)
			{
				var name = new RouteText(document).Name(route);
				return ModeTree.Find(work.Layers, route.Layer) is { } mode ? $"{name}, {ModeTree.Name(mode)}" : name;
			}

			if (problem.Path.StartsWith("layers", StringComparison.Ordinal) && ModeTree.Find(work.Layers, id) is { } layer)
			{
				return ModeTree.Name(layer) + (problem.Path.Contains(".onActivated", StringComparison.Ordinal) ? ", on entering"
					: problem.Path.Contains(".onDeactivated", StringComparison.Ordinal) ? ", on leaving"
					: string.Empty);
			}

			if (problem.Path.StartsWith("curves", StringComparison.Ordinal) && document.Curves?.GetValueOrDefault(id) is { } curve)
			{
				return $"Curve {curve.Name ?? id}";
			}

			if (ComputedInputs.IdOf(problem) is not null && ComputedInputs.Find(document, id) is { } computed)
			{
				return $"{(States.Is(computed) ? "State" : "Computed input")} {ComputedInputs.Name(document, computed)}";
			}
		}

		return problem.Path.Length > 0 ? problem.Path : "Profile";
	}

	private static string Count(int number, string what) => $"{number} {what}{(number == 1 ? string.Empty : "s")}";
}
