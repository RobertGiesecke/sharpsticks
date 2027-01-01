using SharpSticks.Profiles;
using static SharpSticks.Tests.ProfileTestData;

namespace SharpSticks.Tests;

/// <summary>Where axes stay while a setup is paused: from a script into a profile, and back.</summary>
public sealed class PauseInScriptsTests
{
	private static readonly ImmutableArray<PausedAxisOutput> All =
	[
		new() { Output = new(1, Axis.X), Position = BlockedAxisOutput.Keep }, new() { Output = new(1, Axis.Y), Position = BlockedAxisOutput.Min },
		new() { Output = new(1, Axis.Z), Position = BlockedAxisOutput.At(0.25) }, new() { Output = new(1, Axis.Rx), Position = BlockedAxisOutput.Center },
	];

	[Fact]
	public void AScript_BecomesAProfile_AndBack()
	{
		var exported = ProfileExporter.Export(new() { Name = "Test", WhilePaused = All });

		Assert.DoesNotContain(exported.Problems, static problem => problem.Severity == ProblemSeverity.Error);
		var paused = Assert.Single(exported.Document.Outputs!).Value.WhilePaused!;
		Assert.Equal([("rx", BlockedAxisBehavior.Center, null), ("x", BlockedAxisBehavior.Keep, null), ("y", BlockedAxisBehavior.Min, null), ("z", BlockedAxisBehavior.Value, 0.25)],
			paused.Select(static axis => (axis.Key, axis.Value.Output, axis.Value.Value)).OrderBy(static axis => axis.Key, StringComparer.Ordinal));

		var script = ProfileScript.Export(LoadedProfile.FromDocument(exported.Document), CustomKinds.Empty);
		Assert.Equal(All.OrderBy(static axis => axis.Output.Axis), CompiledScript.Run(script.Text).WhilePaused.OrderBy(static axis => axis.Output.Axis));
	}

	[Fact]
	public void WithoutAny_TheScriptSaysNothingOfIt() => Assert.DoesNotContain("WhilePaused", ProfileScript.Export(Load(Json(ButtonRoute)), CustomKinds.Empty).Text, StringComparison.Ordinal);
}
