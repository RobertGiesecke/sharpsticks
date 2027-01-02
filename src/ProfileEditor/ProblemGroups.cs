using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A problem, and the others that have the same cause.</summary>
/// <param name="Head">The one that is shown.</param>
/// <param name="More">Those that are gone when the head is fixed, in the order of the list. Empty for a problem on its own.</param>
public sealed record ProblemGroup(ProfileProblem Head, ImmutableArray<ProfileProblem> More)
{
	/// <summary>What the line says that opens the others.</summary>
	public string MoreText => $"{More.Length} more like this";
}

/// <summary>
/// Puts problems together that one fix takes away, so that one mistake isn't a list of thirteen. Only what the
/// validator's own rules make certain is put together:
/// <list type="bullet">
/// <item>Something that isn't there (a device, an output device, a mode, a curve, a computed input, a custom type),
/// or a device that has fewer buttons, axes or hats than are used, is reported at every place that uses it, with the
/// same text each time. The first is shown, the others are the same problem at other places.</item>
/// <item>A PC that doesn't say which window is in front gives the same warning at every state that asks for one.</item>
/// <item>A package that the profile doesn't list is missing for everything that needs it, whatever that is.</item>
/// </list>
/// Everything else stays a line of its own: two wrong numbers are two mistakes, even where the text is the same.
/// </summary>
public static class ProblemGroups
{
	private const string OnThisSystem = " on this system.";

	/// <summary>
	/// The rules whose text names the one thing that is missing, so that the same text is the same cause.
	/// </summary>
	private static readonly HashSet<string> Repeated =
	[
		"device.unknown", "output.unknown", "layer.unknown", "curve.unknown", "computed.unknown", ProfileValidator.UnknownPackage,
		"modifier.custom.unknown", "action.custom.unknown", "source.custom.unknown", "target.custom.unknown", "companion.custom.unknown",
		"output.button", "output.axis", "button.missing", "axis.missing", "hat.missing", FocusWarnings.StateCode,
	];

	/// <summary>Those that are gone as soon as the packages may run, and all others.</summary>
	/// <param name="packages">Those that the user is asked about.</param>
	public static (ImmutableArray<ProfileProblem> Waiting, ImmutableArray<ProfileProblem> Others) Waiting(ImmutableArray<ProfileProblem> problems, ImmutableArray<PackageDto> packages)
	{
		var parts = problems.OrEmpty().ToLookup(problem => packages.Any(package => ProfileValidator.IsUnknownTypeOf(problem, package.Id)));
		return ([..parts[true]], [..parts[false]]);
	}

	public static string WaitingText(int problems, int packages) =>
		$"{(problems == 1 ? "1 thing needs" : $"{problems} things need")} {(packages == 1 ? "this extension" : "these extensions")}.";

	public static ImmutableArray<ProblemGroup> Of(ImmutableArray<ProfileProblem> problems)
	{
		var heads = new List<ProfileProblem>();
		var more = new Dictionary<ProfileProblem, List<ProfileProblem>>(ReferenceEqualityComparer.Instance);
		var same = new Dictionary<(ProblemSeverity, string, string), ProfileProblem>();
		foreach (var problem in problems)
		{
			var cause = (problem.Severity, problem.Code, Cause(problem));
			if (Repeated.Contains(problem.Code) && !same.TryAdd(cause, problem))
			{
				more[same[cause]].Add(problem);
			}
			else
			{
				heads.Add(problem);
				more.Add(problem, []);
			}
		}

		return [..heads.Select(head => new ProblemGroup(head, [..more[head]]))];
	}

	/// <summary>
	/// The part of the text that names the cause. After what a device has on this system the text can say how the input
	/// is shown, which is another one at each place. After a missing package it says what needs it there.
	/// </summary>
	private static string Cause(ProfileProblem problem)
	{
		var end = problem.Code switch
		{
			"button.missing" or "hat.missing" => OnThisSystem,
			ProfileValidator.UnknownPackage => ProfileValidator.IsMissing,
			_ => null,
		};
		return end is not null && problem.Message.IndexOf(end, StringComparison.Ordinal) is >= 0 and var at ? problem.Message[..(at + end.Length)] : problem.Message;
	}
}
