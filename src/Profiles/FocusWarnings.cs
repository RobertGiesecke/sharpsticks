namespace SharpSticks.Profiles;

/// <summary>
/// What a profile can't do on a PC that doesn't say which window is in front, as a Linux session with Wayland. The
/// profile runs there: "in front" holds while the program runs. These are warnings for that PC only. Nothing of
/// them is stored in the profile, and none is an error.
/// </summary>
public static class FocusWarnings
{
	/// <summary>The profile pauses out of focus, which it can't here.</summary>
	public const string PauseCode = "focus.unknown.pause";

	/// <summary>A state, or a button made of a program, asks for a program in front.</summary>
	public const string StateCode = "focus.unknown.state";

	private const string Cause = "This PC can't tell which window is in front.";

	public const string Pause = $"{Cause} The profile keeps running out of focus.";

	/// <param name="isInverted">The state is true while the program is not in front.</param>
	public static string State(bool isInverted = false) =>
		isInverted ? $"{Cause} This state counts as true while the program doesn't run." : $"{Cause} This state counts as true while the program runs.";

	/// <summary>For a program in front that is used without a state of its own.</summary>
	public static string Source(string program) => $"{Cause} {program} counts as in front while it runs.";

	/// <summary>Whether a state is a program in front.</summary>
	public static bool AsksForFront(ComputedSourceDto source) =>
		source is { Type: BuiltInSources.Program, Package: null }
		&& BuiltInSources.TextIn(source, BuiltInSources.Settings.When) == BuiltInSources.Settings.Focused;

	/// <summary>The warning for how a profile starts. Null if the PC can tell, or if the profile doesn't pause anyway.</summary>
	/// <param name="activation">How the profile starts. Null: by hand.</param>
	/// <param name="knowsWindowInFront">What the app says about this PC.</param>
	public static ProfileProblem? OfStart(ActivationDto? activation, bool knowsWindowInFront) =>
		knowsWindowInFront || activation is not { Pauses: true }
			? null
			: new() { Severity = ProblemSeverity.Warning, Code = PauseCode, Path = "activation.whenUnfocused", Message = Pause };
}
