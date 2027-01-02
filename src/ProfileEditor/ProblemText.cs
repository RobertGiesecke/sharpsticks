using System.Text.RegularExpressions;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>
/// A problem's message for the page. The validator also writes for the command line and names parts
/// by their id. The page shows the user's names instead, as everywhere else.
/// </summary>
public static partial class ProblemText
{
	// An apostrophe inside a word, as in "can't", is no quotation mark.
	[GeneratedRegex(@"(?<!\w)'(.+?)'(?!\w)")]
	private static partial Regex Quoted();

	/// <summary>
	/// The inputs and outputs that a problem is about: of the routes and computed inputs that its message
	/// names, or else of the route it is in. Null if there are none.
	/// </summary>
	public static Endpoint? Controls(Workspace work, ProfileProblem problem)
	{
		var document = work.Document;
		var text = new RouteText(document);
		var found = new List<Endpoint>();
		foreach (Match match in Quoted().Matches(problem.Message))
		{
			var id = match.Groups[1].Value;
			if (Route(id) is { } named)
			{
				found.AddRange(ControlsOf(named));
			}
			else if (ComputedInputs.Find(document, id) is not null)
			{
				found.Add(text.Source(new ComputedAxisSourceDto { Source = id }));
			}
		}

		if (found.Count == 0 && !problem.Ids.IsDefaultOrEmpty && Route(problem.Ids[0]) is { } route)
		{
			found.AddRange(problem.Path.Contains("].source", StringComparison.Ordinal) ? text.Line(route).Input.Links : ControlsOf(route));
		}

		return found.Count == 0 ? null : Endpoint.Join(found.SelectMany(static end => end.Links).DistinctBy(static end => (end.Control is AxisSourceDto or ButtonSourceDto, end.Origin, (end.Control as RouteDto)?.Id)), ", ");

		RouteDto? Route(string id) => document.Routes.OrEmpty().FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id));

		// The same ones that the name of the route is made of.
		IEnumerable<Endpoint> ControlsOf(RouteDto route) => text.Outputs(route) is not { IsEmpty: false } outputs ? text.Line(route).Input.Links
			: route is MacroRouteDto ? text.Line(route).Input.Links.Concat(outputs)
			: outputs;
	}

	/// <summary>The extension that has a newer version, if that could be what a problem needs.</summary>
	public static Extension? Newer(Workspace work, ProfileProblem problem) =>
		problem.Code == ProfileValidator.ComparesNumber && Quoted().Match(problem.Message) is { Success: true } match 
			? work.Document.Computed?.Values.Where(source => ProfileValidator.ReportsNumber(work.Kinds, source) && (source.Name is { Length: > 0 } name ? name : ComputedInputs.Schema(work.Kinds, source)?.Label) == match.Groups[1].Value)
				.Select(source => PickerExpressions.Newer(work, source.Package)).FirstOrDefault(static row => row is not null)
			: null;

	public static string Message(Workspace work, ProfileProblem problem)
	{
		if (problem.Code == ProfileValidator.UnreachableRule && ValueOutputEdits.WhyNever(work.Document, problem.Path) is { } never)
		{
			return never;
		}

		if (problem.Code == "layer.unknown")
		{
			// The id of a mode that is gone says nothing. The lists call it the same.
			return $"This profile has no mode “{ModeTree.Name(work.Layers, Quoted().Match(problem.Message).Groups[1].Value)}”.";
		}

		if (!problem.Message.Contains('\''))
		{
			return problem.Message;
		}

		var document = work.Document;
		RouteText? text = null;
		CustomSchema? type = null;
		return Quoted().Replace(problem.Message, match =>
		{
			var id = match.Groups[1].Value;

			// The name of a type comes first in its messages, and after it can be one of its settings. Those can be called like a device.
			if (type?.Find(id) is { } setting)
			{
				return CustomText.Label(setting);
			}

			if (type is null && match.Index == 0 && (work.Kinds.Select(static kind => kind.Schema).FirstOrDefault(schema => schema.Type == id) ?? BuiltInSources.Find(id)?.Schema) is { } schema)
			{
				type = schema;
				return CustomText.Name(schema);
			}

			if ((document.Routes ?? []).FirstOrDefault(route => ProfileIds.Comparer.Equals(route.Id, id)) is { } route)
			{
				text ??= new(document);

				// What the user calls a macro doesn't say which button it is on.
				return $"“{(route is MacroRouteDto { Name: not null } ? text.TitleWithoutMode(route) : text.Name(route))}”";
			}

			if (ModeTree.Find(work.Layers, id) is { } mode)
			{
				return $"“{ModeTree.Name(mode)}”";
			}

			if (document.Curves?.GetValueOrDefault(id) is { Name: { Length: > 0 } curve })
			{
				return $"“{curve}”";
			}

			if (ComputedInputs.Find(document, id) is { } computed)
			{
				return $"“{ComputedInputs.Name(document, computed)}”";
			}

			if (document.Devices?.GetValueOrDefault(id) is { Name: { Length: > 0 } device })
			{
				return $"“{device}”";
			}

			return document.Outputs?.GetValueOrDefault(id) is { Name: { Length: > 0 } output } ? $"“{output}”" : $"“{id}”";
		});
	}
}
