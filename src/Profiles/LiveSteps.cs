using System.Globalization;

namespace SharpSticks.Profiles;

/// <summary>
/// The steps of a route whose modifier is several ones after the other, in the messages with live values. Each is one of
/// <see cref="LiveRoute.Parts"/>, after those for the outputs, named "step0", "step1" and so on in the order in which they apply.
/// </summary>
/// <remarks>
/// They are the steps that run: a list inside of the list has none of its own, its steps are among the others. A list with one
/// step is just that step, and has none here. The three numbers of a part mean something else for a step than for an output:
/// <list type="bullet">
/// <item><see cref="RouteSample.Scaled"/>: what goes into the step.</item>
/// <item><see cref="RouteSample.Modified"/>: what comes out of it.</item>
/// <item><see cref="RouteSample.Output"/>: the share of the precision curve in it, if it is a blend, or the center, if it is a trim.</item>
/// </list>
/// Nobody else reads or writes them by those names, see <see cref="ToPart"/> and <see cref="Read"/>.
/// </remarks>
internal static class LiveSteps
{
	private const string Prefix = "step";

	public static string Name(int step) => Prefix + step.ToString(CultureInfo.InvariantCulture);

	/// <summary>Which step a part is about. Null for an output.</summary>
	public static int? NumberOf(string part) =>
		part.StartsWith(Prefix, StringComparison.Ordinal) && int.TryParse(part.AsSpan(Prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;

	/// <param name="step">What it did.</param>
	/// <param name="isActive">Whether the mode uses the route. Otherwise the step does nothing, and what it did last says nothing.</param>
	public static RouteSample ToPart(in StepSample step, bool isActive) =>
		isActive ? new() { Active = true, Scaled = step.Input, Modified = step.Output, Output = step.Blend } : default;

	/// <returns>Null for what isn't known.</returns>
	public static (double? Input, double? Output, double? Blend) Read(LivePartInfo part) => part.Active ? (part.Scaled, part.Modified, part.Output) : default;
}