using SharpSticks.ProfileEditor;
using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;
using Setting = SharpSticks.Profiles.BuiltInSources.Settings;

namespace SharpSticks.Tests;

/// <summary>
/// A PC that doesn't say which window is in front, as a Linux session with Wayland: a profile that asks for it runs,
/// "in front" holds while the program runs, and the editor warns on that PC only.
/// </summary>
public sealed class FocusUnknownTests
{
	private const string InFront = """{ "kind": "process", "program": "Game.exe", "condition": "focused" }""";

	private static string Route(string source) =>
		$$"""{ "kind": "button", "id": "r", "layer": "main", "source": {{source}}, "target": { "kind": "outputButton", "output": "vjoy", "button": 3 } }""";

	private static string WithState(string when, string more = "") => Json(Route("""{ "kind": "computed", "source": "s" }""")).Replace("\"curves\": {",
		$$"""
		"computed": { "s": { "type": "program"{{more}}, "settings": { "program": "Game.exe", "when": "{{when}}" } } }, "curves": {
		""");

	private static string[] Problems(string json, bool knowsWindowInFront) =>
	[
		..ProfileValidator.Validate(Load(json), knowsWindowInFront: knowsWindowInFront)
			.Select(static problem => $"{problem.Severity} {problem.Code} @ {problem.Path}: {problem.Message}"),
	];

	[Fact]
	public void AStateForAProgramInFront_IsAWarning_OnlyWhereThePcCanNotTell()
	{
		Assert.Empty(Problems(WithState("focused"), knowsWindowInFront: true));
		Assert.Equal(
			["Warning focus.unknown.state @ computed.s: This PC can't tell which window is in front. This state counts as true while the program runs."],
			Problems(WithState("focused"), knowsWindowInFront: false));
		Assert.Equal(
			["Warning focus.unknown.state @ computed.s: This PC can't tell which window is in front. This state counts as true while the program doesn't run."],
			Problems(WithState("focused", """, "inverted": true"""), knowsWindowInFront: false));
		Assert.Empty(Problems(WithState("running"), knowsWindowInFront: false));
	}

	[Fact]
	public void AProgramInFrontWithoutAState_IsAWarningToo()
	{
		Assert.Empty(Problems(Json(Route(InFront)), knowsWindowInFront: true));
		Assert.Equal(
			["Warning focus.unknown.state @ routes[0].source.condition: This PC can't tell which window is in front. Game.exe counts as in front while it runs."],
			Problems(Json(Route(InFront)), knowsWindowInFront: false));
		Assert.Empty(Problems(Json(Route(InFront.Replace("focused", "running"))), knowsWindowInFront: false));
	}

	[Fact]
	public void AProfileThatPausesOutOfFocus_IsAWarning_AndOneThatKeepsRunningIsNone()
	{
		var pauses = new ActivationDto { Programs = ["Game.exe"] };
		Assert.Null(FocusWarnings.OfStart(pauses, knowsWindowInFront: true));
		Assert.Null(FocusWarnings.OfStart(null, knowsWindowInFront: false));
		Assert.Null(FocusWarnings.OfStart(pauses with { WhenUnfocused = UnfocusedBehavior.KeepRunning }, knowsWindowInFront: false));

		var warning = FocusWarnings.OfStart(pauses, knowsWindowInFront: false)!;
		Assert.Equal((ProblemSeverity.Warning, "focus.unknown.pause", "This PC can't tell which window is in front. The profile keeps running out of focus."),
			(warning.Severity, warning.Code, warning.Message));
	}

	[Fact]
	public void TheEditor_WarnsOnThatPc_AndNothingOfItIsInTheProfile()
	{
		var (document, id) = States.AddProgram(ProfileJson.Parse(Json()) with { Activation = new() { Programs = ["InTheBlack.exe"] } });
		Assert.Equal(Setting.Focused, BuiltInSources.TextIn(States.Find(document, id)!, Setting.When));
		var work = new Workspace("p", 1, document);
		var changes = 0;
		work.Changed += () => changes++;
		Assert.Empty(work.Problems);

		work.SetKnowsWindowInFront(false);

		Assert.Equal(
		[
			(ProblemSeverity.Warning, "activation.whenUnfocused", FocusWarnings.Pause),
			(ProblemSeverity.Warning, $"computed.{id}", FocusWarnings.State()),
		], work.Problems.Select(static problem => (problem.Severity, problem.Path, problem.Message)));
		Assert.Equal((0, true, 1), (work.Errors, work.CanStart, changes));
		Assert.Same(document, work.Document);
		Assert.DoesNotContain("front", ProfileJson.Write(work.Document));

		// It leads to the state, as any problem of one does.
		Assert.Equal(id, ComputedInputs.IdOf(work.Problems[1]));

		// How the profile starts is no edit, and the warning follows it.
		work.SetStart(document.Activation! with { WhenUnfocused = UnfocusedBehavior.KeepRunning }, null);
		Assert.Equal([$"computed.{id}"], work.Problems.Select(static problem => problem.Path));

		work.SetKnowsWindowInFront(true);
		Assert.Empty(work.Problems);
	}
}
