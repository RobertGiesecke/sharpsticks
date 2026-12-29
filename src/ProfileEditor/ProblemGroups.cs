using System.Collections.Immutable;
using SharpSticks.Profiles;

namespace SharpSticks.ProfileEditor;

/// <summary>A problem, and the others that have the same cause.</summary>
/// <param name="Head">The one that is shown.</param>
/// <param name="More">Those that are gone when the head is fixed, in the order of the list. Empty for a problem on its own.</param>
/// <param name="Follows">
/// The others are different problems that come from the head. False: they are the same problem at other places.
/// </param>
public sealed record ProblemGroup(ProfileProblem Head, ImmutableArray<ProfileProblem> More, bool Follows)
{
	/// <summary>What the line says that opens the others.</summary>
	public string MoreText => !Follows ? $"{More.Length} more like this"
		: More.Length == 1 ? "1 more follows from this"
		: $"{More.Length} more follow from this";
}

/// <summary>
/// Puts problems together that one fix takes away, so that one mistake isn't a list of thirteen. Only what the
/// validator's own rules make certain is put together:
/// <list type="bullet">
/// <item>Something that isn't there (a device, an output device, a mode, a curve, a computed input, a custom type),
/// or a device that has fewer buttons, axes or hats than are used, is reported at every place that uses it, with the
/// same text each time. The first is shown, the others are the same problem at other places.</item>
/// <item>A PC that doesn't say which window is in front gives the same warning at every state that asks for one.</item>
/// <item>A package that the profile doesn't list makes each of its types unknown, at the same place. The package is
/// the cause, and the unknown types follow from it.</item>
/// </list>
/// Everything else stays a line of its own: two wrong numbers are two mistakes, even where the text is the same.
/// </summary>
public static class ProblemGroups
{
	private const string PackageUnknown = "package.unknown";
	private const string PackagePart = ".package";
	private const string OnThisSystem = " on this system.";

	/// <summary>
	/// The rules whose text names the one thing that is missing, so that the same text is the same cause.
	/// </summary>
	private static readonly HashSet<string> Repeated =
	[
		"device.unknown", "output.unknown", "layer.unknown", "curve.unknown", "computed.unknown", PackageUnknown,
		"modifier.custom.unknown", "action.custom.unknown", "source.custom.unknown",
		"output.button", "output.axis", "button.missing", "axis.missing", "hat.missing", FocusWarnings.StateCode,
	];

	public static ImmutableArray<ProblemGroup> Of(ImmutableArray<ProfileProblem> problems)
	{
		// The package of each place where one is missing: what is unknown there follows from that.
		var packages = new Dictionary<string, ProfileProblem>(StringComparer.Ordinal);
		var firstOfPackage = new Dictionary<string, ProfileProblem>(StringComparer.Ordinal);
		foreach (var problem in problems)
		{
			if (problem.Code == PackageUnknown && problem.Path.EndsWith(PackagePart, StringComparison.Ordinal))
			{
				firstOfPackage.TryAdd(problem.Message, problem);
				packages[problem.Path[..^PackagePart.Length]] = firstOfPackage[problem.Message];
			}
		}

		var heads = new List<ProfileProblem>();
		var more = new Dictionary<ProfileProblem, List<ProfileProblem>>(ReferenceEqualityComparer.Instance);
		var follows = new HashSet<ProfileProblem>(ReferenceEqualityComparer.Instance);
		var same = new Dictionary<(ProblemSeverity, string, string), ProfileProblem>();
		foreach (var problem in problems)
		{
			ProfileProblem? head = null;
			if (IsUnknownType(problem) && packages.TryGetValue(problem.Path, out var cause))
			{
				head = cause;
				follows.Add(cause);
			}
			else if (problem.Code == PackageUnknown && firstOfPackage.TryGetValue(problem.Message, out var first) && problem.Path.EndsWith(PackagePart, StringComparison.Ordinal))
			{
				head = first;
			}
			else if (Repeated.Contains(problem.Code) && !same.TryAdd((problem.Severity, problem.Code, Cause(problem)), problem))
			{
				head = same[(problem.Severity, problem.Code, Cause(problem))];
			}

			if (head is null || ReferenceEquals(head, problem))
			{
				// A cause that comes later in the list stands where the first of its group is.
				if (!more.ContainsKey(problem))
				{
					heads.Add(problem);
					more.Add(problem, []);
				}
			}
			else
			{
				if (!more.TryGetValue(head, out var others))
				{
					heads.Add(head);
					more.Add(head, others = []);
				}

				others.Add(problem);
			}
		}

		return [..heads.Select(head => new ProblemGroup(head, [..more[head]], follows.Contains(head)))];
	}

	/// <summary>
	/// The part of the text that names the cause. After what a device has on this system the text can say how the input
	/// is shown, which is another one at each place.
	/// </summary>
	private static string Cause(ProfileProblem problem) =>
		problem.Code is "button.missing" or "hat.missing" && problem.Message.IndexOf(OnThisSystem, StringComparison.Ordinal) is >= 0 and var at
			? problem.Message[..(at + OnThisSystem.Length)]
			: problem.Message;

	private static bool IsUnknownType(ProfileProblem problem) => problem.Code is "modifier.custom.unknown" or "action.custom.unknown" or "source.custom.unknown";
}
