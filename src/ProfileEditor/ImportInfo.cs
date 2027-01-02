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

	/// <summary>"4 modes, 19 routes, 5 curves", without those of which there are none.</summary>
	public static string Counts(Workspace work)
	{
		(int Number, string What)[] all = [(work.Layers.Length, "mode"), (work.Document.Routes?.Length ?? 0, "route"), (work.Document.Curves?.Count ?? 0, "curve")];
		return string.Join(", ", all.Where(static one => one.Number > 0).Select(static one => Count(one.Number, one.What)));
	}

	/// <summary>"Today, 18:31". Null if the file doesn’t say it.</summary>
	public static string? When(Workspace work) => work.Document.Origin?.ExportedAt is { } at ? ProfileVersions.When(at.LocalDateTime, DateTime.Now) : null;

	/// <summary>Where the problem is, in the user's words, and what it is.</summary>
	public static (string Where, string Why) Describe(Workspace work, ProfileProblem problem)
	{
		// The validator's text: 'Name' could not be exported from the script. Replace or delete it.
		var why = problem.Code == "unsupported" && problem.Message.LastIndexOf('\'') is > 1 and var end
			? $"{problem.Message[1..end]} was not imported"
			: problem.Message;
		return (NoteOf(work.Document, problem) is { } note ? note.Layer is { } mode ? ModeTree.Name(work.Document.Layers.OrEmpty(), mode) : "Whole profile"
			: ProblemPlace.Words(work, problem.Path), why);
	}

	/// <summary>What an importer noted for a mode or the whole profile, which has no place on the page that it belongs to. Null for everything else.</summary>
	private static NotImportedPart? NoteOf(ProfileDocument document, ProfileProblem problem) =>
		problem.Code != NotImported.Code || !problem.Path.StartsWith("origin.", StringComparison.Ordinal) ? null : NotImported.In(document).FirstOrDefault(part => part.Path == problem.Path);

	private static string Count(int number, string what) => $"{number} {what}{(number == 1 ? string.Empty : "s")}";
}
